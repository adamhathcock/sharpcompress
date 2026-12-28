using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Arc;
using SharpCompress.Readers;
using SharpCompress.Readers.Arc;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Arc;

public class ArcHeaderReadTests : TestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arc_Reader_Preserves_Local_Dos_Time_Per_Entry(bool useAsync)
    {
        using var scope = TestTime.Freeze(-480);
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Arc.uncompressed.arc");
        IEntry first;
        IEntry second;
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                path,
                cancellationToken: token
            );
            Assert.True(await reader.MoveToNextEntryAsync(token));
            first = reader.Entry;
            Assert.True(await reader.MoveToNextEntryAsync(token));
            second = reader.Entry;
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(path);
            Assert.True(reader.MoveToNextEntry());
            first = reader.Entry;
            Assert.True(reader.MoveToNextEntry());
            second = reader.Entry;
        }

        Assert.Equal(new DateTime(2022, 8, 1, 19, 23, 4), first.LastModifiedTime);
        Assert.Equal(DateTimeKind.Local, first.LastModifiedTime?.Kind);
        Assert.Equal(new DateTime(2024, 3, 23, 19, 12, 46), second.LastModifiedTime);
        Assert.Equal(DateTimeKind.Local, second.LastModifiedTime?.Kind);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0x54, 0x5f)] // February 31
    public void Arc_Reader_Omits_Missing_Or_Invalid_Dates(byte high, byte low)
    {
        var header = new byte[29];
        header[0] = 0x1A;
        header[1] = 2;
        header[2] = (byte)'x';
        header[19] = low;
        header[20] = high;
        using var input = new MemoryStream(header);
        using var reader = ArcReader.OpenReader(input);
        Assert.True(reader.MoveToNextEntry());
        Assert.Null(reader.Entry.LastModifiedTime);
    }

    [Fact]
    public async Task Arc_Header_Allows_Partial_Reads()
    {
        var header = new byte[29];
        header[0] = 0x1A;
        header[1] = 2;
        header[2] = (byte)'x';
        using var sync = new ShortReadStream(new MemoryStream(header));
        using var asyncInput = new ShortReadStream(new MemoryStream(header));
        var parser = new ArcEntryHeader(new ArchiveEncoding());
        Assert.Equal("x", parser.ReadHeader(sync)!.Name);
        Assert.Equal("x", (await parser.ReadHeaderAsync(asyncInput, CancellationToken.None))!.Name);
    }

    [Fact]
    public async Task Arc_Header_End_Of_Archive_Marker_Followed_By_Data_Returns_Null()
    {
        // Method 0 is the end-of-archive marker. Found by fuzzing: more bytes after it used to
        // be parsed as a header and the name length became -1 (ArgumentOutOfRangeException).
        var header = new byte[29];
        header[0] = 0x1A;
        header[1] = 0;
        for (var i = 2; i < header.Length; i++)
        {
            header[i] = 0x5A;
        }
        var parser = new ArcEntryHeader(new ArchiveEncoding());
        Assert.Null(parser.ReadHeader(new MemoryStream(header)));
        Assert.Null(await parser.ReadHeaderAsync(new MemoryStream(header), CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arc_Reader_Stops_At_End_Marker_Followed_By_Padding(bool useAsync)
    {
        // Old tools padded files to 128-byte records with 0x1A, so the 0x1A 0x00 end marker
        // can be followed by more bytes.
        var archive = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Arc.uncompressed.arc"));
        var padded = new byte[archive.Length + 128];
        Array.Copy(archive, padded, archive.Length);
        for (var i = archive.Length; i < padded.Length; i++)
        {
            padded[i] = 0x1A;
        }
        using var input = new MemoryStream(padded);
        var count = 0;
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                input,
                cancellationToken: token
            );
            while (await reader.MoveToNextEntryAsync(token))
            {
                count++;
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input);
            while (reader.MoveToNextEntry())
            {
                count++;
            }
        }

        Assert.Equal(3, count);
    }
}
