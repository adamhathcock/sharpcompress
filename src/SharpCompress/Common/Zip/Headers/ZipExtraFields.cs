using System;
using System.Buffers.Binary;
using System.Text;
using SharpCompress.Compressors.Xz;

namespace SharpCompress.Common.Zip.Headers;

internal enum ExtraDataType : ushort
{
    WinZipAes = 0x9901,

    // Third Party Mappings
    // -Info-ZIP Unicode Path Extra Field
    UnicodePathExtraField = 0x7075,
    Zip64ExtendedInformationExtraField = 0x0001,
    NtfsExtraField = 0x000A,
    UnixTimeExtraField = 0x5455,
}

internal class ExtraData
{
    public ExtraData(ExtraDataType type, ushort length, byte[] dataBytes)
    {
        Type = type;
        Length = length;
        DataBytes = dataBytes;
    }

    internal ExtraDataType Type { get; }
    internal ushort Length { get; }
    internal byte[] DataBytes { get; }
}

internal static class UnicodePathExtraField
{
    // APPNOTE 4.6.9: the field only applies when its version is 1 and its CRC
    // matches the File Name field it was written for. The five bytes of version
    // and CRC must also be followed by a nonempty Unicode name.
    internal static bool TryGetUnicodeName(
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> headerName,
        out string unicodeName
    )
    {
        if (
            data.Length <= 5
            || data[0] != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(1))
                != ~Crc32.Update(Crc32.DefaultSeed, headerName)
        )
        {
            unicodeName = string.Empty;
            return false;
        }

#if LEGACY_DOTNET
        unicodeName = Encoding.UTF8.GetString(data.Slice(5).ToArray());
#else
        unicodeName = Encoding.UTF8.GetString(data.Slice(5));
#endif
        return true;
    }
}

internal ref struct Zip64ExtendedInformationExtraField(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> bytes = data;

    // From the spec, values are only in the extradata if the standard
    // value is set to 0xFFFFFFFF (or 0xFFFF for the Disk Start Number).
    // Values, if present, must appear in the following order:
    // - Original Size
    // - Compressed Size
    // - Relative Header Offset
    // - Disk Start Number
    public void Process(
        long uncompressedFileSize,
        long compressedFileSize,
        long relativeHeaderOffset,
        ushort diskNumber
    )
    {
        var bytesRequired =
            ((uncompressedFileSize == uint.MaxValue) ? 8 : 0)
            + ((compressedFileSize == uint.MaxValue) ? 8 : 0)
            + ((relativeHeaderOffset == uint.MaxValue) ? 8 : 0)
            + ((diskNumber == ushort.MaxValue) ? 4 : 0);
        var currentIndex = 0;

        if (bytesRequired > bytes.Length)
        {
            throw new ArchiveException(
                "Zip64 extended information extra field is not large enough for the required information"
            );
        }

        if (uncompressedFileSize == uint.MaxValue)
        {
            UncompressedSize = ReadSize(bytes.Slice(currentIndex));
            currentIndex += 8;
        }

        if (compressedFileSize == uint.MaxValue)
        {
            CompressedSize = ReadSize(bytes.Slice(currentIndex));
            currentIndex += 8;
        }

        if (relativeHeaderOffset == uint.MaxValue)
        {
            RelativeOffsetOfEntryHeader = ReadOffset(bytes.Slice(currentIndex));
            currentIndex += 8;
        }

        if (diskNumber == ushort.MaxValue)
        {
            VolumeNumber = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(currentIndex));
        }
    }

    private static long ReadSize(ReadOnlySpan<byte> bytes)
    {
        var size = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (size > long.MaxValue)
        {
            throw new ArchiveException("Zip64 entry size exceeds the supported range.");
        }
        return (long)size;
    }

    // The offset is used to seek to the local header; a value above long.MaxValue would become a
    // negative position.
    private static long ReadOffset(ReadOnlySpan<byte> bytes)
    {
        var offset = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (offset > long.MaxValue)
        {
            throw new ArchiveException("Zip64 local header offset exceeds the supported range.");
        }
        return (long)offset;
    }

    /// <summary>
    /// Uncompressed file size. Only valid after <see cref="Process(long, long, long, ushort)"/> has been called and if the
    /// original entry header had a corresponding 0xFFFFFFFF value.
    /// </summary>
    public long UncompressedSize { get; private set; }

    /// <summary>
    /// Compressed file size. Only valid after <see cref="Process(long, long, long, ushort)"/> has been called and if the
    /// original entry header had a corresponding 0xFFFFFFFF value.
    /// </summary>
    public long CompressedSize { get; private set; }

    /// <summary>
    /// Relative offset of the entry header. Only valid after <see cref="Process(long, long, long, ushort)"/> has been called and if the
    /// original entry header had a corresponding 0xFFFFFFFF value.
    /// </summary>
    public long RelativeOffsetOfEntryHeader { get; private set; }

    /// <summary>
    /// Volume number. Only valid after <see cref="Process(long, long, long, ushort)"/> has been called and if the
    /// original entry header had a corresponding 0xFFFF value.
    /// </summary>
    public uint VolumeNumber { get; private set; }
}

