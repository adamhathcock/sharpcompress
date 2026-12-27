using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

public class LZipMultimemberTests : TestBase
{
    private static readonly byte[] First = CreateData(100_000, 1);
    private static readonly byte[] Second = CreateData(70_001, 2);

    private static byte[] CreateData(int length, int seed)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, length).Select(_ => (byte)random.Next(16)).ToArray();
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var lzip = LZipStream.Create(output, CompressionMode.Compress, leaveOpen: true))
        {
            lzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static Stream Open(byte[] data, bool seekable) =>
        seekable ? new MemoryStream(data) : new ForwardOnlyStream(new MemoryStream(data));

    private static byte[] Decompress(byte[] data, bool seekable = true)
    {
        using var lzip = LZipStream.Create(Open(data, seekable), CompressionMode.Decompress);
        using var output = new MemoryStream();
        lzip.CopyTo(output);
        return output.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reads_All_Members(bool seekable)
    {
        byte[] data = [.. Compress(First), .. Compress([]), .. Compress(Second)];
        byte[] expected = [.. First, .. Second];

        Assert.Equal(expected, Decompress(data, seekable));

        using var lzip = LZipStream.Create(Open(data, seekable), CompressionMode.Decompress);
        using var output = new MemoryStream();
        await lzip.CopyToAsync(output);
        Assert.Equal(expected, output.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadByte_Reads_All_Members(bool seekable)
    {
        byte[] data = [.. Compress([1, 2, 3]), .. Compress([]), .. Compress([4, 5])];
        using var lzip = LZipStream.Create(Open(data, seekable), CompressionMode.Decompress);

        int[] values = [.. Enumerable.Range(0, 7).Select(_ => lzip.ReadByte())];

        Assert.Equal([1, 2, 3, 4, 5, -1, -1], values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ignores_Trailing_Data(bool seekable)
    {
        byte[] data = [.. Compress(First), .. Encoding.ASCII.GetBytes("not another lzip member")];

        Assert.Equal(First, Decompress(data, seekable));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Validates_Every_Member(bool seekable)
    {
        var first = Compress(First);
        var second = Compress(Second);
        foreach (var index in new[] { 20, 16, 8 })
        {
            byte[] data = [.. first, .. second];
            data[first.Length - index] ^= 1;
            Assert.Throws<InvalidFormatException>(() => Decompress(data, seekable));

            data = [.. first, .. second];
            data[^index] ^= 1;
            Assert.Throws<InvalidFormatException>(() => Decompress(data, seekable));
        }
    }

    [Fact]
    public void Throws_On_Invalid_Header_Of_Later_Member()
    {
        var first = Compress(First);
        byte[] data = [.. first, .. Compress(Second)];
        data[first.Length + 4] = 2;

        Assert.Throws<InvalidFormatException>(() => Decompress(data));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Rejects_Truncated_Final_Trailer(bool seekable, bool multipleMembers)
    {
        var last = Compress([4, 5]);
        // The missing high byte of the member size would be zero in a complete trailer.
        var truncated = last.Take(last.Length - 1).ToArray();
        byte[] data = multipleMembers ? [.. Compress([1, 2, 3]), .. truncated] : truncated;

        Assert.Throws<InvalidFormatException>(() => Decompress(data, seekable));

        using var lzip = LZipStream.Create(Open(data, seekable), CompressionMode.Decompress);
        await Assert.ThrowsAsync<InvalidFormatException>(() => lzip.CopyToAsync(Stream.Null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reader_Reads_Tar_With_Several_Members(bool seekable)
    {
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        var half = tar.Length / 2;
        byte[] data =
        [
            .. Compress(tar.Take(half).ToArray()),
            .. Compress(tar.Skip(half).ToArray()),
        ];

        using var plain = ReaderFactory.OpenReader(new MemoryStream(tar));
        using var reader = ReaderFactory.OpenReader(Open(data, seekable));
        var expected = ReadEntries(plain);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, ReadEntries(reader));

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(Open(data, seekable));
        var count = 0;
        while (await asyncReader.MoveToNextEntryAsync())
        {
            count++;
        }
        Assert.Equal(expected.Length, count);
    }

    private static string[] ReadEntries(IReader reader)
    {
        var entries = new System.Collections.Generic.List<string>();
        while (reader.MoveToNextEntry())
        {
            using var content = new MemoryStream();
            if (!reader.Entry.IsDirectory)
            {
                reader.WriteEntryTo(content);
            }
            entries.Add($"{reader.Entry.Key} {Convert.ToBase64String(content.ToArray())}");
        }
        return entries.ToArray();
    }
}
