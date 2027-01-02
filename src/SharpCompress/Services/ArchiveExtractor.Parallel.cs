#if !LEGACY_DOTNET
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

namespace SharpCompress.Services;

internal sealed partial class ArchiveExtractor
{
    // The same limit as Lzma2ParallelDecoder, which takes it from 7-Zip.
    private const int MaxExtractionThreads = 32;

    private static int GetExtractionThreads() =>
        Math.Min(Environment.ProcessorCount, MaxExtractionThreads);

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

    // Entries within a 7z folder share a compressed stream, so each worker reads
    // one folder in order.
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
