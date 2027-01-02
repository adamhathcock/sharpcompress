#if !LEGACY_DOTNET
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Services;

internal sealed partial class ArchiveExtractor
{
    private async ValueTask<bool> TryExtractInParallelAsync(
        IAsyncArchive archive,
        string fullDestinationDirectoryPath,
        ExtractionOptions options,
        ExtractionBudget? budget,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken
    )
    {
        var archiveEntries = new List<IArchiveEntry>();
        await foreach (
            var entry in archive
                .EntriesAsync.WithCancellation(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanOpenConcurrently(entry))
            {
                return false;
            }
            archiveEntries.Add(entry);
        }

        if (!PrepareDestinations(archiveEntries, fullDestinationDirectoryPath, options))
        {
            return false;
        }

        var files = archiveEntries.FindAll(entry => !entry.IsDirectory);
        var state = new ParallelExtractionState(files, progress);
        await RunInParallelAsync(
                files.Count,
                GetExtractionThreads(),
                state,
                async (index, workerToken) =>
                {
                    var entry = files[index];
                    await entry
                        .WriteEntryToDirectoryAsyncCore(
                            fullDestinationDirectoryPath,
                            options,
                            async (path, ct) =>
                                await entries
                                    .WriteToFileAsync(entry, path, options, budget, ct)
                                    .ConfigureAwait(false),
                            workerToken
                        )
                        .ConfigureAwait(false);
                    state.ReportCompleted(entry);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        return true;
    }

    private async ValueTask<bool> TryExtractFoldersInParallelAsync(
        IAsyncArchive archive,
        string destinationDirectory,
        ExtractionOptions options,
        ExtractionBudget? budget,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken
    )
    {
        if (archive is not SevenZipArchive { ReaderOptions.EnableParallelism: true } sevenZip)
        {
            return false;
        }

        var archiveEntries = new List<SevenZipArchiveEntry>();
        await foreach (
            var entry in sevenZip
                .EntriesAsync.WithCancellation(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            archiveEntries.Add(entry);
        }
        var openReaders = GetFolderReaders(
            sevenZip,
            archiveEntries,
            destinationDirectory,
            options,
            out var workerCount
        );
        if (openReaders is null)
        {
            return false;
        }

        var state = new ParallelExtractionState(archiveEntries, progress);
        await RunInParallelAsync(
                openReaders.Count,
                workerCount,
                state,
                async (index, workerToken) =>
                {
                    var reader = openReaders[index]();
                    await using var scope = reader.ConfigureAwait(false);
                    while (await reader.MoveToNextEntryAsync(workerToken).ConfigureAwait(false))
                    {
                        await readers
                            .WriteEntryToDirectoryAsync(
                                reader,
                                destinationDirectory,
                                options,
                                budget,
                                workerToken
                            )
                            .ConfigureAwait(false);
                        state.ReportCompleted(reader.Entry);
                    }
                },
                cancellationToken
            )
            .ConfigureAwait(false);
        return true;
    }

    private static async ValueTask RunInParallelAsync(
        int count,
        int maxThreads,
        ParallelExtractionState state,
        Func<int, CancellationToken, ValueTask> extract,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await Parallel
                .ForEachAsync(
                    Enumerable.Range(0, count),
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = maxThreads,
                        CancellationToken = cancellationToken,
                    },
                    async (index, workerToken) =>
                    {
                        try
                        {
                            await extract(index, workerToken).ConfigureAwait(false);
                        }
                        // A failure cancels the other workers. Their cancellation is not the cause.
                        catch (Exception exception)
                            when (exception is not OperationCanceledException
                                || !workerToken.IsCancellationRequested
                            )
                        {
                            state.RecordFailure(index, exception);
                            throw;
                        }
                    }
                )
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.ThrowFirstFailure();
            throw;
        }
    }
}
#endif
