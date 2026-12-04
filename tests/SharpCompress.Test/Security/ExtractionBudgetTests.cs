using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Security;

public class ExtractionBudgetTests : TestBase
{
    [Theory]
    [InlineData("Zip.deflate.zip", false)]
    [InlineData("Zip.deflate.zip", true)]
    [InlineData("Tar.tar", false)]
    [InlineData("Tar.tar", true)]
    [InlineData("7Zip.solid.7z", false)]
    [InlineData("7Zip.solid.7z", true)]
    public async Task ArchiveExtraction_ShouldShareTotalBudgetAcrossEntries(
        string fileName,
        bool useAsync
    )
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, fileName);
        using var metadata = ArchiveFactory.OpenArchive(path);
        var sizes = metadata.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Size);
        var total = sizes.Sum();
        var maxEntry = sizes.Max();
        var options = new ExtractionOptions
        {
            MaxEntryBytes = maxEntry,
            MaxTotalBytes = total - 1,
            BufferSize = 4096,
        };

        Assert.True(maxEntry < options.MaxTotalBytes);
        var exception = await Assert.ThrowsAsync<ExtractionException>(() => ExtractAsync(options));
        Assert.Contains(nameof(ExtractionOptions.MaxTotalBytes), exception.Message);
        Assert.Equal(total - 1, OutputLength());

        CleanScratch();
        await ExtractAsync(options with { MaxTotalBytes = total });
        Assert.Equal(total, OutputLength());
        VerifyFilesByExtension();

        long OutputLength() =>
            Directory
                .EnumerateFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);

        async Task ExtractAsync(ExtractionOptions extractionOptions)
        {
            if (useAsync)
            {
                var cancellationToken = TestContext.Current.CancellationToken;
                await using var archive = await ArchiveFactory.OpenAsyncArchive(path);
                await archive.WriteToDirectoryAsync(
                    SCRATCH_FILES_PATH,
                    extractionOptions,
                    cancellationToken: cancellationToken
                );
            }
            else
            {
                using var archive = ArchiveFactory.OpenArchive(path);
                archive.WriteToDirectory(SCRATCH_FILES_PATH, extractionOptions);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ForwardOnlyReader_ShouldStopAtOutputLimit(bool useAsync, bool limitTotal)
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.dd.zip");
        using var metadata = ArchiveFactory.OpenArchive(path);
        var limit = limitTotal ? metadata.TotalUncompressedSize - 1 : 17;
        var options = limitTotal
            ? new ExtractionOptions { MaxTotalBytes = limit }
            : new ExtractionOptions { MaxEntryBytes = limit, BufferSize = 8 };
        using var stream = new ForwardOnlyStream(File.OpenRead(path));
        ExtractionException exception;
        if (useAsync)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                stream,
                cancellationToken: cancellationToken
            );
            exception = await Assert.ThrowsAsync<ExtractionException>(async () =>
                await reader.WriteAllToDirectoryAsync(
                    SCRATCH_FILES_PATH,
                    options,
                    cancellationToken
                )
            );
            Assert.True(reader.Cancelled);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream);
            exception = Assert.Throws<ExtractionException>(() =>
                reader.WriteAllToDirectory(SCRATCH_FILES_PATH, options)
            );
            Assert.True(reader.Cancelled);
        }

        Assert.Contains(
            limitTotal
                ? nameof(ExtractionOptions.MaxTotalBytes)
                : nameof(ExtractionOptions.MaxEntryBytes),
            exception.Message
        );
        var files = Directory.GetFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories);
        if (limitTotal)
        {
            Assert.True(files.Length > 1);
        }
        else
        {
            Assert.Single(files);
        }
        Assert.Equal(limit, files.Sum(file => new FileInfo(file).Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntryExtraction_ShouldLeaveDestinationStreamOpenOnLimitFailure(bool useAsync)
    {
        var options = new ExtractionOptions { MaxTotalBytes = 0 };
        using var archive = ArchiveFactory.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip")
        );
        var entry = archive.Entries.First(entry => !entry.IsDirectory && entry.Size > 0);
        using var output = new MemoryStream();

        var exception = useAsync
            ? await Assert.ThrowsAsync<ExtractionException>(async () =>
                await entry.WriteToAsync(
                    output,
                    options,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
            : Assert.Throws<ExtractionException>(() => entry.WriteTo(output, options));

        Assert.Contains(nameof(ExtractionOptions.MaxTotalBytes), exception.Message);
        Assert.True(output.CanWrite);
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData(-1L, null, nameof(ExtractionOptions.MaxEntryBytes))]
    [InlineData(null, -1L, nameof(ExtractionOptions.MaxTotalBytes))]
    public void ArchiveExtraction_ShouldRejectNegativeLimits(
        long? maxEntry,
        long? maxTotal,
        string property
    )
    {
        using var archive = ArchiveFactory.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "Zip.deflate.zip")
        );
        var options = new ExtractionOptions { MaxEntryBytes = maxEntry, MaxTotalBytes = maxTotal };

        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            "options",
            () => archive.WriteToDirectory(SCRATCH_FILES_PATH, options)
        );
        Assert.Contains(property, exception.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(SCRATCH_FILES_PATH));
    }
}
