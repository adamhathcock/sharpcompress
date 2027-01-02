using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test;

public class FileOpenOptionsTests : TestBase
{
    private static string Input => Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip");

    [Fact]
    public async ValueTask Failed_Writer_Construction_Releases_Exclusive_Handle()
    {
        var path = GetScratchPath("output.zip");
        var options = new ZipWriterOptions(CompressionType.Deflate) { Password = string.Empty };
        Assert.Throws<ArgumentException>(() =>
            WriterFactory.OpenWriter(path, ArchiveType.Zip, options)
        );
        await Assert.ThrowsAsync<ArgumentException>(() =>
            WriterFactory.OpenAsyncWriter(path, ArchiveType.Zip, options).AsTask()
        );
        using var reopened = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None);
    }

    [Fact]
    public async ValueTask Async_Writer_Truncates_And_Can_Be_Reopened()
    {
        var file = new FileInfo(GetScratchPath("output.zip"));
        File.WriteAllBytes(file.FullName, new byte[100_000]);
        var options = new ZipWriterOptions(CompressionType.Deflate);
        options.FileOpenOptions.Mode = FileMode.Truncate;
        await using (
            var writer = await WriterFactory.OpenAsyncWriter(file, ArchiveType.Zip, options)
        )
        {
            using var content = new MemoryStream(new byte[] { 1, 2, 3 });
            await writer.WriteAsync("a.txt", content, null, CancellationToken.None);
        }
        file.Refresh();
        Assert.InRange(file.Length, 1, 10_000);
        using var result = ArchiveFactory.OpenArchive(file);
        Assert.Equal("a.txt", Assert.Single(result.Entries).Key);
    }

    [Theory]
    [InlineData(ArchiveType.Zip, CompressionType.Deflate)]
    [InlineData(ArchiveType.Tar, CompressionType.None)]
    [InlineData(ArchiveType.GZip, CompressionType.GZip)]
    [InlineData(ArchiveType.SevenZip, CompressionType.LZMA2)]
    public void Writer_Replaces_Longer_File(ArchiveType type, CompressionType compression)
    {
        var file = new FileInfo(GetScratchPath("output"));
        File.WriteAllBytes(file.FullName, new byte[100_000]);
        using (var writer = WriterFactory.OpenWriter(file, type, new WriterOptions(compression)))
        {
            using var content = new MemoryStream(new byte[] { 1, 2, 3 });
            writer.Write("a.txt", content, null);
        }
        using var result = file.Open(FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.InRange(result.Length, 1, 10_000);
    }

    [Fact]
    public async ValueTask Unsupported_And_Cancelled_Writers_Preserve_File()
    {
        var path = GetScratchPath("output");
        File.WriteAllText(path, "existing");
        var options = WriterOptions.ForZip();
        Assert.Throws<NotSupportedException>(() =>
            WriterFactory.OpenWriter(path, ArchiveType.Rar, options)
        );
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            WriterFactory.OpenAsyncWriter(path, ArchiveType.Rar, options).AsTask()
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WriterFactory
                .OpenAsyncWriter(path, ArchiveType.Zip, options, new CancellationToken(true))
                .AsTask()
        );
        Assert.Equal("existing", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(FileMode.Append)]
    [InlineData(FileMode.Open)]
    [InlineData(FileMode.OpenOrCreate)]
    public void Writer_Rejects_Nontruncating_Modes(FileMode mode)
    {
        var path = GetScratchPath("output");
        var options = WriterOptions.ForZip();
        options.FileOpenOptions.Mode = mode;
        Assert.Throws<ArgumentException>(() =>
            WriterFactory.OpenWriter(path, ArchiveType.Zip, options)
        );
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async ValueTask CreateNew_Protects_Existing_File()
    {
        var file = new FileInfo(GetScratchPath("output.zip"));
        File.WriteAllText(file.FullName, "existing");
        var options = WriterOptions.ForZip();
        options.FileOpenOptions.Mode = FileMode.CreateNew;
        var zip = new ZipWriterOptions(options);
        Assert.ThrowsAny<IOException>(() =>
            WriterFactory.OpenWriter(file, ArchiveType.Zip, options)
        );
        await Assert.ThrowsAnyAsync<IOException>(() =>
            WriterFactory.OpenAsyncWriter(file, ArchiveType.Zip, options).AsTask()
        );
        using var archive = ZipArchive.CreateArchive();
        Assert.ThrowsAny<IOException>(() => archive.SaveTo(file, zip));
#if NET8_0_OR_GREATER
        Assert.ThrowsAny<IOException>(() => ZipWriter.OpenWriter(file, zip));
        await Assert.ThrowsAnyAsync<IOException>(() =>
            ZipWriter.OpenAsyncWriter(file.FullName, zip).AsTask()
        );
#endif
        Assert.Equal("existing", File.ReadAllText(file.FullName));
        Assert.Equal(FileOptions.None, options.FileOpenOptions.Options);
    }

    [Fact]
    public async ValueTask Readers_Reject_Destructive_Settings_Before_Opening()
    {
        var path = GetScratchPath("input.zip");
        File.Copy(Input, path);
        var options = new ReaderOptions { FileOpenOptions = FileOpenOptions.ForWriting };
        Assert.Throws<ArgumentException>(() => ReaderFactory.OpenReader(path, options));
        Assert.Throws<ArgumentException>(() => ArchiveFactory.OpenArchive(path, options));
        Assert.Throws<ArgumentException>(() => ZipArchive.OpenArchive(path, options));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ArchiveFactory.OpenAsyncArchive(path, options).AsTask()
        );
        options.FileOpenOptions = FileOpenOptions.ForReading with
        {
            Options = FileOptions.DeleteOnClose,
        };
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ReaderFactory.OpenAsyncReader(path, options).AsTask()
        );
        Assert.Equal(File.ReadAllBytes(Input), File.ReadAllBytes(path));
    }

    [Fact]
    public async ValueTask File_Readers_Own_Handles_And_Leave_Options_Unchanged()
    {
        var path = GetScratchPath("input.zip");
        File.Copy(Input, path);
        var options = ReaderOptions.ForExternalStream;
        options.FileOpenOptions.Share = FileShare.None;
        await using (var reader = await ReaderFactory.OpenAsyncReader(path, options))
        {
            Assert.True(await reader.MoveToNextEntryAsync());
        }
        using (var archive = ArchiveFactory.OpenArchive(path, options))
        {
            Assert.NotEmpty(archive.Entries);
        }
        using var reopened = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(options.LeaveStreamOpen);
        Assert.Equal(FileOptions.None, options.FileOpenOptions.Options);
    }

    [Fact]
    public void Supplied_Streams_Ignore_File_Settings()
    {
        using var input = File.OpenRead(Input);
        using (
            var reader = ReaderFactory.OpenReader(
                input,
                ReaderOptions.ForExternalStream with
                {
                    FileOpenOptions = FileOpenOptions.ForWriting,
                }
            )
        )
        {
            Assert.True(reader.MoveToNextEntry());
        }
        Assert.True(input.CanRead);
        using var output = new MemoryStream();
        using (
            WriterFactory.OpenWriter(
                output,
                ArchiveType.Zip,
                WriterOptions.ForZip() with
                {
                    FileOpenOptions = FileOpenOptions.ForReading,
                    LeaveStreamOpen = true,
                }
            )
        ) { }
        Assert.True(output.CanWrite);
    }

    [Fact]
    public async ValueTask Extraction_Uses_Overwrite_And_Validates_Access()
    {
        var path = GetScratchPath("existing");
        File.WriteAllText(path, "existing");
        using var archive = ArchiveFactory.OpenArchive(Input);
        var entry = archive.Entries.First(e => !e.IsDirectory);
        var options = new ExtractionOptions { Overwrite = false };
        Assert.ThrowsAny<IOException>(() => entry.WriteToFile(path, options));
        options.Overwrite = true;
        options.FileOpenOptions.Access = FileAccess.Read;
        Assert.Throws<ArgumentException>(() => entry.WriteToFile(path, options));
        Assert.Equal("existing", File.ReadAllText(path));
        options.FileOpenOptions = FileOpenOptions.ForWriting with { Mode = FileMode.CreateNew };
        await using var reader = await ReaderFactory.OpenAsyncReader(Input);
        while (await reader.MoveToNextEntryAsync())
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToFileAsync(path, options);
                Assert.Equal(reader.Entry.Size, new FileInfo(path).Length);
                return;
            }
        }
        Assert.Fail("Expected a file entry.");
    }
}
