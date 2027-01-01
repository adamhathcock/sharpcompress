using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.IO;
using SharpCompress.Writers;

namespace SharpCompress.Archives;

public abstract partial class AbstractWritableArchive<TEntry, TVolume, TOptions>
    : AbstractArchive<TEntry, TVolume>,
        IWritableArchive<TOptions>,
        IWritableAsyncArchive<TOptions>,
        IArchiveKeyLookup
    where TEntry : IArchiveEntry
    where TVolume : IVolume
    where TOptions : IWriterOptions
{
    private class RebuildPauseDisposable : IDisposable
    {
        private readonly AbstractWritableArchive<TEntry, TVolume, TOptions> archive;

        public RebuildPauseDisposable(AbstractWritableArchive<TEntry, TVolume, TOptions> archive)
        {
            this.archive = archive;
            archive.pauseRebuilding = true;
        }

        public void Dispose()
        {
            archive.pauseRebuilding = false;
            if (!archive.asyncRebuildPending)
            {
                archive.RebuildModifiedCollection();
            }
        }
    }

    private readonly List<TEntry> newEntries = new();
    private readonly HashSet<TEntry> removedEntries = new();
    private readonly List<TEntry> originalEntries = new();
    private readonly LazyReadOnlyCollection<TEntry> originalEntriesView;
    private bool originalEntriesLoaded;
    private IEnumerator<TEntry>? originalEntriesSource;
    private IAsyncEnumerator<TEntry>? originalEntriesAsyncSource;
    private int originalEntriesRead;
    private int originalEntriesAsyncRead;
    private Dictionary<string, int>? keyCounts;
    private int indexedOriginalCount;

    private readonly List<TEntry> modifiedEntries = new();
    private bool hasModifications;
    private bool modifiedEntriesCurrent;
    private bool pauseRebuilding;
    private bool asyncRebuildPending;

    internal AbstractWritableArchive(ArchiveType type)
        : base(type)
    {
        originalEntriesLoaded = true;
        originalEntriesView = new LazyReadOnlyCollection<TEntry>(LoadOriginalEntries());
    }

    internal AbstractWritableArchive(ArchiveType type, SourceStream sourceStream)
        : base(type, sourceStream)
    {
        originalEntriesView = new LazyReadOnlyCollection<TEntry>(LoadOriginalEntries());
    }

    public override ICollection<TEntry> Entries
    {
        get
        {
            if (asyncRebuildPending && !pauseRebuilding)
            {
                RebuildModifiedCollection();
            }
            if (hasModifications)
            {
                return modifiedEntries;
            }
            return originalEntriesView;
        }
    }

    public IDisposable PauseEntryRebuilding() => new RebuildPauseDisposable(this);

    private void RebuildModifiedCollection()
    {
        modifiedEntriesCurrent = false;
        if (pauseRebuilding)
        {
            return;
        }
        hasModifications = true;
        asyncRebuildPending = false;
        newEntries.RemoveAll(v => removedEntries.Contains(v));
        modifiedEntries.Clear();
        modifiedEntries.AddRange(OldEntries.Concat(newEntries));
        modifiedEntriesCurrent = true;
    }

    private bool TryAppendEntry(TEntry entry, string normalized)
    {
        IndexKey(normalized);
        newEntries.Add(entry);
        if (!modifiedEntriesCurrent || pauseRebuilding)
        {
            return false;
        }
        modifiedEntries.Add(entry);
        return true;
    }

    private bool TryRemoveModifiedEntry(TEntry entry)
    {
        if (!modifiedEntriesCurrent || pauseRebuilding)
        {
            return false;
        }
        newEntries.Remove(entry);
        modifiedEntries.Remove(entry);
        return true;
    }

    private IEnumerable<TEntry> LoadOriginalEntries(int index = 0)
    {
        while (true)
        {
            while (index < originalEntries.Count)
            {
                yield return originalEntries[index++];
            }
            if (originalEntriesLoaded)
            {
                yield break;
            }

            // Resume the base cache instead of reparsing its prefix on every API
            // switch. Each loader scans at most once; only the first entry object
            // seen at each index is exposed to callers and removal checks.
            originalEntriesSource ??= base.Entries.GetEnumerator();
            try
            {
                while (originalEntriesSource.MoveNext())
                {
                    if (originalEntriesRead++ < originalEntries.Count)
                    {
                        continue;
                    }
                    originalEntries.Add(originalEntriesSource.Current);
                    break;
                }
            }
            catch
            {
                // A faulted iterator can report EOF on its next MoveNext. Restart
                // the parser on retry, skipping the already cached identities.
                originalEntriesSource.Dispose();
                originalEntriesSource = LoadEntries(Volumes).GetEnumerator();
                originalEntriesRead = 0;
                throw;
            }
            if (index == originalEntries.Count)
            {
                originalEntriesSource.Dispose();
                originalEntriesSource = null;
                originalEntriesLoaded = true;
            }
        }
    }

    private IEnumerable<TEntry> OldEntries =>
        originalEntriesView.Where(x => !removedEntries.Contains(x));

    public void RemoveEntry(TEntry entry)
    {
        if (MarkRemoved(entry) && !TryRemoveModifiedEntry(entry))
        {
            RebuildModifiedCollection();
        }
    }

    private bool MarkRemoved(TEntry entry)
    {
        if (removedEntries.Contains(entry))
        {
            return false;
        }
        var pending = newEntries.Contains(entry);
        var original = pending ? -1 : originalEntries.IndexOf(entry);
        if (!pending && original < 0)
        {
            return false;
        }
        // Unindexed originals will be skipped when the scan reaches them.
        if (
            keyCounts is not null
            && (pending || original < indexedOriginalCount)
            && entry.Key is { } path
        )
        {
            var key = NormalizeKey(path);
            if (--keyCounts[key] == 0)
            {
                keyCounts.Remove(key);
            }
        }
        removedEntries.Add(entry);
        return true;
    }

    private protected HashSet<TEntry> RemovedEntries => removedEntries;

    // The original entries read so far, including removed ones.
    private protected IReadOnlyList<TEntry> LoadedOriginalEntries => originalEntries;

    void IWritableArchive.RemoveEntry(IArchiveEntry entry) => RemoveEntry((TEntry)entry);

    public TEntry AddEntry(string key, Stream source, long size = 0, DateTime? modified = null) =>
        AddEntry(key, source, false, size, modified);

    IArchiveEntry IWritableArchive.AddEntry(
        string key,
        Stream source,
        bool closeStream,
        long size,
        DateTime? modified
    ) => AddEntry(key, source, closeStream, size, modified);

    IArchiveEntry IWritableArchive.AddDirectoryEntry(string key, DateTime? modified) =>
        AddDirectoryEntry(key, modified);

    public TEntry AddEntry(
        string key,
        Stream source,
        bool closeStream,
        long size = 0,
        DateTime? modified = null
    )
    {
        if (key.Length > 0 && key[0] is '/' or '\\')
        {
            key = key.Substring(1);
        }
        var normalized = NormalizeKey(key);
        if (DoesKeyMatchExisting(normalized))
        {
            throw new ArchiveException("Cannot add entry with duplicate key: " + key);
        }
        var entry = CreateEntry(key, source, size, modified, closeStream);
        if (!TryAppendEntry(entry, normalized))
        {
            RebuildModifiedCollection();
        }
        return entry;
    }

    bool IArchiveKeyLookup.ContainsKey(string key) => DoesKeyMatchExisting(NormalizeKey(key));

    private bool DoesKeyMatchExisting(string key)
    {
        if (keyCounts?.ContainsKey(key) == true)
        {
            return true;
        }
        if (!originalEntriesLoaded || indexedOriginalCount < originalEntries.Count)
        {
            foreach (var entry in LoadOriginalEntries(indexedOriginalCount))
            {
                if (IndexOriginal(entry, key))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private void IndexKey(string key)
    {
        keyCounts ??= new(StringComparer.OrdinalIgnoreCase);
        keyCounts.TryGetValue(key, out var count);
        keyCounts[key] = count + 1;
    }

    // Both loaders expose the same cached objects. Commit the prefix one entry at
    // a time so an early match or cancellation can resume through either API.
    private bool IndexOriginal(TEntry entry, string candidate)
    {
        string? normalized = null;
        if (!removedEntries.Contains(entry) && entry.Key is { } path)
        {
            normalized = NormalizeKey(path);
            IndexKey(normalized);
        }
        indexedOriginalCount++;
        return string.Equals(normalized, candidate, StringComparison.OrdinalIgnoreCase);
    }

    private string NormalizeKey(string key)
    {
        if (Type is ArchiveType.Zip or ArchiveType.Tar)
        {
            return Utility.NormalizeTarOrZipEntryName(key);
        }
        key = key.Replace('\\', '/');
        return key.Length > 0 && key[0] == '/' ? key.Substring(1) : key;
    }

    ValueTask IWritableAsyncArchive.RemoveEntryAsync(IArchiveEntry entry) =>
        RemoveEntryAsync((TEntry)entry);

    async ValueTask<IArchiveEntry> IWritableAsyncArchive.AddEntryAsync(
        string key,
        Stream source,
        bool closeStream,
        long size,
        DateTime? modified,
        CancellationToken cancellationToken
    ) =>
        await AddEntryAsync(key, source, closeStream, size, modified, cancellationToken)
            .ConfigureAwait(false);

    async ValueTask<IArchiveEntry> IWritableAsyncArchive.AddDirectoryEntryAsync(
        string key,
        DateTime? modified,
        CancellationToken cancellationToken
    ) => await AddDirectoryEntryAsync(key, modified, cancellationToken).ConfigureAwait(false);

    public TEntry AddDirectoryEntry(string key, DateTime? modified = null)
    {
        if (key.Length > 0 && key[0] is '/' or '\\')
        {
            key = key.Substring(1);
        }
        var normalized = NormalizeKey(key);
        if (DoesKeyMatchExisting(normalized))
        {
            throw new ArchiveException("Cannot add entry with duplicate key: " + key);
        }
        var entry = CreateDirectoryEntry(key, modified);
        if (!TryAppendEntry(entry, normalized))
        {
            RebuildModifiedCollection();
        }
        return entry;
    }

    public void SaveTo(Stream stream, TOptions options)
    {
        var activeNewEntries = newEntries.Where(x => !removedEntries.Contains(x)).ToList();
        //reset streams of new entries
        activeNewEntries
            .Cast<IWritableArchiveEntry>()
            .ForEach(x => x.Stream.Seek(0, SeekOrigin.Begin));
        SaveTo(stream, options, OldEntries, activeNewEntries);
    }

    protected TEntry CreateEntry(
        string key,
        Stream source,
        long size,
        DateTime? modified,
        bool closeStream
    )
    {
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArchiveException(
                "Streams must be readable and seekable to use the Writing Archive API"
            );
        }
        // The size is optional, and tar stores exactly that many bytes.
        size = size == 0 ? source.Length : size;
        return CreateEntryInternal(key, source, size, modified, closeStream);
    }

    protected abstract TEntry CreateEntryInternal(
        string key,
        Stream source,
        long size,
        DateTime? modified,
        bool closeStream
    );

    protected abstract TEntry CreateDirectoryEntry(string key, DateTime? modified);

    protected abstract void SaveTo(
        Stream stream,
        TOptions options,
        IEnumerable<TEntry> oldEntries,
        IEnumerable<TEntry> newEntries
    );

    public override void Dispose()
    {
        base.Dispose();
        originalEntriesSource?.Dispose();
        originalEntries.Cast<Entry>().ForEach(x => x.Close());
        newEntries.Cast<Entry>().ForEach(x => x.Close());
        removedEntries.Cast<Entry>().ForEach(x => x.Close());
        modifiedEntries.Cast<Entry>().ForEach(x => x.Close());
    }
}
