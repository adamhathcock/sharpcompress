#if !LEGACY_DOTNET
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Services;

internal sealed partial class ArchiveExtractor
{
    // The same limit as Lzma2ParallelDecoder, which takes it from 7-Zip.
    private const int MaxExtractionThreads = 32;

    private bool TryExtractInParallel(
        IArchive archive,
        string fullDestinationDirectoryPath,
        ExtractionOptions options,
        ExtractionBudget? budget,
        IProgress<ProgressReport>? progress
    )
    {
        var archiveEntries = new List<IArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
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
        ExtractFilesInParallel(
            archiveEntries.FindAll(entry => !entry.IsDirectory),
            fullDestinationDirectoryPath,
            options,
            budget,
            progress
        );
        return true;
    }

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
        await ExtractFilesInParallelAsync(
                archiveEntries.FindAll(entry => !entry.IsDirectory),
                fullDestinationDirectoryPath,
                options,
                budget,
                progress,
                cancellationToken
            )
            .ConfigureAwait(false);
        return true;
    }

    private static bool CanOpenConcurrently(IArchiveEntry entry) =>
        entry is Entry { CanOpenConcurrently: true };

    /// <summary>
    /// Checks every destination path and creates the directories. Returns false if extraction
    /// must be sequential.
    /// </summary>
    private static bool PrepareDestinations(
        List<IArchiveEntry> archiveEntries,
        string fullDestinationDirectoryPath,
        ExtractionOptions options
    )
    {
        if (GetExtractionThreads() < 2 || archiveEntries.Count(entry => !entry.IsDirectory) < 2)
        {
            return false;
        }

        // Entries with the same destination depend on archive order. The file system can ignore
        // case on any platform.
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var areUnique = true;
        foreach (var entry in archiveEntries)
        {
            entry.WriteEntryToDirectoryCore(fullDestinationDirectoryPath, options, path =>
                areUnique &= destinations.Add(path)
            );
        }
        return areUnique;
    }

    private void ExtractFilesInParallel(
        List<IArchiveEntry> files,
        string fullDestinationDirectoryPath,
        ExtractionOptions options,
        ExtractionBudget? budget,
        IProgress<ProgressReport>? progress
    )
    {
        var state = new ParallelExtractionState(files, progress);
        RunInParallel(files.Count, GetExtractionThreads(), state, index =>
        {
            var entry = files[index];
            entry.WriteEntryToDirectoryCore(fullDestinationDirectoryPath, options, path =>
                entries.WriteToFile(entry, path, options, budget)
            );
            state.ReportCompleted(entry);
        });
    }

    private async ValueTask ExtractFilesInParallelAsync(
        List<IArchiveEntry> files,
        string fullDestinationDirectoryPath,
        ExtractionOptions options,
        ExtractionBudget? budget,
        IProgress<ProgressReport>? progress,
        CancellationToken cancellationToken
    )
    {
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
    }

    /// <summary>
    /// Extracts the folders of a 7z archive at the same time. The entries of one folder share a
    /// compressed stream, so they are extracted in order.
    /// </summary>
    private bool TryExtractFoldersInParallel(
        IArchive archive,
        string destinationDirectory,
        ExtractionOptions options,
        IProgress<ProgressReport>? progress
    )
    {
        if (archive is not SevenZipArchive { ReaderOptions.EnableParallelism: true } sevenZip)
        {
            return false;
        }

        var archiveEntries = sevenZip.Entries.ToList();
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

        var budget = ExtractionBudget.Create(options);
        var state = new ParallelExtractionState(archiveEntries, progress);
        RunInParallel(openReaders.Count, workerCount, state, index =>
        {
            using var reader = openReaders[index]();
            while (!state.HasFailureBefore(index) && reader.MoveToNextEntry())
            {
                readers.WriteEntryToDirectory(reader, destinationDirectory, options, budget);
                state.ReportCompleted(reader.Entry);
            }
        });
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

    private static List<Func<SevenZipArchive.SevenZipReader>>? GetFolderReaders(
        SevenZipArchive archive,
        List<SevenZipArchiveEntry> archiveEntries,
        string destinationDirectory,
        ExtractionOptions options,
        out int workerCount
    ) =>
        archive.GetFolderReaders(archiveEntries, GetExtractionThreads(), out workerCount)
            is { } openReaders
        && PrepareDestinations(
            archiveEntries.ConvertAll<IArchiveEntry>(entry => entry),
            DirectoryManagement.GetFullDestinationDirectoryPath(destinationDirectory),
            options
        )
            ? openReaders
            : null;

    /// <summary>
    /// Runs the items at the same time, starting them in order. Throws the failure of the
    /// earliest item.
    /// </summary>
    private static void RunInParallel(
        int count,
        int maxThreads,
        ParallelExtractionState state,
        Action<int> extract
    )
    {
        try
        {
            // NoBuffering starts the items in archive order.
            Parallel.ForEach(
                Partitioner.Create(
                    Enumerable.Range(0, count),
                    EnumerablePartitionerOptions.NoBuffering
                ),
                new ParallelOptions { MaxDegreeOfParallelism = maxThreads },
                index =>
                {
                    try
                    {
                        extract(index);
                    }
                    catch (Exception exception)
                    {
                        state.RecordFailure(index, exception);
                        throw;
                    }
                }
            );
        }
        catch (AggregateException)
        {
            state.ThrowFirstFailure();
            throw;
        }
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

    private static int GetExtractionThreads() =>
        Math.Min(Environment.ProcessorCount, MaxExtractionThreads);

    private sealed class ParallelExtractionState(
        IReadOnlyList<IArchiveEntry> files,
        IProgress<ProgressReport>? progress
    )
    {
        private readonly object _gate = new();
        private readonly long _totalBytes = progress is null
            ? 0
            : files.Where(entry => !entry.IsDirectory).Sum(entry => entry.Size);
        private long _bytesRead;
        private int _failedIndex = int.MaxValue;
        private ExceptionDispatchInfo? _failure;

        public void ReportCompleted(IEntry entry)
        {
            if (progress is null)
            {
                return;
            }
            // Report inside the lock so that the byte count never goes down.
            lock (_gate)
            {
                _bytesRead += entry.Size;
                progress.Report(
                    new ProgressReport(entry.Key ?? string.Empty, _bytesRead, _totalBytes)
                );
            }
        }

        public void RecordFailure(int index, Exception exception)
        {
            lock (_gate)
            {
                if (index < _failedIndex)
                {
                    _failedIndex = index;
                    _failure = ExceptionDispatchInfo.Capture(exception);
                }
            }
        }

        public bool HasFailureBefore(int index)
        {
            lock (_gate)
            {
                return _failedIndex < index;
            }
        }

        public void ThrowFirstFailure() => _failure?.Throw();
    }
}
#endif
