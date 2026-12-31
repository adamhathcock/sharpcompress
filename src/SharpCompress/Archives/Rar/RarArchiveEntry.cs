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
using SharpCompress.Readers;

namespace SharpCompress.Archives.Rar;

public partial class RarArchiveEntry : RarEntry, IArchiveEntry
{
    private readonly ICollection<RarFilePart> parts;
    private readonly RarArchive archive;
    private readonly ReaderOptions readerOptions;
    private readonly RarArchiveEntry? previous;

    internal RarArchiveEntry(
        RarArchive archive,
        IEnumerable<RarFilePart> parts,
        ReaderOptions readerOptions,
        RarArchiveEntry? previous = null
    )
        : base(readerOptions)
    {
        this.parts = parts.ToList();
        this.archive = archive;
        this.readerOptions = readerOptions;
        this.previous = previous;
        IsSolid = FileHeader.IsSolid;
    }

    public override CompressionType CompressionType => CompressionType.Rar;

    public IArchive Archive => archive;

    internal override IEnumerable<FilePart> Parts => parts.Cast<FilePart>();

    internal override FileHeader FileHeader => parts.First().FileHeader;

    internal long? WholeFileCrc =>
        IsComplete && parts.Last().FileHeader.FileCrc is { } crc
            ? BitConverter.ToUInt32(crc, 0)
            : null;

    public override long Crc
    {
        get
        {
            CheckIncomplete();
            return BitConverter.ToUInt32(
                parts.Select(fp => fp.FileHeader).Single(fh => !fh.IsSplitAfter).FileCrc.NotNull(),
                0
            );
        }
    }

    public override long Size
    {
        get
        {
            CheckIncomplete();
            return parts.First().FileHeader.UncompressedSize;
        }
    }

    public override long CompressedSize
    {
        get
        {
            CheckIncomplete();
            return parts.Aggregate(0L, (total, fp) => total + fp.FileHeader.CompressedSize);
        }
    }

    /// <summary>
    /// Finds the entry with the data of this one. A RAR5 hard link or reference to an identical
    /// file only names an earlier entry; every other entry has its own data.
    /// </summary>
    private RarArchiveEntry GetContentEntry(bool isSolid)
    {
        if (isSolid)
        {
            // Reading the target again would change the decoder state that later entries need.
            throw new ArchiveOperationException(
                $"The RAR entry '{Key}' has the content of '{RedirTargetName}', which can't be read again in a solid archive."
            );
        }

        var content = this;
        while (content.FileHeader.IsFileReference)
        {
            var target = content.RedirTargetName;
            var candidate = content.previous;
            while (candidate is not null && (candidate.IsDirectory || candidate.Key != target))
            {
                candidate = candidate.previous;
            }
            content = candidate
                ?? throw new InvalidFormatException(
                    $"The RAR entry '{Key}' refers to '{target}', which is not in the archive before it."
                );
        }
        return content;
    }

    public Stream OpenEntryStream()
    {
        if (FileHeader.IsFileReference)
        {
            return GetContentEntry(archive.IsSolid).OpenEntryStream();
        }

        ThrowIfCannotDecrypt();
        var readStream = new MultiVolumeReadOnlyStream(Parts.Cast<RarFilePart>());
        RarStream stream;
        if (IsRarV3)
        {
            stream = RarCrcStream.Create(archive.UnpackV1.Value, FileHeader, readStream);
        }
        else if (FileHeader.FileCrc?.Length > 5)
        {
            stream = RarBLAKE2spStream.Create(archive.UnpackV2017.Value, FileHeader, readStream);
        }
        else
        {
            stream = RarCrcStream.Create(archive.UnpackV2017.Value, FileHeader, readStream);
        }

        stream.Initialize();
        return stream;
    }

    public bool IsComplete
    {
        get
        {
            var headers = parts.Select(x => x.FileHeader);
            return !headers.First().IsSplitBefore && !headers.Last().IsSplitAfter;
        }
    }

    private void CheckIncomplete()
    {
        if (!readerOptions.DisableCheckIncomplete && !IsComplete)
        {
            throw new IncompleteArchiveException(
                "ArchiveEntry is incomplete and cannot perform this operation."
            );
        }
    }
}
