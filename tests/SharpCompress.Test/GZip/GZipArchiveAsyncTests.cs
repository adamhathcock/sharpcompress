using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.GZip;
using Xunit;

namespace SharpCompress.Test.GZip;

public class GZipArchiveAsyncTests : ArchiveTests
{
    public GZipArchiveAsyncTests() => UseExtensionInsteadOfNameToVerify = true;

    [Fact]
    public async ValueTask GZip_Archive_Generic_Async()
    {
#if NETFRAMEWORK
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#else
        await using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#endif
        await using (var archive = await GZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream)))
        {
            var entry = await archive.EntriesAsync.FirstAsync();
            await entry.WriteToFileAsync(Path.Combine(SCRATCH_FILES_PATH, entry.Key.NotNull()));

            var size = entry.Size;
            var scratch = new FileInfo(Path.Combine(SCRATCH_FILES_PATH, "Tar.tar"));
            var test = new FileInfo(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));

            Assert.Equal(size, scratch.Length);
            Assert.Equal(size, test.Length);
        }
        CompareArchivesByPath(
            Path.Combine(SCRATCH_FILES_PATH, "Tar.tar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar")
        );
    }

    [Fact]
    public async ValueTask GZip_Archive_Async()
    {
#if NETFRAMEWORK
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#else
        await using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#endif
        {
            await using (
                var archive = await GZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream))
            )
            {
                var entry = await archive.EntriesAsync.FirstAsync();
                await entry.WriteToFileAsync(Path.Combine(SCRATCH_FILES_PATH, entry.Key.NotNull()));

                var size = entry.Size;
                var scratch = new FileInfo(Path.Combine(SCRATCH_FILES_PATH, "Tar.tar"));
                var test = new FileInfo(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));

                Assert.Equal(size, scratch.Length);
                Assert.Equal(size, test.Length);
            }
        }
        CompareArchivesByPath(
            Path.Combine(SCRATCH_FILES_PATH, "Tar.tar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar")
        );
    }

    [Fact]
    public async ValueTask GZip_Archive_NoAdd_Async()
    {
        var jpg = Path.Combine(ORIGINAL_FILES_PATH, "jpg", "test.jpg");
#if NETFRAMEWORK
        using Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#else
        await using Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#endif
        await using (var archive = await GZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream)))
        {
            // Shared cached entries avoid synchronous I/O on the async-only source.
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                await archive.AddEntryAsync("jpg\\test.jpg", File.OpenRead(jpg), closeStream: true)
            );
            await archive.SaveToAsync(
                Path.Combine(SCRATCH_FILES_PATH, "Tar.tar.gz"),
                new GZipWriterOptions()
            );
        }
    }

    [Fact]
    public async ValueTask GZip_Archive_Multiple_Reads_Async()
    {
        var inputStream = new MemoryStream();
#if NETFRAMEWORK
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#else
        await using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz")))
#endif
        {
            await stream.CopyToAsync(inputStream);
            inputStream.Position = 0;
        }

        await using var archive = await GZipArchive.OpenAsyncArchive(
            new AsyncOnlyStream(inputStream)
        );
        var archiveEntry = await archive.EntriesAsync.FirstAsync();

        MemoryStream tarStream;
#if NETFRAMEWORK
        using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#else
        await using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#endif
        {
            tarStream = new MemoryStream();
            await entryStream.CopyToAsync(tarStream);
        }
        var size = tarStream.Length;
#if NETFRAMEWORK
        using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#else
        await using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#endif
        {
            tarStream = new MemoryStream();
            await entryStream.CopyToAsync(tarStream);
        }
        Assert.Equal(size, tarStream.Length);
#if NETFRAMEWORK
        using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#else
        await using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#endif
        {
            var result = await TarArchive.IsTarFileAsync(entryStream);
            Assert.True(result);
        }
        Assert.Equal(size, tarStream.Length);
#if NETFRAMEWORK
        using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#else
        await using (var entryStream = await archiveEntry.OpenEntryStreamAsync())
#endif
        {
            tarStream = new MemoryStream();
            await entryStream.CopyToAsync(tarStream);
        }
        Assert.Equal(size, tarStream.Length);
    }

    [Fact]
    public async Task TestGzCrcWithMostSignificantBitNotNegative_Async()
    {
#if NETFRAMEWORK
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#else
        await using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#endif
        await using var archive = await GZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream));
        await foreach (var entry in archive.EntriesAsync.Where(entry => !entry.IsDirectory))
        {
            Assert.InRange(entry.Crc, 0L, 0xFFFFFFFFL);
        }
    }

    [Fact]
    public async Task TestGzArchiveTypeGzip_Async()
    {
#if NETFRAMEWORK
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#else
        await using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
#endif
        await using var archive = await GZipArchive.OpenAsyncArchive(new AsyncOnlyStream(stream));
        Assert.Equal(archive.Type, ArchiveType.GZip);
    }

    [Fact]
    public async ValueTask GZip_Create_New_Async()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        var filePath = Path.Combine(scratchPath, "test.gz");
        if (!Directory.Exists(scratchPath))
        {
            Directory.CreateDirectory(scratchPath);
        }
        await using (var archive = (GZipArchive)await GZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync("Tar.tar", Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
            await archive.SaveToAsync(filePath, new GZipWriterOptions(CompressionLevel.BestSpeed));
        }
        var scratchPath2 = Path.Combine(SCRATCH_FILES_PATH, Guid.NewGuid().ToString());
        if (!Directory.Exists(scratchPath2))
        {
            Directory.CreateDirectory(scratchPath2);
        }

#if NETFRAMEWORK
        using var fileStream = File.OpenRead(filePath);
#else
        await using var fileStream = File.OpenRead(filePath);
#endif
        await using var archive2 = await GZipArchive.OpenAsyncArchive(
            new AsyncOnlyStream(fileStream)
        );
        await foreach (var entry in archive2.EntriesAsync)
        {
            await entry.WriteToDirectoryAsync(scratchPath2);
        }
        CompareFilesByPath(
            Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"),
            Path.Combine(scratchPath2, "Tar.tar")
        );
    }

    [Fact]
    public async ValueTask GZip_Async_Dispose_Closes_New_Entry_Stream()
    {
        var entryStream = new TestStream(new MemoryStream(new byte[] { 1, 2, 3 }));

        await using (var archive = await GZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync(
                "test.bin",
                entryStream,
                closeStream: true,
                size: entryStream.Length
            );
            await archive.SaveToAsync(new MemoryStream(), new GZipWriterOptions());
        }

        Assert.True(entryStream.IsDisposed);
    }

    [Fact]
    public async ValueTask GZip_Archive_SaveTo_Async_Preserves_Modification_Time()
    {
        var modificationTime = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Local);
        using var destination = new MemoryStream();
        await using (var archive = (GZipArchive)await GZipArchive.CreateAsyncArchive())
        {
            await archive.AddEntryAsync(
                "contents.bin",
                new MemoryStream(new byte[] { 1, 2, 3, 4 }),
                size: 4,
                modified: modificationTime
            );
            await archive.SaveToAsync(destination, new GZipWriterOptions());
        }

        destination.Position = 0;
        await using var result = await GZipArchive.OpenAsyncArchive(destination);
        var entry = await result.EntriesAsync.FirstAsync();

        Assert.Equal(modificationTime, entry.LastModifiedTime);
    }

    [Fact]
    public async ValueTask GZip_Archive_IsGZipFileAsync_ReturnsFalse_For_Truncated_Header()
    {
        using var stream = new MemoryStream(new byte[] { 0x1F, 0x8B, 8 });

        Assert.False(await GZipArchive.IsGZipFileAsync(stream));
    }
}
