using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using SharpCompress.Writers.Tar;

namespace SharpCompress.Archives.Tar;

public partial class TarArchive
    : AbstractWritableArchive<TarArchiveEntry, TarVolume, TarWriterOptions>
{
    protected override IEnumerable<TarVolume> LoadVolumes(SourceStream sourceStream)
    {
        sourceStream.NotNull("SourceStream is null").LoadAllParts();
        return new TarVolume(sourceStream, ReaderOptions, 1).AsEnumerable();
    }

    internal TarArchive(SourceStream sourceStream)
        : base(ArchiveType.Tar, sourceStream) { }

    private TarArchive()
        : base(ArchiveType.Tar) { }

    protected override IEnumerable<TarArchiveEntry> LoadEntries(IEnumerable<TarVolume> volumes)
    {
        var stream = volumes.Single().Stream;
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }
        foreach (
            var header in TarHeaderFactory.ReadHeader(
                StreamingMode.Seekable,
                stream,
                ReaderOptions.ArchiveEncoding
            )
        )
        {
            if (header != null)
            {
                yield return new TarArchiveEntry(
                    this,
                    new TarFilePart(header, stream),
                    CompressionType.None,
                    ReaderOptions
                );
            }
            else
            {
                throw new IncompleteArchiveException("Failed to read TAR header");
            }
        }
    }

    protected override TarArchiveEntry CreateEntryInternal(
        string key,
        Stream source,
        long size,
        DateTime? modified,
        bool closeStream
    ) =>
        new TarWritableArchiveEntry(
            this,
            source,
            CompressionType.Unknown,
            key,
            size,
            modified,
            closeStream
        );

    protected override TarArchiveEntry CreateDirectoryEntry(string key, DateTime? modified) =>
        new TarWritableArchiveEntry(this, key, modified);

    protected override void SaveTo(
        Stream stream,
        TarWriterOptions options,
        IEnumerable<TarArchiveEntry> oldEntries,
        IEnumerable<TarArchiveEntry> newEntries
    )
    {
        using var writer = new TarWriter(stream, options);
        foreach (var entry in oldEntries.Concat(newEntries))
        {
            if (entry.IsDirectory)
            {
                writer.WriteDirectory(
                    entry.Key.NotNull("Entry Key is null"),
                    entry.LastModifiedTime,
                    entry.Metadata
                );
            }
            else
            {
                var content = GetContentEntry(entry);
                using var entryStream = content.OpenEntryStream();
                writer.Write(
                    entry.Key.NotNull("Entry Key is null"),
                    entryStream,
                    entry.LastModifiedTime,
                    content.Size,
                    entry.Metadata,
                    content.LinkHeader
                );
            }
        }
    }

    // A hard link has no content of its own. If its target was removed, the link would point to
    // nothing or to a new entry with that name, so it is saved with the content of the target.
    private TarArchiveEntry GetContentEntry(TarArchiveEntry entry)
    {
        // Look at the few removed entries first: finding the target scans the whole archive.
        if (!entry.IsHardLink || !RemovedEntries.Any(e => IsTargetOf(e, entry)))
        {
            return entry;
        }

        var target = FindHardLinkTarget(entry);
        if (target is null || !RemovedEntries.Contains(target))
        {
            return entry;
        }

        while (FindHardLinkTarget(target) is { } next)
        {
            target = next;
        }
        return target.IsHardLink ? entry : target;
    }

    // A hard link refers to the last entry with that name before it.
    private TarArchiveEntry? FindHardLinkTarget(TarArchiveEntry entry) =>
        entry.IsHardLink
            ? LoadedOriginalEntries
                .TakeWhile(e => e != entry)
                .LastOrDefault(e => IsTargetOf(e, entry))
            : null;

    private static bool IsTargetOf(TarArchiveEntry entry, TarArchiveEntry link)
    {
        var name = Utility.NormalizeTarOrZipEntryName(entry.Key.NotNull()).AsSpan();
        var target = Utility.NormalizeTarOrZipEntryName(link.LinkTarget.NotNull()).AsSpan();
        while (!name.IsEmpty || !target.IsEmpty)
        {
            if (!NextComponent(ref name).SequenceEqual(NextComponent(ref target)))
            {
                return false;
            }
        }
        return true;
    }

    // Ignore "." and redundant separators only for lookup. Keep ".." and link text intact.
    private static ReadOnlySpan<char> NextComponent(ref ReadOnlySpan<char> path)
    {
        while (!path.IsEmpty)
        {
            var slash = path.IndexOf('/');
            var component = slash < 0 ? path : path.Slice(0, slash);
            path = slash < 0 ? default : path.Slice(slash + 1);
            if (!component.IsEmpty && !component.SequenceEqual(".".AsSpan()))
            {
                return component;
            }
        }
        return default;
    }

    protected override IReader CreateReaderForSolidExtraction()
    {
        var stream = Volumes.Single().Stream;
        stream.Position = 0;
        return new TarReader(stream, ReaderOptions, CompressionType.None);
    }
}
