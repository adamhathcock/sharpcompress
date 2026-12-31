#if !LEGACY_DOTNET
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Services;

internal sealed partial class ArchiveExtractor
{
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

        var files = archiveEntries.FindAll(entry => !entry.IsDirectory);
        var state = new ParallelExtractionState(files, progress);
        RunInParallel(files.Count, GetExtractionThreads(), state, index =>
        {
            var entry = files[index];
            entry.WriteEntryToDirectoryCore(fullDestinationDirectoryPath, options, path =>
                entries.WriteToFile(entry, path, options, budget)
            );
            state.ReportCompleted(entry);
        });
        return true;
    }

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
}
#endif
