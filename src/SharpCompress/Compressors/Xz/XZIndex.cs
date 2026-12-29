using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Xz;

[CLSCompliant(false)]
public partial class XZIndex
{
    private readonly BinaryReader _reader;
    public long StreamStartPosition { get; private set; }
    public ulong NumberOfRecords { get; private set; }
    public List<XZIndexRecord> Records { get; } = new();

    private readonly bool _indexMarkerAlreadyVerified;

    // Largest value of an XZ variable-length integer (2^63 - 1).
    private const ulong VliMax = long.MaxValue;
    private ulong _totalUnpaddedSize;
    private ulong _totalUncompressedSize;

    /// <summary>
    /// Size of the whole Index field in bytes, from the Index Indicator through the CRC32.
    /// The Backward Size in the Stream Footer must store the same value.
    /// </summary>
    internal long IndexSize { get; private set; }

    public XZIndex(BinaryReader reader, bool indexMarkerAlreadyVerified)
    {
        _reader = reader;
        _indexMarkerAlreadyVerified = indexMarkerAlreadyVerified;
        StreamStartPosition = reader.BaseStream.Position;
        if (indexMarkerAlreadyVerified)
        {
            StreamStartPosition--;
        }
    }

    public static XZIndex FromStream(Stream stream, bool indexMarkerAlreadyVerified)
    {
        var index = new XZIndex(
            new BinaryReader(stream, Encoding.UTF8, true),
            indexMarkerAlreadyVerified
        );
        index.Process();
        return index;
    }

    public void Process()
    {
        if (!_indexMarkerAlreadyVerified)
        {
            VerifyIndexMarker();
        }

        NumberOfRecords = _reader.ReadXZInteger();
        for (ulong i = 0; i < NumberOfRecords; i++)
        {
            var record = XZIndexRecord.FromBinaryReader(_reader);
            ValidateRecord(record);
            Records.Add(record);
        }
        SkipPadding();
        VerifyCrc32();
    }

    private void VerifyIndexMarker()
    {
        var marker = _reader.ReadByteExact();
        if (marker != 0)
        {
            throw new InvalidFormatException("Not an index block");
        }
    }

    // An XZ Index can span 16 GiB. Narrow only the final padding length.
    internal static int GetPaddingSize(long size) => (int)((4 - (size % 4)) % 4);

    private void SkipPadding()
    {
        var padding = GetPaddingSize(_reader.BaseStream.Position - StreamStartPosition);
        if (padding > 0)
        {
            var paddingBytes = _reader.ReadBytesExact(padding);
            if (paddingBytes.Any(b => b != 0))
            {
                throw new InvalidFormatException("Padding bytes were non-null");
            }
        }
    }

    private void VerifyCrc32() => VerifyCrc32(_reader.ReadLittleEndianUInt32());

    private void ValidateRecord(XZIndexRecord record)
    {
        // Same limits as liblzma's index hash: 5 <= Unpadded Size <= 2^63 - 4, and the sums
        // of the (padded) block sizes and of the uncompressed sizes must stay below 2^63.
        if (record.UnpaddedSize < 5 || record.UnpaddedSize > XZBlock.UnpaddedSizeMax)
        {
            throw new InvalidFormatException("Index record has an invalid Unpadded Size");
        }

        var paddedSize = (record.UnpaddedSize + 3) & ~3UL;
        if (paddedSize > VliMax - _totalUnpaddedSize)
        {
            throw new InvalidFormatException("Index total size is too large");
        }
        _totalUnpaddedSize += paddedSize;

        if (record.UncompressedSize > VliMax - _totalUncompressedSize)
        {
            throw new InvalidFormatException("Index total uncompressed size is too large");
        }
        _totalUncompressedSize += record.UncompressedSize;
    }

    private void VerifyCrc32(uint storedCrc)
    {
        // The CRC32 covers the Index Indicator, Number of Records, the records and Index
        // Padding. ReadXZInteger rejects non-minimal encodings and the padding was checked to
        // be zero, so re-encoding the parsed values reproduces those bytes exactly. This also
        // works when the block reader has already consumed the Index Indicator.
        Span<byte> buffer = stackalloc byte[9];
        buffer[0] = 0; // Index Indicator
        var crc = Crc32.Update(Crc32.DefaultSeed, buffer.Slice(0, 1));
        long size = 1;

        var length = EncodeXZInteger(NumberOfRecords, buffer);
        crc = Crc32.Update(crc, buffer.Slice(0, length));
        size += length;
        foreach (var record in Records)
        {
            length = EncodeXZInteger(record.UnpaddedSize, buffer);
            crc = Crc32.Update(crc, buffer.Slice(0, length));
            size += length;
            length = EncodeXZInteger(record.UncompressedSize, buffer);
            crc = Crc32.Update(crc, buffer.Slice(0, length));
            size += length;
        }

        var padding = GetPaddingSize(size);
        buffer.Slice(0, padding).Clear();
        crc = Crc32.Update(crc, buffer.Slice(0, padding));
        size += padding;

        if (~crc != storedCrc)
        {
            throw new InvalidFormatException("Index CRC32 mismatch");
        }
        IndexSize = size + 4;
    }

    private static int EncodeXZInteger(ulong value, Span<byte> destination)
    {
        var i = 0;
        while (value >= 0x80)
        {
            destination[i++] = (byte)(value | 0x80);
            value >>= 7;
        }
        destination[i++] = (byte)value;
        return i;
    }
}
