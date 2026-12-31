using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Compressors.LZMA;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class SevenZipLifetimeTests : TestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Consecutive_Lzma2_Folders_Reuse_Only_The_Disposed_Decoders_Window(
        bool asyncRead
    )
    {
        using var input = new MemoryStream();
        var expected = new byte[8192];
        using (var writer = new SevenZipWriter(input, new SevenZipWriterOptions()))
        using (var firstSource = new MemoryStream(new byte[] { 42, 43 }))
        using (var secondSource = new MemoryStream(expected))
        {
            writer.Write("first", firstSource, null);
            writer.Write("second", secondSource, null);
        }

        input.Position = 0;
        await using var archive = asyncRead
            ? await SevenZipArchive.OpenAsyncArchive(input)
            : (IAsyncArchive)SevenZipArchive.OpenArchive(input);
        var entries = asyncRead
            ? await archive.EntriesAsync.ToListAsync()
            : ((IArchive)archive).Entries.ToList();
        using var first = asyncRead
            ? await entries[0].OpenEntryStreamAsync()
            : entries[0].OpenEntryStream();
        if (asyncRead)
        {
            var buffer = new byte[1];
            Assert.Equal(1, await first.ReadAsync(buffer, 0, 1, CancellationToken.None));
            Assert.Equal(42, buffer[0]);
        }
        else
        {
            Assert.Equal(42, first.ReadByte());
        }

        var firstDecoder = Assert.IsType<LzmaStream>(((IStreamStack)first).GetStream<LzmaStream>());
        using var second = asyncRead
            ? await entries[1].OpenEntryStreamAsync()
            : entries[1].OpenEntryStream();
        var secondDecoder = Assert.IsType<LzmaStream>(
            ((IStreamStack)second).GetStream<LzmaStream>()
        );
        Assert.NotSame(firstDecoder, secondDecoder);
        var window = firstDecoder.ReusableLzma2Window;
        Assert.NotNull(window);
        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());

        using var actual = new MemoryStream();
        if (asyncRead)
        {
            await second.CopyToAsync(actual, 81920, CancellationToken.None);
        }
        else
        {
            second.CopyTo(actual);
        }
        Assert.Equal(expected, actual.ToArray());
        await archive.DisposeAsync();
        Assert.Same(window, secondDecoder.ReusableLzma2Window);
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z", false, false)]
    [InlineData("7Zip.LZMA.7z", false, true)]
    [InlineData("7Zip.LZMA.7z", true, false)]
    [InlineData("7Zip.LZMA.7z", true, true)]
    [InlineData("7Zip.LZMA2.7z", false, false)]
    [InlineData("7Zip.LZMA2.7z", false, true)]
    [InlineData("7Zip.LZMA2.7z", true, false)]
    [InlineData("7Zip.LZMA2.7z", true, true)]
    [InlineData("7Zip.solid.7z", false, false)]
    [InlineData("7Zip.solid.7z", false, true)]
    [InlineData("7Zip.solid.7z", true, false)]
    [InlineData("7Zip.solid.7z", true, true)]
    public async Task Reader_Dispose_Releases_Decoder_And_Preserves_Archive(
        string filename,
        bool asyncDispose,
        bool readAll
    )
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            input,
            new ReaderOptions { LeaveStreamOpen = false },
            CancellationToken.None
        );
        using var pool = new SharedArrayPoolRecorder();
        await using var reader = await archive.ExtractAllEntriesAsync();
        var sevenZipReader = Assert.IsType<SevenZipArchive.SevenZipReader>(reader);
        sevenZipReader.DiagnosticsEnabled = true;
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            if (!reader.Entry.IsDirectory)
            {
                var stream = await reader.OpenEntryStreamAsync(CancellationToken.None);
                await using var scope = stream.DisposeAsyncScope().ConfigureAwait(false);
                await stream.CopyToAsync(Stream.Null, Constants.BufferSize, CancellationToken.None);
                if (!readAll)
                {
                    break;
                }
            }
        }

        Assert.NotNull(sevenZipReader.DiagnosticsCurrentFolderStream);
        Assert.NotEmpty(pool.ActiveLengths<byte>());
        try
        {
            if (asyncDispose)
            {
                await reader.DisposeAsync();
                await reader.DisposeAsync();
            }
            else
            {
                sevenZipReader.Dispose();
                sevenZipReader.Dispose();
            }

            Assert.Null(sevenZipReader.DiagnosticsCurrentFolderStream);
            pool.AssertAllReturned();
            Assert.True(input.CanRead);

            // Disposing a borrowed reader must not prevent another extraction.
            var entry = await archive.EntriesAsync.Where(entry => !entry.IsDirectory).FirstAsync();
            var entryStream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await using var scope = entryStream.DisposeAsyncScope().ConfigureAwait(false);
            await entryStream.CopyToAsync(
                Stream.Null,
                Constants.BufferSize,
                CancellationToken.None
            );
        }
        finally
        {
            await archive.DisposeAsync();
        }
        Assert.False(input.CanRead);
    }

    [Theory]
    [InlineData("7Zip.LZMA.7z", false, false)]
    [InlineData("7Zip.LZMA.7z", true, true)]
    [InlineData("7Zip.LZMA2.7z", false, true)]
    [InlineData("7Zip.LZMA2.7z", true, false)]
    [InlineData("7Zip.solid.7z", true, true)]
    public async Task Archive_Async_Dispose_Releases_Cached_Decoder(
        string filename,
        bool leaveOpen,
        bool readAll
    )
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            input,
            new ReaderOptions { LeaveStreamOpen = leaveOpen },
            CancellationToken.None
        );
        using var pool = new SharedArrayPoolRecorder();
        var entry = await archive.EntriesAsync.Where(e => !e.IsDirectory).FirstAsync();
        var entryStream = await entry.OpenEntryStreamAsync(CancellationToken.None);
        await using (entryStream.DisposeAsyncScope())
        {
            if (readAll)
            {
                await entryStream.CopyToAsync(
                    Stream.Null,
                    Constants.BufferSize,
                    CancellationToken.None
                );
            }
            else
            {
                Assert.True(
                    await entryStream.ReadAsync(new byte[1], 0, 1, CancellationToken.None) > 0
                );
            }
        }
        // The archive keeps the folder decoder for the next entry.
        Assert.NotEmpty(pool.ActiveLengths<byte>());

        await archive.DisposeAsync();
        await archive.DisposeAsync();
        pool.AssertAllReturned();
        Assert.Equal(leaveOpen, input.CanRead);
    }
}
