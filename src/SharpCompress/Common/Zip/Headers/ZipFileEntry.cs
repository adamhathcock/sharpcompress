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

    protected Zip64ExtendedInformationExtraField? ReadVariableFields(
        BinaryReader reader,
        int nameLength,
        int extraLength,
        int commentLength = 0
    )
    {
        var length = nameLength + extraLength + commentLength;
#if LEGACY_DOTNET
        var fields = reader.ReadBytes(length);
        return DecodeFields(fields, nameLength, extraLength, fields);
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
        return DecodeFields(fields.Slice(0, offset), nameLength, extraLength);
#endif
    }

    private Zip64ExtendedInformationExtraField? DecodeFields(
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

        var (path, zip64) = LoadExtra(extra);
        if (
            path is not null
            && ArchiveEncoding.Forced is null
            && path.TryGetUnicodeName(name, out var unicodeName)
        )
        {
            Name = unicodeName;
        }
        return zip64;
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

    private (
        ExtraUnicodePathExtraField? UnicodePath,
        Zip64ExtendedInformationExtraField? Zip64
    ) LoadExtra(ReadOnlySpan<byte> extra)
    {
        ExtraUnicodePathExtraField? unicodePath = null;
        Zip64ExtendedInformationExtraField? zip64 = null;
        for (var i = 0; i < extra.Length; )
        {
            // Ensure we have at least a header (2-byte ID + 2-byte length)
            if (i + 4 > extra.Length)
            {
                // Incomplete header — stop parsing extras
                break;
            }

            var type = (ExtraDataType)BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(i));
            if (!IsDefined(type))
            {
                type = ExtraDataType.NotImplementedExtraData;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra.Slice(i + 2));

            // 7zip has this same kind of check to ignore extras blocks that don't conform to the standard 2-byte ID, 2-byte length, N-byte value.
            // CPP/7Zip/Zip/ZipIn.cpp: CInArchive::ReadExtra
            if (length > extra.Length)
            {
                // bad extras block
                break; // allow processing optional other blocks
            }
            // Some ZIP files contain vendor-specific or malformed extra fields where the declared
            // data length extends beyond the remaining buffer. This adjustment ensures that
            // we only read data within bounds (i + 4 + length <= extra.Length)
            // The example here is: 41 43 18 00 41 52 43 30 46 EB FF FF 51 29 03 C6 03 00 00 00 00 00 00 00 00
            // No existing zip utility uses 0x4341 ('AC')
            if (i + 4 + length > extra.Length)
            {
                // incomplete or corrupt field
                break; // allow processing other blocks
            }

            var data = extra.Slice(i + 4, length).ToArray();
            var field = LocalEntryHeaderExtraFactory.Create(type, length, data);
            (_extra ??= new List<ExtraData>()).Add(field);
            // Keep the first occurrence, as the previous per-field lookups did.
            switch (field)
            {
                case ExtraUnicodePathExtraField path:
                    unicodePath ??= path;
                    break;
                case Zip64ExtendedInformationExtraField sizes:
                    zip64 ??= sizes;
                    break;
            }

            i += length + 4;
        }
        return (unicodePath, zip64);
    }

    internal ZipFilePart? Part { get; set; }

    internal bool IsZip64 => CompressedSize >= uint.MaxValue;

    internal uint ExternalFileAttributes { get; set; }

    internal string? Comment { get; set; }

    private static bool IsDefined(ExtraDataType type)
    {
#if LEGACY_DOTNET
        return Enum.IsDefined(typeof(ExtraDataType), type);
#else
        return Enum.IsDefined(type);
#endif
    }
}
