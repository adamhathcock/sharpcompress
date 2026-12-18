using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace SharpCompress.Common.Zip.Headers;

internal abstract partial class ZipFileEntry(ZipHeaderType type, IArchiveEncoding archiveEncoding)
    : ZipHeader(type)
{
    internal bool IsDirectory
    {
        get
        {
            if (Name?.EndsWith('/') ?? false)
            {
                return true;
            }

            //.NET Framework 4.5 : System.IO.Compression::CreateFromDirectory() probably writes backslashes to headers
            return CompressedSize == 0 && UncompressedSize == 0 && (Name?.EndsWith('\\') ?? false);
        }
    }

    internal Stream? PackedStream { get; set; }

    internal IArchiveEncoding ArchiveEncoding { get; } = archiveEncoding;

    internal string? Name { get; set; }

    internal HeaderFlags Flags { get; set; }

    internal bool IsEncrypted => (Flags & HeaderFlags.Encrypted) != 0;

    internal bool UsesDataDescriptor => (Flags & HeaderFlags.UsePostDataDescriptor) != 0;

    internal ZipCompressionMethod CompressionMethod { get; set; }

    internal long CompressedSize { get; set; }

    internal long? DataStartPosition { get; set; }

    internal long UncompressedSize { get; set; }

    private List<ExtraData>? _extra;

    internal IReadOnlyList<ExtraData> Extra => _extra is null ? Array.Empty<ExtraData>() : _extra;

    public string? Password { get; set; }

    internal WinzipAesEncryptionData? WinzipAesEncryptionData { get; set; }

    /// <summary>
    /// The last modified date as read from the Local or Central Directory header.
    /// </summary>
    internal ushort OriginalLastModifiedDate { get; set; }

    /// <summary>
    /// The last modified time as read from the Local or Central Directory header.
    /// </summary>
    internal ushort OriginalLastModifiedTime { get; set; }

    internal uint Crc { get; set; }

    internal bool IsCrcAvailable { get; set; }

    protected static void ReadFixedHeader(BinaryReader reader, Span<byte> destination)
    {
#if LEGACY_DOTNET
        var buffer = ArrayPool<byte>.Shared.Rent(destination.Length);
        try
        {
            var offset = 0;
            while (offset < destination.Length)
            {
                var read = reader.Read(buffer, offset, destination.Length - offset);
                if (read == 0)
                {
                    throw new EndOfStreamException();
                }
                offset += read;
            }
            buffer.AsSpan(0, destination.Length).CopyTo(destination);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
#else
        while (!destination.IsEmpty)
        {
            var read = reader.Read(destination);
            if (read == 0)
            {
                throw new EndOfStreamException();
            }
            destination = destination[read..];
        }
#endif
    }

    protected const int ScratchSize = 512;

    protected void ReadVariableFields(
        BinaryReader reader,
        int nameLength,
        int extraLength,
        int commentLength = 0
    )
    {
        var length = nameLength + extraLength + commentLength;
#if LEGACY_DOTNET
        var fields = reader.ReadBytes(length);
        DecodeFields(fields, nameLength, extraLength, fields);
#else
        Span<byte> fields = length <= ScratchSize ? stackalloc byte[length] : new byte[length];
        var offset = 0;
        while (offset < length)
        {
            var read = reader.Read(fields.Slice(offset));
            if (read == 0)
            {
                break;
            }
            offset += read;
        }
        // BinaryReader.ReadBytes returned a short array at EOF. Never decode
        // uninitialized scratch or borrow bytes from another field.
        DecodeFields(fields.Slice(0, offset), nameLength, extraLength);
#endif
    }

    private void DecodeFields(
        ReadOnlySpan<byte> fields,
        int nameLength,
        int extraLength,
        byte[]? backing = null
    )
    {
        var name = fields.Slice(0, Math.Min(nameLength, fields.Length));
        fields = fields.Slice(name.Length);
        var extra = fields.Slice(0, Math.Min(extraLength, fields.Length));
        Name = DecodeText(name, backing, 0);
        if (ZipHeaderType == ZipHeaderType.DirectoryEntry)
        {
            Comment = DecodeText(fields.Slice(extra.Length), backing, name.Length + extra.Length);
        }

        LoadExtra(extra, name);
    }

    private string DecodeText(ReadOnlySpan<byte> bytes, byte[]? backing, int offset)
    {
        // APPNOTE bit 11 applies to both the filename and the comment.
        var utf8 = (Flags & HeaderFlags.Efs) != 0;
        if (ArchiveEncoding.CustomDecoder is null)
        {
#if !LEGACY_DOTNET
            if (backing is null)
            {
                return ArchiveEncoding.GetEncoding(utf8).GetString(bytes);
            }
#endif
            return ArchiveEncoding.GetEncoding(utf8).GetString(backing!, offset, bytes.Length);
        }
        // A custom decoder may retain its input after the header is parsed.
        return ArchiveEncoding.Decode(
            bytes.ToArray(),
            utf8 ? EncodingType.UTF8 : EncodingType.Default
        );
    }

    protected abstract void ApplyZip64(ReadOnlySpan<byte> data);

    private void LoadExtra(ReadOnlySpan<byte> extra, ReadOnlySpan<byte> name)
    {
        var seenPath = false;
        var seenZip64 = false;
        while (extra.Length >= 4)
        {
            var type = (ExtraDataType)BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(2));
            extra = extra.Slice(4);
            // A malformed vendor field ends the scan without invalidating earlier fields.
            if (length > extra.Length)
            {
                break;
            }

            var data = extra.Slice(0, length);
            extra = extra.Slice(length);
            switch (type)
            {
                case ExtraDataType.UnicodePathExtraField when !seenPath:
                    seenPath = true;
                    if (
                        ArchiveEncoding.Forced is null
                        && UnicodePathExtraField.TryGetUnicodeName(data, name, out var unicodeName)
                    )
                    {
                        Name = unicodeName;
                    }
                    break;
                case ExtraDataType.Zip64ExtendedInformationExtraField when !seenZip64:
                    seenZip64 = true;
                    ApplyZip64(data);
                    break;
                case ExtraDataType.WinZipAes:
                    // Encryption is resolved later. Keep every occurrence for duplicate validation.
                    (_extra ??= new()).Add(new ExtraData(type, length, data.ToArray()));
                    break;
                case ExtraDataType.NtfsExtraField:
                    (_extra ??= new()).Add(new NtfsExtraField(data));
                    break;
                case ExtraDataType.UnixTimeExtraField:
                    (_extra ??= new()).Add(new UnixTimeExtraField(data));
                    break;
            }
        }
    }

    internal ZipFilePart? Part { get; set; }

    internal bool IsZip64 => CompressedSize >= uint.MaxValue;

    internal uint ExternalFileAttributes { get; set; }

    internal string? Comment { get; set; }
}
