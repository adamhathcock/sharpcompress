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
    /// The last modified date from the UnixTimeExtraField, if present, or the
    /// Local or Cental Directory header, if not.
    /// </summary>
    internal ushort LastModifiedDate { get; set; }

    /// <summary>
    /// The last modified time as read from the Local or Central Directory header.
    /// </summary>
    internal ushort OriginalLastModifiedTime { get; set; }

    /// <summary>
    /// The last modified time from the UnixTimeExtraField, if present, or the
    /// Local or Cental Directory header, if not.
    /// </summary>
    internal ushort LastModifiedTime { get; set; }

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

    protected (
        ExtraUnicodePathExtraField? UnicodePath,
        Zip64ExtendedInformationExtraField? Zip64,
        UnixTimeExtraField? UnixTime
    ) LoadExtra(byte[] extra)
    {
        ExtraUnicodePathExtraField? unicodePath = null;
        Zip64ExtendedInformationExtraField? zip64 = null;
        UnixTimeExtraField? unixTime = null;
        for (var i = 0; i < extra.Length; )
        {
            // Ensure we have at least a header (2-byte ID + 2-byte length)
            if (i + 4 > extra.Length)
            {
                // Incomplete header — stop parsing extras
                break;
            }

            var type = (ExtraDataType)BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(i));
            if (!IsDefined(type))
            {
                type = ExtraDataType.NotImplementedExtraData;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(i + 2));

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

            var data = length == 0 ? Array.Empty<byte>() : extra.AsSpan(i + 4, length).ToArray();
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
                case UnixTimeExtraField time:
                    unixTime ??= time;
                    break;
            }

            i += length + 4;
        }
        return (unicodePath, zip64, unixTime);
    }

    protected void ApplyUnixTime(UnixTimeExtraField? field)
    {
        var times = field?.UnicodeTimes;
        var timestamp = times?.Item1 ?? times?.Item2 ?? times?.Item3;
        if (timestamp.HasValue)
        {
            var dosTime = Utility.DateTimeToDosTime(timestamp.Value);
            LastModifiedDate = (ushort)(dosTime >> 16);
            LastModifiedTime = (ushort)dosTime;
        }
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
