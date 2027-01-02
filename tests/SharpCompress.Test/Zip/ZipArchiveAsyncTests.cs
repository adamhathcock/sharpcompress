using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipArchiveAsyncTests : ArchiveTests
{
    public ZipArchiveAsyncTests() => UseExtensionInsteadOfNameToVerify = true;

    [Fact]
    public async ValueTask Zip_ZipX_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.zipx");

    [Fact]
    public async ValueTask Zip_BZip2_Streamed_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.bzip2.dd.zip");

    [Fact]
    public async ValueTask Zip_BZip2_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.bzip2.zip");

    [Fact]
    public async ValueTask Zip_Deflate_Streamed2_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.deflate.dd-.zip");

    [Fact]
    public async ValueTask Zip_Deflate_Streamed_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.deflate.dd.zip");

    [Fact]
    public async ValueTask Zip_Deflate_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.deflate.zip");

    [Fact]
    public async ValueTask Zip_Deflate64_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.deflate64.zip");

    [Fact]
    public async ValueTask Zip_LZMA_Streamed_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.lzma.dd.zip");

    [Fact]
    public async ValueTask Zip_LZMA_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.lzma.zip");

    [Fact]
    public async ValueTask Zip_PPMd_Streamed_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.ppmd.dd.zip");

    [Fact]
    public async ValueTask Zip_PPMd_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.ppmd.zip");

    [Fact]
    public async ValueTask Zip_None_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.none.zip");

    [Fact]
    public async ValueTask Zip_Zip64_ArchiveStreamRead_Async() =>
        await ArchiveStreamReadAsync("Zip.zip64.zip");

    [Fact]
    public async ValueTask Zip_Shrink_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.shrink.zip");
    }

    [Fact]
    public async ValueTask Zip_Implode_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.implode.zip");
    }

    [Fact]
    public async ValueTask Zip_Reduce1_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.reduce1.zip");
    }

    [Fact]
    public async ValueTask Zip_Reduce2_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.reduce2.zip");
    }

    [Fact]
    public async ValueTask Zip_Reduce3_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.reduce3.zip");
    }

    [Fact]
    public async ValueTask Zip_Reduce4_ArchiveStreamRead_Async()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
        await ArchiveStreamReadAsync("Zip.reduce4.zip");
    }

    [Fact]
    public async ValueTask Zip_Random_Write_Remove_Async()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Zip.deflate.mod.zip");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.noEmptyDirs.zip");
        var modified = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.mod.zip");

        await using (var archive = await ZipArchive.OpenAsyncArchive(unmodified))
        {
            var entry = await archive.EntriesAsync.SingleAsync(x =>
                x.Key.NotNull().EndsWith("jpg", StringComparison.OrdinalIgnoreCase)
            );
            await archive.RemoveEntryAsync(entry);

            var writerOptions = new ZipWriterOptions(CompressionType.Deflate)
            {
                ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(866) },
            };

            await archive.SaveToAsync(scratchPath, writerOptions);
        }
        CompareArchivesByPath(modified, scratchPath, Encoding.GetEncoding(866));
    }

    [Fact]
    public async ValueTask Zip_Random_Write_Add_Async()
    {
        var jpg = Path.Combine(ORIGINAL_FILES_PATH, "jpg", "test.jpg");
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Zip.deflate.mod.zip");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.mod.zip");
        var modified = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.noEmptyDirs.zip");

        await using (var archive = await ZipArchive.OpenAsyncArchive(unmodified))
        {
            await archive.AddEntryAsync("jpg\\test.jpg", jpg);

            var writerOptions = new ZipWriterOptions(CompressionType.Deflate)
            {
                ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(866) },
            };

            await archive.SaveToAsync(scratchPath, writerOptions);
        }
        CompareArchivesByPath(modified, scratchPath, Encoding.GetEncoding(866));
    }

    [Fact]
    public async ValueTask Zip_Create_New_Async()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Zip.deflate.noEmptyDirs.zip");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.noEmptyDirs.zip");

        await using (var archive = (ZipArchive)await ZipArchive.CreateAsyncArchive())
        {
            archive.DeflateCompressionLevel = CompressionLevel.BestSpeed;
            archive.AddAllFromDirectory(ORIGINAL_FILES_PATH);

            var writerOptions = new ZipWriterOptions(CompressionType.Deflate)
            {
                ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 },
            };

            await archive.SaveToAsync(scratchPath, writerOptions);
        }
        CompareArchivesByPath(unmodified, scratchPath);
    }

    [Fact]
    public async ValueTask Zip_Archive_SaveTo_Async_Preserves_Modification_Times()
    {
        var first = new DateTime(2024, 1, 2, 3, 4, 6, DateTimeKind.Local);
        var second = first.AddDays(1);
        var options = new ZipWriterOptions(CompressionType.Deflate) { LeaveStreamOpen = true };
        using var created = new MemoryStream();
        await using (var archive = await ZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync("first.txt", new MemoryStream([1]), true, 1, first);
            await archive.SaveToAsync(created, options);
        }

        using var updated = new MemoryStream();
        created.Position = 0;
        await using (var archive = await ZipArchive.OpenAsyncArchive(created))
        {
            await archive.AddEntryAsync("second.txt", new MemoryStream([2]), true, 1, second);
            await archive.SaveToAsync(updated, options);
        }

        updated.Position = 0;
        await using var result = await ZipArchive.OpenAsyncArchive(updated);
        var entries = await result.EntriesAsync.ToListAsync();
        Assert.Equal([first, second], entries.Select(entry => entry.LastModifiedTime));
    }

    [Fact]
    public async ValueTask Zip_Async_Dispose_Closes_New_Entry_Stream()
    {
        var entryStream = new TestStream(new MemoryStream(Encoding.UTF8.GetBytes("test")));

        await using (var archive = await ZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync(
                "test.txt",
                entryStream,
                closeStream: true,
                size: entryStream.Length
            );
            await archive.SaveToAsync(
                new MemoryStream(),
                new ZipWriterOptions(CompressionType.Deflate)
            );
        }

        Assert.True(entryStream.IsDisposed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async ValueTask Zip_New_Entry_OpenEntryStreamAsync_Rewinds_And_Preserves_Ownership(
        bool closeStream
    )
    {
        var bytes = Encoding.UTF8.GetBytes("test");
        using var source = new TestStream(new MemoryStream(bytes));
        await using (var archive = await ZipArchive.CreateAsyncArchive())
        {
            IArchiveEntry entry = await archive.AddEntryAsync(
                "test.txt",
                source,
                closeStream: closeStream,
                size: source.Length
            );
            for (var i = 0; i < 2; i++)
            {
                source.Position = source.Length;
                using (var opened = await entry.OpenEntryStreamAsync(CancellationToken.None))
                {
                    using var destination = new MemoryStream();
                    await opened.CopyToAsync(destination, 81920, CancellationToken.None);
                    Assert.Equal(bytes, destination.ToArray());
                }
                Assert.False(source.IsDisposed);
            }
        }
        Assert.Equal(closeStream, source.IsDisposed);
    }

    [Fact]
    public async ValueTask Zip_New_Entry_OpenEntryStreamAsync_Cancelled_Does_Not_Rewind()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("test"));
        await using var archive = await ZipArchive.CreateAsyncArchive();
        var entry = await archive.AddEntryAsync("test.txt", source, size: source.Length);
        source.Position = source.Length;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await entry.OpenEntryStreamAsync(cancellation.Token)
        );
        Assert.Equal(source.Length, source.Position);
    }

    [Fact]
    public async ValueTask Zip_New_Directory_OpenEntryStreamAsync()
    {
        await using var archive = await ZipArchive.CreateAsyncArchive();
        var entry = await archive.AddDirectoryEntryAsync("directory");
        using var opened = await entry.OpenEntryStreamAsync(CancellationToken.None);
        Assert.Equal(0, opened.Length);
    }

    [Fact]
    public async ValueTask Zip_Save_New_Entry_Async_Only_Streams()
    {
        using var source = new AsyncOnlyStream(new MemoryStream(Encoding.UTF8.GetBytes("test")));
        using var destination = new MemoryStream();
        using var output = new AsyncOnlyStream(destination, disposeStream: false);
        await using (var archive = await ZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync("test.txt", source, size: source.Length);
            await archive.SaveToAsync(
                output,
                new ZipWriterOptions(CompressionType.Deflate) { LeaveStreamOpen = true },
                CancellationToken.None
            );
        }
        destination.Position = 0;
        await using var reopened = await ZipArchive.OpenAsyncArchive(destination);
        var entry = await reopened.EntriesAsync.SingleAsync();
        var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
        await using var scope = stream.DisposeAsyncScope().ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        Assert.Equal("test", await reader.ReadToEndAsync());
    }

    [Fact]
    public async ValueTask Zip_Deflate_Entry_Stream_Async()
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip")))
        {
            IAsyncArchive archive = await ZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream));
            try
            {
                await foreach (var entry in archive.EntriesAsync.Where(entry => !entry.IsDirectory))
                {
                    await entry.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
                }
            }
            finally
            {
                await archive.DisposeAsync();
            }
        }
        VerifyFiles();
    }

    [Theory]
    [InlineData("Zip.lzma.WinzipAES.zip")]
    [InlineData("Zip.lzma.pkware.zip")]
    public async ValueTask Zip_LZMA_Encrypted_ArchiveFileRead_Async(string archiveName)
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName)))
        {
            await using IAsyncArchive archive = await ZipArchive.OpenAsyncArchive(
                new AsyncOnlyStream(stream),
                new ReaderOptions { Password = "test" }
            );
            await foreach (var entry in archive.EntriesAsync.Where(entry => !entry.IsDirectory))
            {
                await entry.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Fact]
    public async ValueTask Zip_Deflate_Archive_WriteToDirectoryAsync()
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip")))
        {
            IAsyncArchive archive = await ZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream));
            try
            {
                await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
            }
            finally
            {
                await archive.DisposeAsync();
            }
        }
        VerifyFiles();
    }

    [Fact]
    public async ValueTask Zip_Deflate_Archive_WriteToDirectoryAsync_WithProgress()
    {
        var progressReports = new System.Collections.Generic.List<ProgressReport>();
        var progress = new Progress<ProgressReport>(report => progressReports.Add(report));

#if NETFRAMEWORK
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip")))
#else
        await using (
            Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip"))
        )
#endif
        {
            await using IAsyncArchive archive = await ZipArchive.OpenAsyncArchive(
                new AsyncOnlyStream(stream)
            );
            await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH, progress: progress);
        }

        await Task.Delay(1000);
        VerifyFiles();
        Assert.True(progressReports.Count > 0, "Progress reports should be generated");
    }
}
