using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Compressors;
using SharpCompress.Compressors.LZMA;
using Xunit;

namespace SharpCompress.Test.Streams;

public class LZipDictionarySizeTests
{
    private const int DefaultDictionarySize = 104 * 1024;

    // Random data that repeats only after 300,000 bytes, so out of reach of the default dictionary.
    private static byte[] CreateDistantRepeat()
    {
        var block = new byte[300_000];
        new Random(1).NextBytes(block);
        return [.. block, .. block];
    }

    private static async Task<byte[]> Compress(byte[] data, int? dictionarySize, bool useAsync)
    {
        using var output = new MemoryStream();
        if (useAsync)
        {
            var lzip = dictionarySize is { } size
                ? await LZipStream.CreateAsync(output, CompressionMode.Compress, size, true)
                : await LZipStream.CreateAsync(output, CompressionMode.Compress, true);
            await lzip.WriteAsync(data, 0, data.Length);
            await lzip.DisposeAsync();
        }
        else
        {
            using var lzip = dictionarySize is { } size
                ? LZipStream.Create(output, CompressionMode.Compress, size, true)
                : LZipStream.Create(output, CompressionMode.Compress, true);
            lzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] data)
    {
        using var lzip = LZipStream.Create(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        lzip.CopyTo(output);
        return output.ToArray();
    }

    [Theory]
    [InlineData(4096, 0x0C, 4096)]
    [InlineData(4097, 0xED, 4608)]
    [InlineData(DefaultDictionarySize, 0x71, DefaultDictionarySize)]
    [InlineData(DefaultDictionarySize + 1, 0x51, 112 * 1024)]
    [InlineData(1 << 20, 0x14, 1 << 20)]
    [InlineData((1 << 20) + 1, 0xF5, 9 << 17)]
    [InlineData(1 << 23, 0x17, 1 << 23)]
    public async Task Writes_Dictionary_Size_To_Header(int requested, byte encoded, int actual)
    {
        byte[] data = [1, 2, 3];
        foreach (var useAsync in new[] { false, true })
        {
            var compressed = await Compress(data, requested, useAsync);

            byte[] header = [(byte)'L', (byte)'Z', (byte)'I', (byte)'P', 1, encoded];
            Assert.Equal(header, compressed.Take(6));
            Assert.Equal(actual, LZipStream.ValidateAndReadSize(new MemoryStream(compressed)));
            Assert.Equal(data, Decompress(compressed));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Larger_Dictionary_Finds_Distant_Repeats(bool useAsync)
    {
        var data = CreateDistantRepeat();

        var small = await Compress(data, null, useAsync);
        var large = await Compress(data, 1 << 20, useAsync);

        Assert.True(small.Length > 590_000, $"Default dictionary: {small.Length}");
        Assert.True(large.Length < 310_000, $"1 MiB dictionary: {large.Length}");
        Assert.Equal(data, Decompress(small));
        Assert.Equal(data, Decompress(large));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Default_Is_Unchanged(bool useAsync)
    {
        var data = CreateDistantRepeat();

        Assert.Equal(
            await Compress(data, DefaultDictionarySize, useAsync),
            await Compress(data, null, useAsync)
        );
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4095)]
    [InlineData((1 << 29) + 1)]
    [InlineData(int.MaxValue)]
    public async Task Rejects_Unsupported_Size_Before_Writing(int dictionarySize)
    {
        using var output = new MemoryStream();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LZipStream.Create(output, CompressionMode.Compress, dictionarySize)
        );
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await LZipStream.CreateAsync(output, CompressionMode.Compress, dictionarySize)
        );
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task Rejects_Dictionary_Size_When_Decompressing()
    {
        using var input = new MemoryStream();

        Assert.Throws<ArgumentException>(() =>
            LZipStream.Create(input, CompressionMode.Decompress, 1 << 20)
        );
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await LZipStream.CreateAsync(input, CompressionMode.Decompress, 1 << 20)
        );
    }
}
