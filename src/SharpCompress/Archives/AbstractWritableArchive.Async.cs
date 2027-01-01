using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Options;

namespace SharpCompress.Archives;

public abstract partial class AbstractWritableArchive<TEntry, TVolume, TOptions>
    where TEntry : IArchiveEntry
    where TVolume : IVolume
    where TOptions : IWriterOptions
{
    public override IAsyncEnumerable<TEntry> EntriesAsync => GetCurrentEntriesAsync();

    private async IAsyncEnumerable<TEntry> GetCurrentEntriesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await foreach (
            var entry in OldEntriesAsync.WithCancellation(cancellationToken).ConfigureAwait(false)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
        }
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var entry in newEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!removedEntries.Contains(entry))
            {
                yield return entry;
            }
        }
    }

    private IAsyncEnumerable<TEntry> OldEntriesAsync =>
        LoadOriginalEntriesAsync().Where(x => !removedEntries.Contains(x));

    private async IAsyncEnumerable<TEntry> LoadOriginalEntriesAsync(
        int index = 0,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (index < originalEntries.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return originalEntries[index++];
            }
            if (originalEntriesLoaded)
            {
                yield break;
            }

            // The cached loader outlives individual enumerations and must not
            // retain a caller's cancellation token after that enumeration ends.
            originalEntriesAsyncSource ??= base.EntriesAsync.GetAsyncEnumerator(
                CancellationToken.None
            );
            try
            {
                while (await originalEntriesAsyncSource.MoveNextAsync().ConfigureAwait(false))
                {
                    if (originalEntriesAsyncRead++ < originalEntries.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        continue;
                    }
                    originalEntries.Add(originalEntriesAsyncSource.Current);
                    break;
                }
            }
            catch
            {
                await originalEntriesAsyncSource.DisposeAsync().ConfigureAwait(false);
                originalEntriesAsyncSource = LoadEntriesAsync(VolumesAsync)
                    .GetAsyncEnumerator(CancellationToken.None);
                originalEntriesAsyncRead = 0;
                throw;
            }
            if (index == originalEntries.Count)
            {
                await originalEntriesAsyncSource.DisposeAsync().ConfigureAwait(false);
                originalEntriesAsyncSource = null;
                originalEntriesLoaded = true;
            }
        }
    }

    private async ValueTask RebuildModifiedCollectionAsync()
    {
        modifiedEntriesCurrent = false;
        if (pauseRebuilding)
        {
            // Disposing the synchronous pause must not perform synchronous I/O for async callers.
            asyncRebuildPending = true;
            return;
        }
        hasModifications = true;
        asyncRebuildPending = false;
        newEntries.RemoveAll(v => removedEntries.Contains(v));
        modifiedEntries.Clear();
        await foreach (var entry in OldEntriesAsync.ConfigureAwait(false))
        {
            modifiedEntries.Add(entry);
        }
        modifiedEntries.AddRange(newEntries);
        modifiedEntriesCurrent = true;
    }

    public async ValueTask RemoveEntryAsync(TEntry entry)
    {
        if (MarkRemoved(entry) && !TryRemoveModifiedEntry(entry))
        {
            await RebuildModifiedCollectionAsync().ConfigureAwait(false);
        }
    }

    ValueTask<bool> IArchiveKeyLookup.ContainsKeyAsync(
        string key,
        CancellationToken cancellationToken
    ) => DoesKeyMatchExistingAsync(NormalizeKey(key), cancellationToken);

    private async ValueTask<bool> DoesKeyMatchExistingAsync(
        string key,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (keyCounts?.ContainsKey(key) == true)
        {
            return true;
        }
        if (!originalEntriesLoaded || indexedOriginalCount < originalEntries.Count)
        {
            await foreach (
                var entry in LoadOriginalEntriesAsync(indexedOriginalCount, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                if (IndexOriginal(entry, key))
                {
                    return true;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        return false;
    }

    public async ValueTask<TEntry> AddEntryAsync(
        string key,
        Stream source,
        bool closeStream,
        long size = 0,
        DateTime? modified = null,
        CancellationToken cancellationToken = default
    )
    {
        if (key.Length > 0 && key[0] is '/' or '\\')
        {
            key = key.Substring(1);
        }
        var normalized = NormalizeKey(key);
        if (await DoesKeyMatchExistingAsync(normalized, cancellationToken).ConfigureAwait(false))
        {
            throw new ArchiveException("Cannot add entry with duplicate key: " + key);
        }
        var entry = CreateEntry(key, source, size, modified, closeStream);
        if (!TryAppendEntry(entry, normalized))
        {
            await RebuildModifiedCollectionAsync().ConfigureAwait(false);
        }
        return entry;
    }

    public async ValueTask<TEntry> AddDirectoryEntryAsync(
        string key,
        DateTime? modified = null,
        CancellationToken cancellationToken = default
    )
    {
        if (key.Length > 0 && key[0] is '/' or '\\')
        {
            key = key.Substring(1);
        }
        var normalized = NormalizeKey(key);
        if (await DoesKeyMatchExistingAsync(normalized, cancellationToken).ConfigureAwait(false))
        {
            throw new ArchiveException("Cannot add entry with duplicate key: " + key);
        }
        var entry = CreateDirectoryEntry(key, modified);
        if (!TryAppendEntry(entry, normalized))
        {
            await RebuildModifiedCollectionAsync().ConfigureAwait(false);
        }
        return entry;
    }

    public async ValueTask SaveToAsync(
        Stream stream,
        TOptions options,
        CancellationToken cancellationToken = default
    )
    {
        var activeNewEntries = newEntries.Where(x => !removedEntries.Contains(x)).ToList();
        //reset streams of new entries
        activeNewEntries
            .Cast<IWritableArchiveEntry>()
            .ForEach(x => x.Stream.Seek(0, SeekOrigin.Begin));
        await SaveToAsync(stream, options, OldEntriesAsync, activeNewEntries, cancellationToken)
            .ConfigureAwait(false);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        originalEntriesSource?.Dispose();
        if (originalEntriesAsyncSource is not null)
        {
            await originalEntriesAsyncSource.DisposeAsync().ConfigureAwait(false);
        }
        originalEntries.Cast<Entry>().ForEach(x => x.Close());
        newEntries.Cast<Entry>().ForEach(x => x.Close());
        removedEntries.Cast<Entry>().ForEach(x => x.Close());
        modifiedEntries.Cast<Entry>().ForEach(x => x.Close());
    }

    protected abstract ValueTask SaveToAsync(
        Stream stream,
        TOptions options,
        IAsyncEnumerable<TEntry> oldEntries,
        IEnumerable<TEntry> newEntries,
        CancellationToken cancellationToken = default
    );
}
