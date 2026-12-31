using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Compressors.Rar;

namespace SharpCompress.Readers.Rar;

/// <summary>
/// This class faciliates Reading a Rar Archive in a non-seekable forward-only manner
/// </summary>
public abstract partial class RarReader : AbstractReader<RarReaderEntry, RarVolume>
{
    private bool _disposed;
    private RarVolume? volume;
    private Lazy<IRarUnpack> UnpackV2017 { get; } =
        new(() => new Compressors.Rar.UnpackV2017.Unpack());
    private Lazy<IRarUnpack> UnpackV1 { get; } = new(() => new Compressors.Rar.UnpackV1.Unpack());

    internal RarReader(ReaderOptions options)
        : base(options, ArchiveType.Rar) { }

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

    protected abstract void ValidateArchive(RarVolume archive);

    public override RarVolume? Volume => volume;

    public static IReader OpenReader(string filePath, ReaderOptions? readerOptions = null)
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return ArchiveFile.OpenReader(filePath, readerOptions, OpenReader);
    }

    public static IReader OpenReader(FileInfo fileInfo, ReaderOptions? readerOptions = null)
    {
        return ArchiveFile.OpenReader(fileInfo, readerOptions, OpenReader);
    }

    public static IReader OpenReader(IEnumerable<string> filePaths, ReaderOptions? options = null)
    {
        return OpenReader(filePaths.Select(x => new FileInfo(x)), options);
    }

    public static IReader OpenReader(IEnumerable<FileInfo> fileInfos, ReaderOptions? options = null)
    {
        options = (options ?? ReaderOptions.ForFilePath) with { LeaveStreamOpen = false };
        var streams = new List<Stream>();
        try
        {
            foreach (var file in fileInfos)
            {
                streams.Add(ArchiveFile.OpenRead(file, options));
            }
            return OpenReader(streams, options);
        }
        catch
        {
            foreach (var stream in streams)
            {
                stream.Dispose();
            }
            throw;
        }
    }

    /// <summary>
    /// Opens a RarReader for Non-seeking usage with a single volume
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="readerOptions"></param>
    /// <returns></returns>
    public static IReader OpenReader(Stream stream, ReaderOptions? readerOptions = null)
    {
        stream.RequireReadable();
        return new SingleVolumeRarReader(stream, readerOptions ?? ReaderOptions.ForExternalStream);
    }

    /// <summary>
    /// Opens a RarReader for Non-seeking usage with multiple volumes
    /// </summary>
    /// <param name="streams"></param>
    /// <param name="options"></param>
    /// <returns></returns>
    public static IReader OpenReader(IEnumerable<Stream> streams, ReaderOptions? options = null)
    {
        var streamArray = streams.RequireReadable();
        return new MultiVolumeRarReader(streamArray, options ?? ReaderOptions.ForExternalStream);
    }

    /// <summary>
    /// Names and whole-file CRCs of the files split across volumes, in archive order. Set by
    /// <c>RarArchive.ExtractAllEntries()</c>: the archive has already read the last part of each
    /// split file, which a forward-only reader only reaches while it reads the data.
    /// </summary>
    internal Queue<(string? Key, uint? Crc)>? SplitFileCrcs { get; set; }

    protected override IEnumerable<RarReaderEntry> GetEntries(Stream stream)
    {
        volume = new RarReaderVolume(stream, Options, 0);
        foreach (var fp in volume.ReadFileParts())
        {
            ValidateArchive(volume);
            yield return CreateEntry(volume, fp);
        }
    }

    protected override async IAsyncEnumerable<RarReaderEntry> GetEntriesAsync(Stream stream)
    {
        volume = new RarReaderVolume(stream, Options, 0);
        await foreach (var fp in volume.ReadFilePartsAsync().ConfigureAwait(false))
        {
            ValidateArchive(volume);
            yield return CreateEntry(volume, fp);
        }
    }

    private RarReaderEntry CreateEntry(RarVolume rarVolume, RarFilePart filePart)
    {
        var entry = new RarReaderEntry(rarVolume.IsSolidArchive, filePart, Options);
        if (
            SplitFileCrcs is { Count: > 0 }
            && filePart.FileHeader.IsSplitAfter
            && !filePart.FileHeader.IsSplitBefore
        )
        {
            // The archive read the same headers in the same order; the name check guards that.
            var (key, crc) = SplitFileCrcs.Dequeue();
            if (key == entry.Key)
            {
                entry.SplitFileCrc = crc;
            }
        }
        return entry;
    }

    protected virtual IEnumerable<FilePart> CreateFilePartEnumerableForCurrentEntry() =>
        Entry.Parts;

    protected override EntryStream GetEntryStream()
    {
        if (Entry.IsRedir)
        {
            throw new ArchiveOperationException("no stream for redirect entry");
        }

        Entry.ThrowIfCannotDecrypt();
        var stream = new MultiVolumeReadOnlyStream(
            CreateFilePartEnumerableForCurrentEntry().Cast<RarFilePart>()
        );
        return CreateEntryStream(
            Entry.CreateDecoder(Entry.IsRarV3 ? UnpackV1.Value : UnpackV2017.Value, stream)
        );
    }

    // GetEntryStreamAsync moved to RarReader.Async.cs
}