internal sealed class NtfsExtraField : ExtraData
{
    internal DateTime? ModifiedUtc { get; }
    internal DateTime? AccessedUtc { get; }
    internal DateTime? CreatedUtc { get; }

    internal NtfsExtraField(ReadOnlySpan<byte> dataBytes)
        : base(ExtraDataType.NtfsExtraField, (ushort)dataBytes.Length, Array.Empty<byte>())
    {
        // APPNOTE 4.5.5: four reserved bytes, then tagged, length-delimited attributes.
        for (var offset = 4; offset + 4 <= dataBytes.Length; )
        {
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(dataBytes.Slice(offset));
            var size = BinaryPrimitives.ReadUInt16LittleEndian(dataBytes.Slice(offset + 2));
            offset += 4;
            if (size > dataBytes.Length - offset)
            {
                break;
            }
            if (tag == 1 && size == 24)
            {
                ModifiedUtc = ReadTime(dataBytes.Slice(offset));
                AccessedUtc = ReadTime(dataBytes.Slice(offset + 8));
                CreatedUtc = ReadTime(dataBytes.Slice(offset + 16));
                break;
            }
            offset += size;
        }
    }

    private static DateTime? ReadTime(ReadOnlySpan<byte> bytes)
    {
        var fileTime = BinaryPrimitives.ReadInt64LittleEndian(bytes);
        // Writers commonly use zero for individual times they do not have.
        return fileTime > 0 && fileTime <= DateTime.MaxValue.ToFileTimeUtc()
            ? DateTime.FromFileTimeUtc(fileTime)
            : null;
    }
}

internal sealed class UnixTimeExtraField : ExtraData
{
    internal (DateTime? Modified, DateTime? Accessed, DateTime? Created) UnicodeTimes { get; }

    internal UnixTimeExtraField(ReadOnlySpan<byte> data)
        : base(ExtraDataType.UnixTimeExtraField, (ushort)data.Length, Array.Empty<byte>())
    {
        if (data.Length < 5)
        {
            return;
        }
        var flags = (RecordedTimeFlag)data[0];
        data = data.Slice(1);
        UnicodeTimes = (
            ReadTime(ref data, flags & RecordedTimeFlag.LastModified),
            ReadTime(ref data, flags & RecordedTimeFlag.LastAccessed),
            ReadTime(ref data, flags & RecordedTimeFlag.Created)
        );
    }

    private static DateTime? ReadTime(ref ReadOnlySpan<byte> data, RecordedTimeFlag flag)
    {
        // The central copy may flag local timestamps that it does not contain.
        if (flag == RecordedTimeFlag.None || data.Length < 4)
        {
            return null;
        }
        var seconds = BinaryPrimitives.ReadInt32LittleEndian(data);
        data = data.Slice(4);
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }

    [Flags]
    private enum RecordedTimeFlag
    {
        None = 0,
        LastModified = 1,
        LastAccessed = 2,
        Created = 4,
    }
}
