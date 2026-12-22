using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarCleanEofTests
{
    private static byte[] CreateArchiveWithoutEofBlocks(bool gzip)
    {
        using var output = new MemoryStream();
        using (
            var writer = new TarWriter(
                output,
                new TarWriterOptions(CompressionType.None, finalizeArchiveOnClose: false)
                {
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            using var first = new MemoryStream(Encoding.ASCII.GetBytes("hello tar"));
            writer.Write("hello.txt", first, new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            using var second = new MemoryStream(Encoding.ASCII.GetBytes("world"));
            writer.Write("second.txt", second, new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        }

        var tarBytes = output.ToArray();
        if (!gzip)
        {
            return tarBytes;
        }

        using var gzOutput = new MemoryStream();
        using (
            var gzStream = new GZipStream(
                gzOutput,
                CompressionMode.Compress,
                CompressionLevel.Default,
                Encoding.UTF8,
                leaveOpen: true
            )
        )
        {
            gzStream.Write(tarBytes, 0, tarBytes.Length);
        }
        return gzOutput.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Reader_Async_Reads_Archive_Without_Trailing_Zero_Blocks(bool gzip)
    {
        var archive = CreateArchiveWithoutEofBlocks(gzip);
        using var stream = new ForwardOnlyStream(new MemoryStream(archive));
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        var token = TestContext.Current.CancellationToken;

        await using var reader = await ReaderFactory.OpenAsyncReader(
            asyncStream,
            ReaderOptions.ForExternalStream,
            token
        );

        Assert.True(await reader.MoveToNextEntryAsync(token));
        Assert.Equal("hello.txt", reader.Entry.Key);
        using (var content = new MemoryStream())
        {
            await reader.WriteEntryToAsync(content, token);
            Assert.Equal("hello tar", Encoding.ASCII.GetString(content.ToArray()));
        }

        Assert.True(await reader.MoveToNextEntryAsync(token));
        Assert.Equal("second.txt", reader.Entry.Key);
        using (var content = new MemoryStream())
        {
            await reader.WriteEntryToAsync(content, token);
            Assert.Equal("world", Encoding.ASCII.GetString(content.ToArray()));
        }

        Assert.False(await reader.MoveToNextEntryAsync(token));
    }

    [Fact]
    public async Task Tar_Archive_Async_Reads_Archive_Without_Trailing_Zero_Blocks()
    {
        var archive = CreateArchiveWithoutEofBlocks(gzip: false);
        using var stream = new MemoryStream(archive);
        var token = TestContext.Current.CancellationToken;

        await using var tarArchive = await TarArchive.OpenAsyncArchive(
            stream,
            ReaderOptions.ForExternalStream,
            token
        );

        var count = 0;
        await foreach (var entry in tarArchive.EntriesAsync.WithCancellation(token))
        {
            count++;
            using var entryStream = await entry.OpenEntryStreamAsync(token);
            using var content = new MemoryStream();
            await entryStream.CopyToAsync(content, 81920, token);
            Assert.NotEmpty(content.ToArray());
        }

        Assert.Equal(2, count);
    }

    [Fact]
    public async Task Tar_Reader_Async_Reads_Empty_Stream()
    {
        using var stream = new ForwardOnlyStream(new MemoryStream(Array.Empty<byte>()));
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        var token = TestContext.Current.CancellationToken;

        await using var reader = await TarReader.OpenAsyncReader(
            asyncStream,
            ReaderOptions.ForExternalStream,
            token
        );

        Assert.False(await reader.MoveToNextEntryAsync(token));
    }

    [Fact]
    public async Task Tar_Reader_Async_Still_Throws_On_Truncated_Header_Block()
    {
        var valid = CreateArchiveWithoutEofBlocks(gzip: false);
        var truncated = new byte[valid.Length + 100];
        Array.Copy(valid, truncated, valid.Length);

        using var stream = new ForwardOnlyStream(new MemoryStream(truncated));
        using var asyncStream = new AsyncOnlyStream(stream, disposeStream: false);
        var token = TestContext.Current.CancellationToken;

        await using var reader = await TarReader.OpenAsyncReader(
            asyncStream,
            ReaderOptions.ForExternalStream,
            token
        );

        Assert.True(await reader.MoveToNextEntryAsync(token));
        Assert.True(await reader.MoveToNextEntryAsync(token));
        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            await reader.MoveToNextEntryAsync(token)
        );
    }
}
