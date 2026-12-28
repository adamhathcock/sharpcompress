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
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arc_Reader_Stops_At_End_Marker_Before_Padding(bool useAsync)
    {
        var archive = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Arc.uncompressed.arc"));
        var padded = new byte[archive.Length + 128];
        archive.CopyTo(padded, 0);
        using var input = new MemoryStream(padded);
        var count = 0;
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = (IAsyncReader)ArcReader.OpenReader(input);
            while (await reader.MoveToNextEntryAsync(token))
            {
                count++;
            }
        }
        else
        {
            using var reader = ArcReader.OpenReader(input);
            while (reader.MoveToNextEntry())
            {
                count++;
            }
        }

        Assert.Equal(3, count);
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
    public async Task Arc_Header_Name_Without_Terminator_Stays_In_Its_Field()
    {
        // The 13-byte name field has no NUL, and the compressed size after it has no zero byte,
        // so the first zero is in the date field.
        var header = new byte[29];
        header[0] = 0x1A;
        header[1] = 2;
        for (var i = 2; i < 15; i++)
        {
            header[i] = (byte)('A' + i - 2);
        }
        header[15] = 1;
        header[16] = 1;
        header[17] = 1;
        header[18] = 1;
        var parser = new ArcEntryHeader(new ArchiveEncoding());
        Assert.Equal("ABCDEFGHIJKL", parser.ReadHeader(new MemoryStream(header))!.Name);
        Assert.Equal(
            "ABCDEFGHIJKL",
            (await parser.ReadHeaderAsync(new MemoryStream(header), CancellationToken.None))!.Name
        );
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
}
