using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors.Rar;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;

namespace SharpCompress.Archives.Rar;

public interface IRarArchiveCommon
{
    int MinVersion { get; }
    int MaxVersion { get; }
}

public interface IRarArchive : IArchive, IRarArchiveCommon { }

public interface IRarAsyncArchive : IAsyncArchive, IRarArchiveCommon { }

public partial class RarArchive
    : AbstractArchive<RarArchiveEntry, RarVolume>,
        IRarArchive,
        IRarAsyncArchive
{
    private bool _disposed;
    internal Lazy<IRarUnpack> UnpackV2017 { get; } =
        new(() => new Compressors.Rar.UnpackV2017.Unpack());
    internal Lazy<IRarUnpack> UnpackV1 { get; } = new(() => new Compressors.Rar.UnpackV1.Unpack());

    // Position in the archive of the last entry that the shared unpackers decoded (-1 for none):
    // a solid entry can only continue from the entry before it.
    internal int LastUnpackedEntryIndex { get; set; } = -1;

    private RarArchive(SourceStream sourceStream)
        : base(ArchiveType.Rar, sourceStream) { }

    public override void Dispose()
    {
        if (!_disposed)
        {
            DisposeUnpackers();
            _disposed = true;
            base.Dispose();
        }
    }

    private void DisposeUnpackers()
    {
        if (UnpackV1.IsValueCreated && UnpackV1.Value is IDisposable unpackV1)
        {
            unpackV1.Dispose();
        }
        if (UnpackV2017.IsValueCreated && UnpackV2017.Value is IDisposable unpackV2017)
        {
            unpackV2017.Dispose();
        }
    }

    protected override IEnumerable<RarArchiveEntry> LoadEntries(IEnumerable<RarVolume> volumes) =>
        RarArchiveEntryFactory.GetEntries(this, volumes, ReaderOptions);

    // Simple async property - kept in original file
    protected override IAsyncEnumerable<RarArchiveEntry> LoadEntriesAsync(
        IAsyncEnumerable<RarVolume> volumes
    ) => RarArchiveEntryFactory.GetEntriesAsync(this, volumes, ReaderOptions);

    protected override IEnumerable<RarVolume> LoadVolumes(SourceStream sourceStream)
    {
        sourceStream.LoadAllParts();
        var streams = sourceStream.Streams.ToArray();
        var i = 0;
        if (streams.Length > 1 && IsRarFile(streams[1], ReaderOptions))
        {
            sourceStream.IsVolumes = true;
            streams[1].Position = 0;
            sourceStream.Position = 0;

            return sourceStream.Streams.Select(a => new StreamRarArchiveVolume(
                a,
                ReaderOptions,
                i++
            ));
        }

        return new StreamRarArchiveVolume(sourceStream, ReaderOptions, i++).AsEnumerable();
    }

    protected override IReader CreateReaderForSolidExtraction()
    {
        if (this.IsMultipartVolume())
        {
            var streams = Volumes.Select(volume =>
            {
                volume.Stream.Position = 0;
                return volume.Stream;
            });
            var reader = (RarReader)RarReader.OpenReader(streams, ReaderOptions);
            reader.SplitFileCrcs = GetSplitFileCrcs(Entries);
            return reader;
        }

        var stream = Volumes.First().Stream;
        stream.Position = 0;
        return (RarReader)RarReader.OpenReader(stream, ReaderOptions);
    }

    // Only the last part's header can hold the whole-file CRC. Keep an item in the queue even
    // when the checksum is absent so the following split files stay in archive order.
    private static Queue<(string? Key, uint? Crc)> GetSplitFileCrcs(
        IEnumerable<RarArchiveEntry> entries
    ) =>
        new(
            entries
                .Where(entry => entry.IsSplitAfter && !entry.FileHeader.IsSplitBefore)
                .Select(entry => (entry.Key, entry.WholeFileCrc))
        );

    public override bool IsSolid => Volumes.First().IsSolidArchive;

    public override bool IsEncrypted => Entries.First(x => !x.IsDirectory).IsEncrypted;

    public virtual int MinVersion => Volumes.First().MinVersion;

    public virtual int MaxVersion => Volumes.First().MaxVersion;
}
