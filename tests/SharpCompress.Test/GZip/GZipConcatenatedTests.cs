using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Common;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Crypto;
using SharpCompress.Providers;
using SharpCompress.Providers.System;
using SharpCompress.Readers;
using SharpCompress.Readers.GZip;
using SharpCompress.Test.Mocks;
using Xunit;
using CompressionMode = SharpCompress.Compressors.CompressionMode;
using GZipStream = SharpCompress.Compressors.Deflate.GZipStream;

namespace SharpCompress.Test.GZip;

public class GZipConcatenatedTests : TestBase
{
    [Theory]
    [InlineData(true, 255)]
    [InlineData(true, 256)]
    [InlineData(true, 513)]
    [InlineData(false, 513)]
    public async Task Header_Strings_Leave_Payload_Aligned(bool seekable, int length)
    {
        var name = new string('a', length);
        var file = CompressWithHeader(name, new string('c', 257), [1, 2, 3]);
        using (var input = Open(file, seekable))
        using (var reader = GZipReader.OpenReader(input))
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(name, reader.Entry.Key);
            using var entry = reader.OpenEntryStream();
            Assert.Equal([1, 2, 3], ReadAll(entry));
        }
        using var source = new AsyncOnlyStream(Open(file, seekable));
        await using var asyncReader = await GZipReader.OpenAsyncReader(source);
        Assert.True(await asyncReader.MoveToNextEntryAsync());
        Assert.Equal(name, asyncReader.Entry.Key);
        await using var stream = await asyncReader.OpenEntryStreamAsync();
        Assert.Equal([1, 2, 3], await ReadAllAsync(stream));
    }

    // Read one byte at a time, or as much as is available.
    public static TheoryData<bool, int> Sources =>
        new()
        {
            { true, 1 },
            { true, int.MaxValue },
            { false, 1 },
            { false, int.MaxValue },
        };

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task All_Members_Are_Read(bool seekable, int maxReadSize)
    {
        var parts = CreateParts();
        var expected = parts.SelectMany(x => x).ToArray();
        var file = Join(parts.Select(x => Compress(x)));
        await AssertReads(expected, file, seekable, maxReadSize);

        // Padding or other data after the end is ignored.
        foreach (var trailing in new byte[][] { new byte[512], [0x1F], [0x1F, 0x00, 0x8B], [8] })
        {
            await AssertReads(expected, Join([file, trailing]), seekable, maxReadSize);
        }
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Empty_Members_Do_Not_End_The_Data(bool seekable, int maxReadSize)
    {
        var data = Encoding.UTF8.GetBytes("data");
        byte[] empty = [];
        var parts = new[] { empty, empty, data, empty, data, empty };
        await AssertReads(
            Join([data, data]),
            Join(parts.Select(x => Compress(x))),
            seekable,
            maxReadSize
        );
    }

    [Theory]
    [InlineData(true, 8)] // CRC
    [InlineData(true, 4)] // size
    [InlineData(false, 8)]
    [InlineData(false, 4)]
    public async Task Corrupt_Trailer_Of_Any_Member_Is_Rejected(bool seekable, int fromEnd)
    {
        for (var corrupt = 0; corrupt < 3; corrupt++)
        {
            var members = CreateParts().Select(x => Compress(x)).ToArray();
            var member = members[corrupt];
            member[member.Length - fromEnd] ^= 1;
            await AssertRejected<ZlibException, InvalidFormatException>(Join(members), seekable);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Truncated_Later_Member_Is_Rejected(bool seekable)
    {
        var first = Compress(CreateParts()[0]);
        var second = Compress(CreateParts()[2]);
        foreach (
            var length in new[] { 10, second.Length / 2, second.Length - 8, second.Length - 1 }
        )
        {
            await AssertRejected<ZlibException, IncompleteArchiveException>(
                Join([first, second.AsSpan(0, length).ToArray()]),
                seekable
            );
        }

        // Only a part of the header
        await AssertRejected<ZlibException, ZlibException>(
            Join([first, second.AsSpan(0, 5).ToArray()]),
            seekable
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Metadata(bool seekable)
    {
        var first = CompressWithHeader("first.txt", "comment", [1, 2, 3]);
        var second = CompressWithHeader("second.txt", null, [4, 5]);
        var file = Join([first, second]);

        using (var gzip = new GZipStream(Open(file, seekable), CompressionMode.Decompress))
        {
            Assert.Equal([1, 2, 3, 4, 5], ReadAll(gzip));
            Assert.Equal("first.txt", gzip.FileName);
            Assert.Equal("comment", gzip.Comment);
            // The final trailer is consumed on disposal.
            Assert.Equal(file.Length - 8L, gzip.Position);
        }
        await using (var gzip = new GZipStream(Open(file, seekable), CompressionMode.Decompress))
        {
            Assert.Equal([1, 2, 3, 4, 5], await ReadAllAsync(gzip));
            Assert.Equal(file.Length - 8L, gzip.Position);
        }

        await using var reader = await ReaderFactory.OpenAsyncReader(
            Open(file, seekable),
            cancellationToken: CancellationToken.None
        );
        Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
        Assert.Equal("first.txt", reader.Entry.Key);
        // The size of the last member
        Assert.Equal(seekable ? 2 : 0, reader.Entry.Size);
        Assert.False(await reader.MoveToNextEntryAsync(CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task Tar_Can_Be_Split_Across_Members(bool seekable, int maxReadSize)
    {
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        var expected = ReadTar(ReaderFactory.OpenReader(new MemoryStream(tar)));
        Assert.NotEmpty(expected);

        // The first member ends in the first header.
        var file = Join([
            Compress(tar.AsSpan(0, 100).ToArray()),
            Compress([]),
            Compress(tar.AsSpan(100, 5000).ToArray()),
            Compress(tar.AsSpan(5100).ToArray()),
        ]);
        Assert.Equal(
            expected,
            ReadTar(ReaderFactory.OpenReader(Open(file, seekable, maxReadSize)))
        );

        var actual = new List<string>();
        await using var reader = await ReaderFactory.OpenAsyncReader(
            Open(file, seekable, maxReadSize),
            cancellationToken: CancellationToken.None
        );
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            using var output = new MemoryStream();
            await reader.WriteEntryToAsync(output, CancellationToken.None);
            actual.Add(Describe(reader.Entry, output));
        }
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReaderFactory_Rewinds_After_Small_Members_With_Large_Headers(bool useAsync)
    {
        // Looking for 512 bytes of Tar data would consume more than the rewind buffer.
        var small = WithOptionalHeader([1], 40_000);
        var tail = CreateParts()[1];
        var file = Join([small, small, small, small, Compress(tail)]);
        using var input = Open(file, false);
        using var output = new MemoryStream();
        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(input),
                cancellationToken: CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await reader.WriteEntryToAsync(output, CancellationToken.None);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryTo(output);
        }
        Assert.Equal(
            Join([
                [1, 1, 1, 1],
                tail,
            ]),
            output.ToArray()
        );
    }

    [Theory]
    [InlineData(81920, ArchiveType.GZip)]
    [InlineData(262144, ArchiveType.Tar)]
    public void Split_Tar_Detection_Uses_Configured_Rewind_Capacity(
        int capacity,
        ArchiveType expected
    )
    {
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        var file = Join([
            WithOptionalHeader(tar.AsSpan(0, 100).ToArray(), 50_000),
            WithOptionalHeader(tar.AsSpan(100).ToArray(), 50_000),
        ]);
        using var reader = ReaderFactory.OpenReader(
            Open(file, false),
            new ReaderOptions { RewindableBufferSize = capacity }
        );
        Assert.Equal(expected, reader.Type);
        Assert.True(reader.MoveToNextEntry());
        if (expected == ArchiveType.GZip)
        {
            using var output = new MemoryStream();
            reader.WriteEntryTo(output);
            Assert.Equal(tar, output.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Later_Optional_Headers_Are_Fully_Consumed(bool useAsync)
    {
        var first = Compress([1]);
        var next = WithOptionalHeader([2], 300);
        var file = Join([first, next]);
        await using (var gzip = new GZipStream(Open(file, false, 1), CompressionMode.Decompress))
        {
            Assert.Equal([1, 2], useAsync ? await ReadAllAsync(gzip) : ReadAll(gzip));
            Assert.Equal(file.Length - 8L, gzip.Position);
            Assert.Null(gzip.FileName);
            Assert.Null(gzip.Comment);
        }

        // Cut the fixed header, extra length, extra data, name, comment and header CRC.
        foreach (var length in new[] { 3, 9, 11, 200, 315, 325, 331 })
        {
            var truncated = Join([first, next.AsSpan(0, length).ToArray()]);
            await Assert.ThrowsAsync<ZlibException>(async () =>
            {
                await using var gzip = new GZipStream(
                    Open(truncated, false),
                    CompressionMode.Decompress
                );
                _ = useAsync ? await ReadAllAsync(gzip) : ReadAll(gzip);
            });
        }
    }

    private static byte[] WithOptionalHeader(byte[] data, ushort extraLength)
    {
        var member = Compress(data);
        var header = new byte[12 + extraLength + 18];
        member.AsSpan(0, 10).CopyTo(header);
        header[3] = 0x1e; // FHCRC, FEXTRA, FNAME, FCOMMENT
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), extraLength);
        "70000.bin\0comment\0"u8.CopyTo(header.AsSpan(12 + extraLength));
        var crc = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(crc, (ushort)Crc32Stream.Compute(header));
        return [.. header, .. crc, .. member.AsSpan(10)];
    }

    [Fact]
    public void Saved_Archive_Keeps_All_Members()
    {
        var parts = CreateParts();
        using var archive = GZipArchive.OpenArchive(
            new MemoryStream(Join(parts.Select(x => Compress(x))))
        );
        using var saved = new MemoryStream();
        archive.SaveTo(saved, new Writers.GZip.GZipWriterOptions());
        saved.Position = 0;
        using var gzip = new GZipStream(saved, CompressionMode.Decompress);
        Assert.Equal(parts.SelectMany(x => x).ToArray(), ReadAll(gzip));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task System_Deflate_Provider_Reads_Identical_Members(bool seekable)
    {
        var options = new ReaderOptions();
        options.Providers = options.Providers.With(new SystemDeflateCompressionProvider());
        // Matching trailers would let a check against just the final CRC and size pass.
        var member = Compress([1, 2, 3]);
        var file = Join([member, member]);
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        using (var reader = ReaderFactory.OpenReader(Open(file, seekable), options))
        {
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryToFile(destination);
            Assert.Equal([1, 2, 3, 1, 2, 3], File.ReadAllBytes(destination));
        }

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            Open(file, seekable),
            options,
            CancellationToken.None
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(CancellationToken.None));
        await asyncReader.WriteEntryToFileAsync(
            destination,
            cancellationToken: CancellationToken.None
        );
        Assert.Equal([1, 2, 3, 1, 2, 3], File.ReadAllBytes(destination));
    }

    // Such a decoder doesn't tell where its data ends, so only the first member can be read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Custom_Provider_Rejects_Several_Members(bool seekable)
    {
        var options = new ReaderOptions();
        options.Providers = options.Providers.With(new CustomDeflateProvider());
        var member = Compress([1, 2, 3]);
        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());

        using (var reader = ReaderFactory.OpenReader(Open(member, seekable), options))
        {
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryToFile(destination);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(destination));
        }

        var file = Join([member, Compress([4, 5])]);
        using (var reader = ReaderFactory.OpenReader(Open(file, seekable), options))
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<InvalidFormatException>(() => reader.WriteEntryToFile(destination));
        }
        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            Open(file, seekable),
            options,
            CancellationToken.None
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await asyncReader.WriteEntryToFileAsync(
                destination,
                cancellationToken: CancellationToken.None
            )
        );
    }

    private async Task AssertReads(byte[] expected, byte[] file, bool seekable, int maxReadSize)
    {
        Stream Source() => Open(file, seekable, maxReadSize);

        using (var gzip = new GZipStream(Source(), CompressionMode.Decompress))
        {
            Assert.Equal(expected, ReadAll(gzip));
        }
        await using (var gzip = new GZipStream(Source(), CompressionMode.Decompress))
        {
            Assert.Equal(expected, await ReadAllAsync(gzip));
        }

        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        using (var reader = ReaderFactory.OpenReader(Source()))
        {
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryToFile(destination);
            Assert.Equal(expected, File.ReadAllBytes(destination));
            Assert.False(reader.MoveToNextEntry());
        }
        await using (
            var reader = await ReaderFactory.OpenAsyncReader(
                Source(),
                cancellationToken: CancellationToken.None
            )
        )
        {
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await reader.WriteEntryToFileAsync(
                destination,
                cancellationToken: CancellationToken.None
            );
            Assert.Equal(expected, File.ReadAllBytes(destination));
            Assert.False(await reader.MoveToNextEntryAsync(CancellationToken.None));
        }

        if (seekable)
        {
            using var archive = GZipArchive.OpenArchive(Source());
            var entry = archive.Entries.Single();
            entry.WriteToFile(destination);
            Assert.Equal(expected, File.ReadAllBytes(destination));
            await entry.WriteToFileAsync(destination, cancellationToken: CancellationToken.None);
            Assert.Equal(expected, File.ReadAllBytes(destination));
        }
    }

    private async Task AssertRejected<TStream, TEntry>(byte[] file, bool seekable)
        where TStream : Exception
        where TEntry : Exception
    {
        Assert.Throws<TStream>(() =>
        {
            using var gzip = new GZipStream(Open(file, seekable), CompressionMode.Decompress);
            ReadAll(gzip);
        });
        await Assert.ThrowsAsync<TStream>(async () =>
        {
            await using var gzip = new GZipStream(Open(file, seekable), CompressionMode.Decompress);
            await ReadAllAsync(gzip);
        });

        var destination = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        using var reader = ReaderFactory.OpenReader(Open(file, seekable));
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<TEntry>(() => reader.WriteEntryToFile(destination));

        await using var asyncReader = await ReaderFactory.OpenAsyncReader(
            Open(file, seekable),
            cancellationToken: CancellationToken.None
        );
        Assert.True(await asyncReader.MoveToNextEntryAsync(CancellationToken.None));
        await Assert.ThrowsAsync<TEntry>(async () =>
            await asyncReader.WriteEntryToFileAsync(
                destination,
                cancellationToken: CancellationToken.None
            )
        );
    }

    private sealed class CustomDeflateProvider : CompressionProviderBase
    {
        public override CompressionType CompressionType => CompressionType.Deflate;
        public override bool SupportsCompression => false;
        public override bool SupportsDecompression => true;

        public override Stream CreateCompressStream(Stream destination, int compressionLevel) =>
            throw new NotSupportedException();

        // Reads no further than the end of the DEFLATE data.
        public override Stream CreateDecompressStream(Stream source) =>
            new ForwardOnlyStream(
                new SharpCompress.Compressors.Deflate.DeflateStream(
                    new ShortReadStream(source, 1, false),
                    CompressionMode.Decompress
                )
            );
    }

    private static Stream Open(byte[] file, bool seekable, int maxReadSize = int.MaxValue)
    {
        Stream stream = new ShortReadStream(new MemoryStream(file), maxReadSize, seekable);
        return seekable ? stream : new ForwardOnlyStream(stream);
    }

    private static byte[][] CreateParts()
    {
        var random = new byte[70_000];
        new Random(1).NextBytes(random);
        return [Encoding.UTF8.GetBytes("first"), random, new byte[50_000]];
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (
            var gzip = new System.IO.Compression.GZipStream(
                output,
                System.IO.Compression.CompressionLevel.Optimal,
                true
            )
        )
        {
            gzip.Write(data, 0, data.Length);
        }
        // .NET Framework writes nothing at all for empty data.
        return output.Length == 0
            ? [0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 255, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0]
            : output.ToArray();
    }

    private static byte[] CompressWithHeader(string name, string? comment, byte[] data)
    {
        using var output = new MemoryStream();
        using (
            var gzip = new GZipStream(output, CompressionMode.Compress)
            {
                FileName = name,
                Comment = comment,
            }
        )
        {
            gzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static byte[] Join(IEnumerable<byte[]> parts) => parts.SelectMany(x => x).ToArray();

    private static byte[] ReadAll(Stream stream)
    {
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, 81920, CancellationToken.None);
        return output.ToArray();
    }

    private static List<string> ReadTar(IReader reader)
    {
        using var scope = reader;
        var entries = new List<string>();
        while (reader.MoveToNextEntry())
        {
            using var output = new MemoryStream();
            reader.WriteEntryTo(output);
            entries.Add(Describe(reader.Entry, output));
        }
        return entries;
    }

    private static string Describe(IEntry entry, MemoryStream data) =>
        entry.Key + " " + Convert.ToBase64String(data.ToArray());
}
