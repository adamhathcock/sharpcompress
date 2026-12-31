using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Compressors.Deflate;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.Zip;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Archives.Zip;

public partial class ZipArchive
    : AbstractWritableArchive<ZipArchiveEntry, ZipVolume, ZipWriterOptions>
{
    private readonly SeekableZipHeaderFactory? headerFactory;
    private string? archiveComment;

    public CompressionLevel DeflateCompressionLevel { get; set; }

    internal ZipArchive(SourceStream sourceStream)
        : base(ArchiveType.Zip, sourceStream) =>
        headerFactory = new SeekableZipHeaderFactory(
            sourceStream.ReaderOptions.Password,
            sourceStream.ReaderOptions.ArchiveEncoding
        );

    internal ZipArchive()
        : base(ArchiveType.Zip) { }

    protected override IEnumerable<ZipVolume> LoadVolumes(SourceStream sourceStream)
    {
        sourceStream.LoadAllParts();
        //stream.Position = 0;

        var streams = sourceStream.Streams.ToList();
        var idx = 0;
        if (streams.Count > 1)
        {
            //check if second stream is zip header without changing position
            var headerProbeStream = streams[1];
            var startPosition = headerProbeStream.Position;
            headerProbeStream.Position = startPosition + 4;
            var isZip = IsZipFile(headerProbeStream, ReaderOptions.Password);
            headerProbeStream.Position = startPosition;
            if (isZip)
            {
                sourceStream.IsVolumes = true;

                var tmp = streams[0];
                streams.RemoveAt(0);
                streams.Add(tmp);

                return streams.Select(a => new ZipVolume(a, ReaderOptions, idx++));
            }
        }

        return new ZipVolume(sourceStream, ReaderOptions, idx++).AsEnumerable();
    }

    protected override IEnumerable<ZipArchiveEntry> LoadEntries(IEnumerable<ZipVolume> volumes)
    {
        var vols = volumes.ToArray();
        var openIndependentInput = GetIndependentInput(vols);
        foreach (var h in headerFactory.NotNull().ReadSeekableHeader(vols.Last().Stream))
        {
            if (h != null)
            {
                switch (h.ZipHeaderType)
                {
                    case ZipHeaderType.DirectoryEntry:
                        {
                            var deh = (DirectoryEntryHeader)h;
                            var disk = GetVolumeIndex(deh, vols.Length);
                            Stream s;
                            if (
                                deh.RelativeOffsetOfEntryHeader + deh.CompressedSize
                                > vols[disk].Stream.Length
                            )
                            {
                                var v = vols.Skip(disk).ToArray();
                                s = new SourceStream(
                                    v[0].Stream,
                                    i => i < v.Length ? v[i].Stream : null,
                                    ReaderOptions.ForExternalStream
                                );
                            }
                            else
                            {
                                s = vols[disk].Stream;
                            }

                            yield return new ZipArchiveEntry(
                                this,
                                new SeekableZipFilePart(
                                    headerFactory.NotNull(),
                                    deh,
                                    s,
                                    // Share one cache even when entries span multiple volumes.
                                    vols[0].GetProviders(deh),
                                    openIndependentInput
                                ),
                                ReaderOptions
                            );
                        }
                        break;
                    case ZipHeaderType.DirectoryEnd:
                    {
                        var bytes = ((DirectoryEndHeader)h).Comment ?? Array.Empty<byte>();
                        archiveComment = ReaderOptions.ArchiveEncoding.Decode(bytes);
                        vols.Last().Comment = archiveComment;
                        yield break;
                    }
                }
            }
        }
    }

    // Entries can only be read at the same time if the archive is one file.
    private Func<int, Stream>? GetIndependentInput(ZipVolume[] volumes)
    {
#if !LEGACY_DOTNET
        if (
            ReaderOptions.EnableParallelism
            && volumes.Length == 1
            && RandomAccessStream.TryGetFile(volumes[0].Stream, out var file)
        )
        {
            // FileStream flushes its buffer to expose the handle, so workers must not do this.
            var handle = file.SafeFileHandle;
            var length = file.Length;
            // The decoders do not all dispose their input, so the buffer is not pooled.
            return bufferSize => new RandomAccessStream(handle, 0, length, new byte[bufferSize]);
        }
#endif
        return null;
    }

    // A single-volume archive cannot refer to another disk, and a split archive cannot refer to a
    // volume that was not supplied. 7-Zip and libzip reject such entries as well.
    private static int GetVolumeIndex(DirectoryEntryHeader header, int volumeCount)
    {
        if (header.DiskNumberStart >= volumeCount)
        {
            throw new IncompleteArchiveException(
                $"Zip entry '{header.Name}' starts on disk {header.DiskNumberStart}, but only {volumeCount} volume(s) are available."
            );
        }

        return (int)header.DiskNumberStart;
    }

    public void SaveTo(Stream stream) =>
        SaveTo(stream, new ZipWriterOptions(CompressionType.Deflate));

    protected override void SaveTo(
        Stream stream,
        ZipWriterOptions options,
        IEnumerable<ZipArchiveEntry> oldEntries,
        IEnumerable<ZipArchiveEntry> newEntries
    )
    {
        using var writer = new ZipWriter(stream, options);
        foreach (var entry in oldEntries.Concat(newEntries))
        {
            if (entry.IsDirectory)
            {
                writer.WriteDirectoryEntry(
                    entry.Key.NotNull("Entry Key is null"),
                    CreateEntryOptions(entry)
                );
            }
            else
            {
                using var entryStream = entry.OpenEntryStream();
                writer.Write(
                    entry.Key.NotNull("Entry Key is null"),
                    entryStream,
                    CreateEntryOptions(entry)
                );
            }
        }
        if (options.ArchiveComment is null)
        {
            writer.SetArchiveComment(archiveComment);
        }
    }

    // Keep what the central directory says about an existing entry. New entries have no header.
    private static ZipWriterEntryOptions CreateEntryOptions(ZipArchiveEntry entry)
    {
        var header = entry.DirectoryEntryHeader;
        return new ZipWriterEntryOptions
        {
            ModificationDateTime = entry.LastModifiedTime,
            EntryComment = header?.Comment,
            HostSystem = (byte)((header?.Version ?? 0) >> 8),
            ExternalAttributes = header?.ExternalFileAttributes,
        };
    }

    protected override ZipArchiveEntry CreateEntryInternal(
        string key,
        Stream source,
        long size,
        DateTime? modified,
        bool closeStream
    ) => new ZipWritableArchiveEntry(this, source, key, size, modified, closeStream);

    protected override ZipArchiveEntry CreateDirectoryEntry(string key, DateTime? modified) =>
        new ZipWritableArchiveEntry(this, key, modified);

    protected override IReader CreateReaderForSolidExtraction()
    {
        var stream = Volumes.Single().Stream;
        //stream.Position = 0;
        return ZipReader.OpenReader(stream, ReaderOptions, Entries);
    }

    protected override ValueTask<IAsyncReader> CreateReaderForSolidExtractionAsync()
    {
        var stream = Volumes.Single().Stream;
        stream.Position = 0;
        return new((IAsyncReader)ZipReader.OpenReader(stream, ReaderOptions, Entries));
    }
}
