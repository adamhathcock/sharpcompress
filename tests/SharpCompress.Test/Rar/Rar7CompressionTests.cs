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
using SharpCompress.Compressors.Rar.UnpackV2017;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Streams;
using Xunit;

namespace SharpCompress.Test.Rar;

[Collection(DictionarySizeLimitCollection.Name)]
public class Rar7CompressionTests : TestBase
{
    private string Fixture(string name) => Path.Combine(TEST_ARCHIVES_PATH, $"Rar7.{name}.rar");

    [Theory]
    [InlineData("compat")]
    [InlineData("native")]
    [InlineData("writer.meta")]
    public async Task Version_One_Reports_Rar7(string name)
    {
        using var archive = RarArchive.OpenArchive(Fixture(name));
        Assert.Equal(7, archive.MinVersion);
        Assert.Equal(7, archive.MaxVersion);

        var token = TestContext.Current.CancellationToken;
        await using var asyncArchive = await RarArchive.OpenAsyncArchive(
            Fixture(name),
            cancellationToken: token
        );
        await foreach (var volume in asyncArchive.VolumesAsync.WithCancellation(token))
        {
            var rar = (RarVolume)volume;
            Assert.Equal(7, await rar.MinVersionAsync(token));
            Assert.Equal(7, await rar.MaxVersionAsync(token));
        }
    }

