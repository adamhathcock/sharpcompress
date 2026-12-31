using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class Rar7CompressionTests : TestBase
{
    private string Fixture(string name) => Path.Combine(TEST_ARCHIVES_PATH, $"Rar7.{name}.rar");

    // Fixed compression vint offsets in the constructed archives. Check each part
    // independently of the library parser, including the solid predecessor.
    [Theory]
    [InlineData("compat", 31, 0x100d81)]
    [InlineData("native", 32, 0x0d81)]
    [InlineData("resume", 34, 0x0d81)]
    [InlineData("mixed", 31, 0x100d81)]
    [InlineData("mixed", 183, 0x0dc1)]
    [InlineData("split.part1", 31, 0x0d81)]
    [InlineData("split.part2", 32, 0x0d81)]
    public void Compression_Info(string name, int offset, int expected)
    {
        var bytes = File.ReadAllBytes(Fixture(name));
        var actual = 0;
        for (var shift = 0; shift <= 21; shift += 7)
        {
            var value = bytes[offset++];
            actual |= (value & 127) << shift;
            if (value < 128)
            {
                Assert.Equal(expected, actual);
                return;
            }
        }
        Assert.Fail("Unterminated compression information");
    }

    private MemoryStream WithInfo(int info)
    {
        // Preserve the three-byte field width, including for padded vints.
        var bytes = File.ReadAllBytes(Fixture("compat"));
        bytes[31] = (byte)(128 | (info & 127));
        bytes[32] = (byte)(128 | ((info >> 7) & 127));
        bytes[33] = (byte)(info >> 14);
        var crc = ~Crc32.Update(Crc32.DefaultSeed, bytes.AsSpan(20, 21));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), crc);
        return new MemoryStream(bytes);
    }

    [Theory]
    [InlineData(0, 15, 0, 4L << 30)]
    [InlineData(1, 15, 0, 4L << 30)]
    [InlineData(1, 16, 0, 8L << 30)]
    [InlineData(1, 9, 0, 64L << 20)]
    [InlineData(1, 9, 1, 66L << 20)]
    [InlineData(1, 8, 31, 63L << 20)]
    [InlineData(1, 23, 0, 1L << 40)]
    public void Dictionary_Declaration(int version, int exponent, int fraction, long expected)
    {
        using var input = WithInfo(
            0x180 | version | (exponent << 10) | (fraction << 15) | (version << 20)
        );
        using var archive = RarArchive.OpenArchive(input);
        var entry = archive.Entries.Single();
        var header = ((RarEntry)entry).FileHeader;
        Assert.Equal(expected, header.WindowSize);
        Assert.Equal(version, header.CompressionVersion);
        Assert.Equal(50, header.CompressionAlgorithm);
        if (expected > 64L << 20)
        {
            Assert.Throws<InvalidFormatException>(() => entry.OpenEntryStream());
        }
        else if (fraction != 0)
        {
            Assert.Throws<NotSupportedException>(() => entry.OpenEntryStream());
        }
    }

    [Theory]
    [InlineData(23, 1)]
    [InlineData(24, 0)]
    [InlineData(31, 31)]
    public void Invalid_Dictionary(int exponent, int fraction)
    {
        using var input = WithInfo(0x181 | (exponent << 10) | (fraction << 15));
        using var archive = RarArchive.OpenArchive(input);
        Assert.Throws<InvalidFormatException>(() => archive.Entries.Single());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(63)]
    public void Unknown_Version_Lists_But_Cannot_Extract(int version)
    {
        using var input = WithInfo(0x100d80 | version);
        using var archive = RarArchive.OpenArchive(input);
        var entry = archive.Entries.Single();
        Assert.Equal("a.txt", entry.Key);
        Assert.Throws<NotSupportedException>(() => entry.OpenEntryStream());
    }

    private static void Verify(int index, IEntry entry, MemoryStream output)
    {
        Assert.Equal(index == 0 ? "a.txt" : "b.txt", entry.Key);
        Assert.Equal(8 - index, entry.Size);
        Assert.Equal(Encoding.ASCII.GetBytes(new string('A', 8 - index)), output.ToArray());
    }

    [Theory]
    [InlineData(166, 0x80, "window")] // Select distance slot 79.
    [InlineData(165, 0x0b, "history")] // Use a cached distance before any match.
    [InlineData(165, 0x0c, "history")] // Match before the first literal.
    [InlineData(43, 120, "table")] // End the block inside its Huffman table.
    public async Task Invalid_Native_Block(int offset, byte value, string reason)
    {
        var bytes = File.ReadAllBytes(Fixture("native"));
        bytes[offset] = value;
        if (offset == 43)
        {
            bytes[42] = (byte)(0x5a ^ bytes[41] ^ value);
        }
        using var input = new MemoryStream(bytes);
        using var archive = RarArchive.OpenArchive(input);
        var error = Assert.Throws<InvalidFormatException>(() =>
            archive.Entries.Single().WriteTo(Stream.Null)
        );
        Assert.Contains(reason, error.Message);

        var token = TestContext.Current.CancellationToken;
        using var source = new NonSeekableStream(new MemoryStream(bytes));
        await using var reader = await ReaderFactory.OpenAsyncReader(
            source,
            ReaderOptions.ForExternalStream,
            token
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        error = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await reader.WriteEntryToAsync(Stream.Null, token)
        );
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public async Task Partial_Reads_Resume_Across_Window_Wrap()
    {
        var token = TestContext.Current.CancellationToken;
        using var source = new NonSeekableStream(File.OpenRead(Fixture("resume")));
        await using var reader = await ReaderFactory.OpenAsyncReader(
            source,
            ReaderOptions.ForExternalStream,
            token
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        await using var stream = await reader.OpenEntryStreamAsync(token);
        var buffer = new byte[997];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
        {
            if (total == 0)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                    await stream.ReadAsync(buffer, 0, buffer.Length, new CancellationToken(true))
                );
            }
            for (var i = 0; i < read; i++)
            {
                Assert.Equal((byte)((total + i) % 33 == 32 ? 'B' : 'A'), buffer[i]);
            }
            total += read;
        }
        Assert.Equal(1229633, total);
    }

    [Theory]
    [InlineData("compat")]
    [InlineData("native")]
    [InlineData("mixed")]
    [InlineData("split.part1")]
    public async Task Archive_Extraction(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var count = name == "mixed" ? 2 : 1;
        using var archive = RarArchive.OpenArchive(Fixture(name));
        var index = 0;
        foreach (var entry in archive.Entries)
        {
            using var output = new MemoryStream();
            entry.WriteTo(output);
            Verify(index++, entry, output);
        }
        Assert.Equal(count, index);
        await using var asyncArchive = await RarArchive.OpenAsyncArchive(
            Fixture(name),
            cancellationToken: token
        );
        index = 0;
        await foreach (var entry in asyncArchive.EntriesAsync.WithCancellation(token))
        {
            using var output = new MemoryStream();
            await entry.WriteToAsync(output, cancellationToken: token);
            Verify(index++, entry, output);
        }
        Assert.Equal(count, index);
    }

    [Theory]
    [InlineData("compat")]
    [InlineData("native")]
    [InlineData("mixed")]
    [InlineData("split.part1")]
    public async Task Forward_Only_Extraction(string name)
    {
        var token = TestContext.Current.CancellationToken;
        foreach (var useAsync in new[] { false, true })
        {
            using var first = new NonSeekableStream(File.OpenRead(Fixture(name)));
            using var second =
                name == "split.part1"
                    ? new NonSeekableStream(File.OpenRead(Fixture("split.part2")))
                    : null;
            Stream[] volumes = second is null ? [first] : [first, second];
            var index = 0;
            if (useAsync)
            {
                await using var reader = (IAsyncReader)
                    RarReader.OpenReader(volumes, ReaderOptions.ForExternalStream);
                while (await reader.MoveToNextEntryAsync(token))
                {
                    using var output = new MemoryStream();
                    await reader.WriteEntryToAsync(output, token);
                    Verify(index++, reader.Entry, output);
                }
            }
            else
            {
                using var reader = RarReader.OpenReader(volumes, ReaderOptions.ForExternalStream);
                while (reader.MoveToNextEntry())
                {
                    using var output = new MemoryStream();
                    reader.WriteEntryTo(output);
                    Verify(index++, reader.Entry, output);
                }
            }
            Assert.Equal(name == "mixed" ? 2 : 1, index);
            Assert.True(first.CanRead);
            Assert.True(second is null || second.CanRead);
        }
    }
}
