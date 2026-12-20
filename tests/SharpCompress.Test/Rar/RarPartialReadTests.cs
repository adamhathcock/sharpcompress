using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// Reading only the start of a compressed entry must not decode (and read) all of it: the unpackers hand data out in
/// small steps, so a caller that wants a header (an image's dimensions, a file type) stops early.
/// </summary>
public class RarPartialReadTests : TestBase
{
    [Theory]
    [InlineData("Rar.large_entry.rar")]
    [InlineData("Rar5.large_entry.rar")]
    public async Task Lazy_Enumeration_Resumes_At_Next_Header_After_Partial_Read(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        using (var archive = RarArchive.OpenArchive(path))
        {
            using var entries = archive.Entries.GetEnumerator();
            Assert.True(entries.MoveNext());
            using (var stream = entries.Current.OpenEntryStream())
            {
                Assert.NotEqual(-1, stream.ReadByte());
            }
            Assert.False(entries.MoveNext());
        }

        await using var asyncArchive = await RarArchive.OpenAsyncArchive(path);
        await using var asyncEntries = asyncArchive.EntriesAsync.GetAsyncEnumerator();
        Assert.True(await asyncEntries.MoveNextAsync());
        using (var stream = await asyncEntries.Current.OpenEntryStreamAsync(CancellationToken.None))
        {
            Assert.Equal(1, await stream.ReadAsync(new byte[1], 0, 1, CancellationToken.None));
        }
        Assert.False(await asyncEntries.MoveNextAsync());
    }

