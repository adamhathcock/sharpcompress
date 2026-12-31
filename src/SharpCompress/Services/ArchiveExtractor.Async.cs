using System;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Services;

internal sealed partial class ArchiveExtractor
{
    /// <summary>
    /// Extract to specific directory asynchronously with progress reporting and cancellation support
    /// </summary>
    /// <param name="destinationDirectory">The folder to extract into.</param>
    /// <param name="options">Extraction options.</param>
    /// <param name="progress">Optional progress reporter for tracking extraction progress.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    public async ValueTask WriteToDirectoryAsync(
        IAsyncArchive archive,
        string destinationDirectory,
        ExtractionOptions? options = null,
        IProgress<ProgressReport>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        options ??= new ExtractionOptions();
        var budget = ExtractionBudget.Create(options);
        if (
            await archive.IsSolidAsync().ConfigureAwait(false)
            || archive.Type == ArchiveType.SevenZip
        )
        {
#if !LEGACY_DOTNET
            if (
                await TryExtractFoldersInParallelAsync(
                        archive,
                        destinationDirectory,
                        options,
                        budget,
                        progress,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return;
            }
#endif
            var totalBytes = progress is not null
                ? await archive.TotalUncompressedSizeAsync().ConfigureAwait(false)
                : 0L;
            var bytesRead = 0L;
            await using var reader = await archive.ExtractAllEntriesAsync().ConfigureAwait(false);
            while (await reader.MoveToNextEntryAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();

                await readers
                    .WriteEntryToDirectoryAsync(
                        reader,
                        destinationDirectory,
                        options,
                        budget,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (progress is not null && !reader.Entry.IsDirectory)
                {
                    bytesRead += reader.Entry.Size;
                    progress.Report(
                        new ProgressReport(reader.Entry.Key ?? string.Empty, bytesRead, totalBytes)
                    );
                }
            }
        }
        else
        {
            await WriteToDirectoryAsyncInternal(
                    archive,
                    destinationDirectory,
                    options,
                    progress,
                    budget,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    private async ValueTask WriteToDirectoryAsyncInternal(
        IAsyncArchive archive,
        string destinationDirectory,
        ExtractionOptions options,
        IProgress<ProgressReport>? progress,
        ExtractionBudget? budget,
        CancellationToken cancellationToken
    )
    {
        var fullDestinationDirectoryPath = DirectoryManagement.GetFullDestinationDirectoryPath(
            destinationDirectory
        );

#if !LEGACY_DOTNET
        if (
            await TryExtractInParallelAsync(
                    archive,
                    fullDestinationDirectoryPath,
                    options,
                    budget,
                    progress,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return;
        }
#endif

        var totalBytes = progress is not null
            ? await archive.TotalUncompressedSizeAsync().ConfigureAwait(false)
            : 0L;
        var bytesRead = 0L;

        await foreach (
            var entry in archive
                .EntriesAsync.WithCancellation(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.IsDirectory)
            {
                await entry
                    .WriteEntryToDirectoryAsyncCore(
                        fullDestinationDirectoryPath,
                        options,
                        null,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                continue;
            }

            await entry
                .WriteEntryToDirectoryAsyncCore(
                    fullDestinationDirectoryPath,
                    options,
                    async (path, ct) =>
                        await entries
                            .WriteToFileAsync(entry, path, options, budget, ct)
                            .ConfigureAwait(false),
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (progress is not null)
            {
                bytesRead += entry.Size;
                progress.Report(
                    new ProgressReport(entry.Key ?? string.Empty, bytesRead, totalBytes)
                );
            }
        }
    }
}