    // Fixed compression vint offsets in the constructed archives. Check each part
    // independently of the library parser, including the solid predecessor.
    [Theory]
    [InlineData("compat", 31, 0x100d81)]
    [InlineData("native", 32, 0x0d81)]
    [InlineData("resume", 34, 0x0d81)]
    [InlineData("fraction", 34, 0x8d81)]
    [InlineData("fraction", 272, 0x108dc1)]
    [InlineData("wide", 37, 0xbd81)]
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
        UpdateHeaderCrc(bytes, 16);
        return new MemoryStream(bytes);
    }

    // These fixture headers all have a one-byte header size.
    private static void UpdateHeaderCrc(byte[] bytes, int start)
    {
        var crc = ~Crc32.Update(Crc32.DefaultSeed, bytes.AsSpan(start + 4, 1 + bytes[start + 4]));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(start), crc);
    }

    [Fact]
    public void Large_Declaration_Only_Allocates_Written_Segments()
    {
        using var limits = new DictionarySizeLimitScope();
        DictionarySizeLimits.Rar5 = 1L << 40;
        using var input = WithInfo(0x100181 | (23 << 10));
        using var archive = RarArchive.OpenArchive(input);
        var entry = archive.Entries.Single();
        if (!Environment.Is64BitProcess)
        {
            Assert.Throws<NotSupportedException>(() => entry.OpenEntryStream());
            return;
        }
        using var output = new MemoryStream();
        entry.WriteTo(output);
        Verify(0, entry, output);
    }

    [Fact]
    public void Short_Matches_And_Literals_Share_The_Active_Segment()
    {
        const int segment = 1 << 20;
        const int capacity = segment + (3 << 15);
        using var window = new Rar5Window(capacity);
        foreach (var boundary in new[] { segment, capacity })
        {
            window.Reset();
            window.Put(0);
            window.CopyMatch(1, boundary - 21);
            window.Put(1);
            window.Put(2);
            window.CopyMatch(2, 16); // Overlap within the active segment.
            window.CopyMatch(2, 4); // Cross the segment boundary or the end of the window.
            window.Put(3);
            window.CopyMatch(3, 3);
            Assert.Equal(boundary + 6, window.Position);
            var output = new byte[26];
            window.CopyTo(boundary - 20, output);
            for (var i = 0; i < 22; i++)
            {
                Assert.Equal((byte)(1 + i % 2), output[i]);
            }
            Assert.Equal(new byte[] { 3, 1, 2, 3 }, output.AsSpan(22).ToArray());
        }

        window.Reset();
        window.Put(5);
        Assert.Throws<InvalidFormatException>(() => window.CopyMatch(2, 4));
        window.CopyMatch(1, 3);
        var afterReset = new byte[4];
        window.CopyTo(0, afterReset);
        Assert.Equal(new byte[] { 5, 5, 5, 5 }, afterReset);
    }

    [Fact]
    public void Fractional_Tail_Matches_Wrap_At_Exact_Size()
    {
        const int capacity = (1 << 20) + (3 << 15);
        using var window = new Rar5Window(capacity);
        var data = new byte[capacity];
        new Random(37).NextBytes(data);
        foreach (var value in data)
        {
            window.Put(value);
        }
        window.CopyMatch(capacity, 29);
        window.CopyMatch(41, 123);
        var output = new byte[152];
        window.CopyTo(capacity, output);
        Assert.True(output.AsSpan(0, 29).SequenceEqual(data.AsSpan(0, 29)));
        for (var i = 0; i < 123; i++)
        {
            Assert.Equal(data[(capacity - 12 + i % 41) % capacity], output[29 + i]);
        }
        Assert.Throws<InvalidFormatException>(() => window.CopyMatch(capacity + 1, 1));
        window.Reset();
        Assert.Throws<InvalidFormatException>(() => window.CopyMatch(1, 1));
        Assert.Throws<InvalidFormatException>(() => window.Read(0, 1));
    }

    [Fact]
    public void Solid_Continuation_Cannot_Resize_The_Window()
    {
        var bytes = File.ReadAllBytes(Fixture("mixed"));
        bytes[184] = 0x23; // Change the native continuation from 1 MiB to 2 MiB.
        UpdateHeaderCrc(bytes, 167);
        using var input = new MemoryStream(bytes);
        using var reader = RarReader.OpenReader(input);
        Assert.True(reader.MoveToNextEntry());
        reader.WriteEntryTo(Stream.Null);
        Assert.True(reader.MoveToNextEntry());
        var error = Assert.Throws<InvalidFormatException>(() => reader.WriteEntryTo(Stream.Null));
        Assert.Contains("dictionary size", error.Message);
    }

    [Fact]
    public void Wide_Distance_Requires_Explicit_Memory_Budget()
    {
        using var archive = RarArchive.OpenArchive(Fixture("wide"));
        var entry = archive.Entries.Single();
        Assert.Equal((4L << 30) + 3590, entry.Size);
        Assert.Throws<InvalidFormatException>(() => entry.OpenEntryStream());
    }

    public static bool LargeMemoryEnabled =>
        Environment.Is64BitProcess
        && Environment.GetEnvironmentVariable("SHARPCOMPRESS_RAR_LARGE") == "1";

    [Theory(
        SkipUnless = nameof(LargeMemoryEnabled),
        Skip = "Set SHARPCOMPRESS_RAR_LARGE=1 with at least 5 GiB available."
    )]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wide_Distance_Extraction(bool useAsync)
    {
        using var limits = new DictionarySizeLimitScope();
        DictionarySizeLimits.Rar5 = 4224L << 20;
        var token = TestContext.Current.CancellationToken;
        using var source = new NonSeekableStream(File.OpenRead(Fixture("wide")));
        var buffer = new byte[65536];
        // B, 4 GiB of A, then a match reaching back to B. A narrowed
        // distance of 1 would produce A instead and fail the payload CRC.
        const long distance = (4L << 30) + 1;
        long total = 0;
        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                source,
                ReaderOptions.ForExternalStream,
                token
            );
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await using var stream = await reader.OpenEntryStreamAsync(token);
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
            {
                Check(count);
            }
        }
        else
        {
            using var archive = RarArchive.OpenArchive(Fixture("wide"));
            using var stream = archive.Entries.Single().OpenEntryStream();
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                Check(count);
            }
        }
        Assert.Equal(distance + 3589, total);

        void Check(int count)
        {
            if (total <= distance && total + count > distance)
            {
                Assert.Equal((byte)'B', buffer[(int)(distance - total)]);
            }
            total += count;
        }
    }

    [Fact]
    public void Stored_Entry_Does_Not_Require_A_Window()
    {
        using var header = WithInfo(1 | (23 << 10));
        var bytes = header.ToArray();
        // Replace the packed data with the original eight bytes and move the end header.
        bytes[23] = 8;
        UpdateHeaderCrc(bytes, 16);
        bytes.AsSpan(41, 8).Fill((byte)'A');
        Array.Copy(bytes, bytes.Length - 8, bytes, 49, 8);
        using var input = new MemoryStream(bytes, 0, 57);
        using var archive = RarArchive.OpenArchive(input);
        var entry = archive.Entries.Single();
        using var output = new MemoryStream();
        entry.WriteTo(output);
        Verify(0, entry, output);
    }

    [Fact]
    public void Independent_Entry_Cannot_Reference_Previous_History()
    {
        var bytes = File.ReadAllBytes(Fixture("mixed"));
        bytes[183] &= 0xbf; // Clear the continuation bit on the native entry.
        UpdateHeaderCrc(bytes, 167);
        using var input = new MemoryStream(bytes);
        using var reader = RarReader.OpenReader(input);
        Assert.True(reader.MoveToNextEntry());
        reader.WriteEntryTo(Stream.Null);
        Assert.True(reader.MoveToNextEntry());
        var error = Assert.Throws<InvalidFormatException>(() => reader.WriteEntryTo(Stream.Null));
        Assert.Contains("history", error.Message);
    }

    [Fact]
    public async Task Unterminated_Compression_Vint()
    {
        var bytes = File.ReadAllBytes(Fixture("compat"));
        bytes.AsSpan(31, 5).Fill(0x80);
        UpdateHeaderCrc(bytes, 16);
        using var input = new MemoryStream(bytes);
        using var archive = RarArchive.OpenArchive(input);
        Assert.Throws<InvalidFormatException>(() => archive.Entries.Single());
        using var source = new NonSeekableStream(new MemoryStream(bytes));
        var token = TestContext.Current.CancellationToken;
        await using var reader = await ReaderFactory.OpenAsyncReader(
            source,
            ReaderOptions.ForExternalStream,
            token
        );
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await reader.MoveToNextEntryAsync(token)
        );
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
        else
        {
            using var output = new MemoryStream();
            entry.WriteTo(output);
            Verify(0, entry, output);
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

    private static void Verify(int index, IEntry entry, MemoryStream output, string name = "")
    {
        Assert.Equal(index == 0 ? "a.txt" : "b.txt", entry.Key);
        if (name == "fraction" && index == 0)
        {
            Assert.Equal(1229101, entry.Size);
            var expected = new byte[1229101];
            expected.AsSpan().Fill((byte)'A');
            // Delta filters straddle the segment boundary and the fractional wrap.
            foreach (var boundary in new[] { 1048576, 1081344 })
            {
                for (var i = 0; i < 32; i++)
                {
                    expected[boundary - 16 + i] = unchecked((byte)(-65 * (i + 1)));
                }
            }
            Assert.True(output.ToArray().AsSpan().SequenceEqual(expected));
            return;
        }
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
    [InlineData("fraction")]
    [InlineData("split.part1")]
    public async Task Archive_Extraction(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var count = name is "mixed" or "fraction" ? 2 : 1;
        using var archive = RarArchive.OpenArchive(Fixture(name));
        var index = 0;
        foreach (var entry in archive.Entries)
        {
            using var output = new MemoryStream();
            entry.WriteTo(output);
            Verify(index++, entry, output, name);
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
            Verify(index++, entry, output, name);
        }
        Assert.Equal(count, index);
    }

    [Theory]
    [InlineData("compat")]
    [InlineData("native")]
    [InlineData("mixed")]
    [InlineData("fraction")]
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
                    Verify(index++, reader.Entry, output, name);
                }
            }
            else
            {
                using var reader = RarReader.OpenReader(volumes, ReaderOptions.ForExternalStream);
                while (reader.MoveToNextEntry())
                {
                    using var output = new MemoryStream();
                    reader.WriteEntryTo(output);
                    Verify(index++, reader.Entry, output, name);
                }
            }
            Assert.Equal(name is "mixed" or "fraction" ? 2 : 1, index);
            Assert.True(first.CanRead);
            Assert.True(second is null || second.CanRead);
        }
    }
}