    // Literal streams verified with RAR 7.22. RAR 1.5 exits Huffman-only mode
    // three bytes before the first write. Both have a single byte after the fourth.
    [Theory]
    [InlineData("Rar15.large_entry.rar", false)]
    [InlineData("Rar15.large_entry.rar", true)]
    [InlineData("Rar20.large_entry.rar", false)]
    [InlineData("Rar20.large_entry.rar", true)]
    public async Task Legacy_Rar_Stops_Early_And_Resumes_Through_Last_Byte(
        string archiveName,
        bool useAsync
    )
    {
        using var source = new CountingStream(
            File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName))
        );
        var expected = new byte[256 * 1024 + 1];
        if (archiveName.StartsWith("Rar20", System.StringComparison.Ordinal))
        {
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i] = (byte)(i & 255);
            }
        }
        using var actual = new MemoryStream();
        var prefix = new byte[64];
        if (useAsync)
        {
            await using var archive = await RarArchive.OpenAsyncArchive(
                source,
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                var before = source.BytesRead;
                using var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
                Assert.Equal(
                    prefix.Length,
                    await stream.ReadAsync(prefix, 0, prefix.Length, CancellationToken.None)
                );
                Assert.True(source.BytesRead - before < entry.CompressedSize / 2);
                actual.Write(prefix, 0, prefix.Length);
                await stream.CopyToAsync(actual, 1000, CancellationToken.None);
            }
        }
        else
        {
            using var archive = RarArchive.OpenArchive(source, ReaderOptions.ForExternalStream);
            var entry = archive.Entries.Single();
            var before = source.BytesRead;
            using var stream = entry.OpenEntryStream();
            Assert.Equal(prefix.Length, stream.Read(prefix, 0, prefix.Length));
            Assert.True(source.BytesRead - before < entry.CompressedSize / 2);
            actual.Write(prefix, 0, prefix.Length);
            stream.CopyTo(actual, 1000);
        }
        Assert.True(source.CanRead);
        Assert.Equal(expected, actual.ToArray());
    }

    // One 256 KiB entry of barely compressible data, compressed with -m3 (RAR4: rar 6.24 -ma4, RAR5: rar 7.12)
    [Theory]
    [InlineData("Rar.large_entry.rar")]
    [InlineData("Rar5.large_entry.rar")]
    public void Reading_The_Start_Of_An_Entry_Reads_Only_Part_Of_It(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var expected = ReadWholeEntry(path);
        using var source = new CountingStream(File.OpenRead(path));
        using var archive = RarArchive.OpenArchive(source, ReaderOptions.ForExternalStream);
        var entry = archive.Entries.Single(e => !e.IsDirectory);
        var before = source.BytesRead;

        var start = new byte[64];
        using (var stream = entry.OpenEntryStream())
        {
            Assert.Equal(start.Length, stream.Read(start, 0, start.Length));
        }

        Assert.Equal(expected.Take(64), start);
        Assert.True(
            source.BytesRead - before < entry.CompressedSize / 2,
            $"Read {source.BytesRead - before} of {entry.CompressedSize} compressed bytes for 64 bytes of output"
        );
    }

    [Theory]
    [InlineData("Rar.large_entry.rar")]
    [InlineData("Rar5.large_entry.rar")]
    public async Task Reading_The_Start_Of_An_Entry_Reads_Only_Part_Of_It_Async(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var expected = ReadWholeEntry(path);
        using var source = new CountingStream(File.OpenRead(path));
        await using var archive = await RarArchive.OpenAsyncArchive(
            source,
            ReaderOptions.ForExternalStream,
            CancellationToken.None
        );
        IArchiveEntry? entry = null;
        await foreach (var candidate in archive.EntriesAsync)
        {
            if (!candidate.IsDirectory)
            {
                entry = candidate;
            }
        }
        Assert.NotNull(entry);
        var before = source.BytesRead;

        var start = new byte[64];
        using (var stream = await entry.OpenEntryStreamAsync(CancellationToken.None))
        {
            Assert.Equal(
                start.Length,
                await stream.ReadAsync(start, 0, start.Length, CancellationToken.None)
            );
        }

        Assert.Equal(expected.Take(64), start);
        Assert.True(
            source.BytesRead - before < entry.CompressedSize / 2,
            $"Read {source.BytesRead - before} of {entry.CompressedSize} compressed bytes for 64 bytes of output"
        );
    }

    [Theory]
    [InlineData("Rar.large_entry.rar")]
    [InlineData("Rar5.large_entry.rar")]
    public void Reading_An_Entry_In_Small_Pieces_Gives_The_Whole_Entry(string archiveName)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, archiveName);
        var expected = ReadWholeEntry(path);
        using var archive = RarArchive.OpenArchive(path);
        using var stream = archive.Entries.Single(e => !e.IsDirectory).OpenEntryStream();
        using var actual = new MemoryStream();
        var buffer = new byte[1000];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            actual.Write(buffer, 0, read);
        }

        Assert.Equal(expected, actual.ToArray());
    }

    // Solid RAR 2.9-4 archive (rar 6.24 -ma4 -m3 -s -ds) whose first entry is exactly 64 KiB, so an early
    // write hands out its last bytes before the decoder reads the end-of-block symbol after them, which
    // says that the next entry starts with new tables. Reading in pieces smaller than 64 KiB suspends
    // the decoder at that write: it must still read that symbol, or the next entry fails its CRC.
    private const string SolidEntryEndsAtEarlyWrite = "Rar.solid_entry_ends_at_early_write.rar";

    private static readonly long[] SolidEntrySizes = { 65536, 20000, 2000 };

    [Fact]
    public void Solid_Entry_Ending_At_An_Early_Write_Leaves_The_Next_Entry_Intact()
    {
        using var archive = RarArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, SolidEntryEndsAtEarlyWrite)
        );
        var sizes = archive
            .Entries.Where(e => !e.IsDirectory)
            .Select(e =>
            {
                using var stream = e.OpenEntryStream();
                return ReadInPieces(stream);
            })
            .ToArray();
        Assert.Equal(SolidEntrySizes, sizes);
    }

    [Fact]
    public async Task Solid_Entry_Ending_At_An_Early_Write_Leaves_The_Next_Entry_Intact_Async()
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, SolidEntryEndsAtEarlyWrite)
        );
        var sizes = new System.Collections.Generic.List<long>();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            var buffer = new byte[1000];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
            }
            sizes.Add(total);
        }
        Assert.Equal(SolidEntrySizes, sizes);
    }

    [Fact]
    public void Solid_Entry_Ending_At_An_Early_Write_Leaves_The_Next_Entry_Intact_Reader()
    {
        using var file = File.OpenRead(
            Path.Combine(TEST_ARCHIVES_PATH, SolidEntryEndsAtEarlyWrite)
        );
        using var reader = RarReader.OpenReader(file);
        var sizes = new System.Collections.Generic.List<long>();
        while (reader.MoveToNextEntry())
        {
            using var stream = reader.OpenEntryStream();
            sizes.Add(ReadInPieces(stream));
        }
        Assert.Equal(SolidEntrySizes, sizes);
    }

    private static long ReadInPieces(Stream stream)
    {
        var buffer = new byte[1000];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
        }
        return total;
    }

    private static byte[] ReadWholeEntry(string path)
    {
        using var archive = RarArchive.OpenArchive(path);
        using var stream = archive.Entries.Single(e => !e.IsDirectory).OpenEntryStream();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        Assert.Equal(256 * 1024, copy.Length);
        return copy.ToArray();
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            var read = await inner.ReadAsync(buffer, offset, count, cancellationToken);
            BytesRead += read;
            return read;
        }

#if !LEGACY_DOTNET
        public override async ValueTask<int> ReadAsync(
            System.Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }
#endif

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush() { }

        public override void SetLength(long value) => throw new System.NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new System.NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
