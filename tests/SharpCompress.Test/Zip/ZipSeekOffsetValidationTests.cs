using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Zip;

// Offsets and sizes from the archive must not reach Stream.Seek as negative positions, which
// would surface as a raw IOException instead of a library exception.
public class ZipSeekOffsetValidationTests
{
    // An end record with ZIP64 sentinels at the start of the stream leaves no room for the locator.
    private const string Zip64EndRecordAtStart = "504b050600000000ffffffff00000000000000000000";

    // A ZIP64 end record whose central directory offset is 0x8000000000000000.
    private const string Zip64DirectoryOffsetAboveLongMax =
        "504b06062c000000000000002d002d00000000000000000000000000000000000000000000000000"
        + "00000000000000000000000000000080504b06070000000000000000000000000100000050"
        + "4b050600000000ffffffffffffffffffffffff0000";

    // One stored entry "a.txt" whose central directory offset is in a ZIP64 extra field as
    // 0xFFFFFFFFFFFFFF00.
    private const string Zip64LocalHeaderOffsetAboveLongMax =
        "504b0304140000000000000021008316dc8c010000000100000005000000612e74787478504b0102"
        + "1400140000000000000021008316dc8c010000000100000005000c0000000000000000000000ffff"
        + "ffff612e7478740100080000ffffffffffffff504b050600000000010001003f000000240000000000";

    // One stored entry "a.txt" with a data descriptor whose central directory sizes are
    // 0x7FFFFFFFFFFFFFF0, so the position after its data would overflow.
    private const string CompressedSizeOverflowsPosition =
        "504b0304140008000000000021008316dc8c010000000100000005000000612e74787478504b0102"
        + "1400140008000000000021008316dc8cffffffffffffffff050014000000000000000000000000"
        + "000000612e74787401001000f0ffffffffffff7ff0ffffffffffff7f504b0506000000000100010047"
        + "000000240000000000";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip64_End_Record_At_Stream_Start_Throws_ArchiveException(bool async) =>
        await Assert.ThrowsAsync<ArchiveException>(() =>
            ReadAll(FromHex(Zip64EndRecordAtStart), async)
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip64_Directory_Offset_Above_Long_Max_Throws_InvalidFormatException(
        bool async
    ) =>
        await Assert.ThrowsAsync<InvalidFormatException>(() =>
            ReadAll(FromHex(Zip64DirectoryOffsetAboveLongMax), async)
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip64_Local_Header_Offset_Above_Long_Max_Throws_ArchiveException(
        bool async
    ) =>
        await Assert.ThrowsAsync<ArchiveException>(() =>
            ReadAll(FromHex(Zip64LocalHeaderOffsetAboveLongMax), async)
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Compressed_Size_That_Overflows_Position_Throws_ArchiveException(bool async) =>
        await Assert.ThrowsAsync<ArchiveException>(() =>
            ReadAll(FromHex(CompressedSizeOverflowsPosition), async)
        );

    private static async Task ReadAll(byte[] bytes, bool async)
    {
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                using var stream = await entry.OpenEntryStreamAsync();
                await stream.CopyToAsync(Stream.Null);
            }
        }
        else
        {
            using var archive = ZipArchive.OpenArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.OpenEntryStream();
                stream.CopyTo(Stream.Null);
            }
        }
    }

    private static byte[] FromHex(string hex) =>
        Enumerable
            .Range(0, hex.Length / 2)
            .Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16))
            .ToArray();
}
