using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Readers;
using SharpCompress.Readers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class UnixTimeExtraFieldTests
{
    private const int ModifiedSeconds = 0x65E72A53; // 2024-03-05 14:21:07 UTC
    private const int AccessedSeconds = 0x65E7C08B; // 2024-03-06 01:02:03 UTC

    private static readonly DateTime Modified = new(2024, 3, 5, 14, 21, 7, DateTimeKind.Utc);
    private static readonly DateTime Accessed = new(2024, 3, 6, 1, 2, 3, DateTimeKind.Utc);

    // Info-ZIP Zip 3.0 (TZ=UTC): "zip -0 ut.zip a.txt" with mtime 2024-03-05 14:21:07
    // and atime 2024-03-06 01:02:03. The local header has "UT" with flags 0x03 and
    // both times; the central directory has flags 0x03 and only the modification time.
    private static readonly byte[] InfoZipArchive = FromHex(
        "504B03040A0000000000A472655886A61036050000000500000005001C00612E"
            + "7478745554090003532AE7658BC0E76575780B00010400000000040000000068"
            + "656C6C6F504B01021E030A0000000000A472655886A610360500000005000000"
            + "050018000000000000000000FF8100000000612E7478745554050003532AE765"
            + "75780B000104000000000400000000504B050600000000010001004B00000044"
            + "0000000000"
    );

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x03)]
    [InlineData(0x07)]
    public void Central_Directory_Form_Keeps_The_Modification_Time(byte flags)
    {
        // The central directory stores only the modification time; the flags
        // still describe the local header.
        var times = CreateField(flags, ModifiedSeconds).UnicodeTimes;

        Assert.Equal(Modified, times.Item1);
        Assert.Null(times.Item2);
        Assert.Null(times.Item3);
    }

    [Fact]
    public void Local_Header_Form_Reads_All_Flagged_Times()
    {
        var times = CreateField(0x03, ModifiedSeconds, AccessedSeconds).UnicodeTimes;

        Assert.Equal(Modified, times.Item1);
        Assert.Equal(Accessed, times.Item2);
        Assert.Null(times.Item3);
    }

    [Theory]
    [InlineData(ModifiedSeconds, 0)] // Odd second, which a DOS timestamp cannot represent.
    [InlineData(ModifiedSeconds, 330)]
    [InlineData(0, -480)] // 1970-01-01 UTC, before the DOS timestamp range.
    public async Task Zip_Archive_And_Reader_Preserve_Unix_Modification_Time(
        int unixSeconds,
        int offsetMinutes
    )
    {
        using var scope = TestTime.Freeze(offsetMinutes);
        var cancellationToken = TestContext.Current.CancellationToken;
        var archiveBytes = (byte[])InfoZipArchive.Clone();
        var modified = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(modified, ModifiedSeconds);
        var replaced = 0;
        for (var i = 0; i + 4 <= archiveBytes.Length; i++)
        {
            if (archiveBytes.AsSpan(i, 4).SequenceEqual(modified))
            {
                BinaryPrimitives.WriteInt32LittleEndian(archiveBytes.AsSpan(i, 4), unixSeconds);
                replaced++;
            }
        }
        Assert.Equal(2, replaced);

        var expected = TestTime.LocalAt(offsetMinutes, unixSeconds);

        using (var archive = ZipArchive.OpenArchive(new MemoryStream(archiveBytes)))
        {
            Assert.Equal(expected, archive.Entries.Single().LastModifiedTime);
        }

        using var reader = ZipReader.OpenReader(
            new MemoryStream(archiveBytes),
            ReaderOptions.ForExternalStream
        );
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(expected, reader.Entry.LastModifiedTime);

        await using (
            var archive = await ZipArchive.OpenAsyncArchive(
                new MemoryStream(archiveBytes),
                cancellationToken: cancellationToken
            )
        )
        {
            var entry = await archive.EntriesAsync.SingleAsync();
            Assert.Equal(expected, entry.LastModifiedTime);
        }

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(archiveBytes),
            ReaderOptions.ForExternalStream,
            cancellationToken
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(cancellationToken));
        Assert.Equal(expected, asyncReader.Entry.LastModifiedTime);
    }

    [Fact]
    public void Missing_Unix_Modification_Time_Uses_Dos_Time()
    {
        using var scope = TestTime.Freeze(330);
        // Local UT flags 0x06: access time and creation time only.
        // The central UT field repeats the flags and has no timestamps.
        var bytes = FromHex(
            "504B0304140000000000A472655800000000000000000000000005000D00612E"
                + "74787455540900068BC0E76500000000504B01021403140000000000A4726558"
                + "000000000000000000000000050005000000000000000000800100000000612E"
                + "7478745554010006504B0506000000000100010038000000300000000000"
        );
        var expected = new DateTime(2024, 3, 5, 14, 21, 8, DateTimeKind.Local);

        using var archive = ZipArchive.OpenArchive(new MemoryStream(bytes));
        Assert.Equal(expected, archive.Entries.Single().LastModifiedTime);

        using var reader = ZipReader.OpenReader(
            new MemoryStream(bytes),
            ReaderOptions.ForExternalStream
        );
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(TestTime.LocalAt(330, AccessedSeconds), reader.Entry.LastAccessedTime);
        Assert.Equal(DateTimeKind.Local, reader.Entry.LastAccessedTime?.Kind);
        Assert.Equal(TestTime.LocalAt(330, 0), reader.Entry.CreatedTime);
        Assert.Equal(DateTimeKind.Local, reader.Entry.CreatedTime?.Kind);
        Assert.Equal(expected, reader.Entry.LastModifiedTime);
    }

    [Fact]
    public void Missing_Unix_And_Dos_Timestamps_Return_Null()
    {
        var bytes = (byte[])InfoZipArchive.Clone();
        Array.Clear(bytes, 10, 4);
        bytes[39] = 0; // Local UT flags
        using var reader = ZipReader.OpenReader(
            new MemoryStream(bytes),
            ReaderOptions.ForExternalStream
        );
        Assert.True(reader.MoveToNextEntry());
        Assert.Null(reader.Entry.LastModifiedTime);
        Assert.Null(reader.Entry.LastAccessedTime);
        Assert.Null(reader.Entry.CreatedTime);
    }

    private static UnixTimeExtraField CreateField(byte flags, params int[] seconds)
    {
        var data = new byte[1 + (4 * seconds.Length)];
        data[0] = flags;
        for (var i = 0; i < seconds.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(1 + (4 * i)), seconds[i]);
        }

        return new UnixTimeExtraField(ExtraDataType.UnixTimeExtraField, (ushort)data.Length, data);
    }

    private static byte[] FromHex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }

        return bytes;
    }
}
