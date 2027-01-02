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
    private readonly RarArchiveEntry? previousEntry;

    // Position in the archive, the same for the entries of Entries and EntriesAsync
    private readonly int index;

    internal RarArchiveEntry(
        RarArchive archive,
        IEnumerable<RarFilePart> parts,
        ReaderOptions readerOptions,
        RarArchiveEntry? previousEntry = null
    )
        : base(readerOptions)
    {
        this.parts = parts.ToList();
        this.archive = archive;
        this.readerOptions = readerOptions;
        this.previousEntry = previousEntry;
        index = previousEntry is null ? 0 : previousEntry.index + 1;
        IsSolid = FileHeader.IsSolid;
    }

    public override CompressionType CompressionType => CompressionType.Rar;

    public IArchive Archive => archive;

    internal override IEnumerable<FilePart> Parts => parts.Cast<FilePart>();

    internal override FileHeader FileHeader => parts.First().FileHeader;

    internal uint? WholeFileCrc => IsComplete ? parts.Last().FileHeader.StoredCrc : null;

    public override uint? Crc
    {
        get
        {
            CheckIncomplete();
            return parts.Select(fp => fp.FileHeader).Single(fh => !fh.IsSplitAfter).StoredCrc;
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
            var candidate = content.previousEntry;
            while (candidate is not null && (candidate.IsDirectory || candidate.Key != target))
            {
                candidate = candidate.previousEntry;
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
        TrackSolidOrder();
        var readStream = new MultiVolumeReadOnlyStream(Parts.Cast<RarFilePart>());
        var stream = CreateDecoder(
            IsRarV3 ? archive.UnpackV1.Value : archive.UnpackV2017.Value,
            readStream
        );
        try
        {
            stream.Initialize();
            return stream;
        }
        catch
        {
            try
            {
                stream.Dispose();
            }
            catch
            {
                // Preserve the initialization failure.
            }
            throw;
        }
    }

    // Directories, stored files and most empty files are not decoded: they neither need nor change
    // the decoder state.
    private bool UsesDecoderState =>
        !IsDirectory
        && !FileHeader.IsStored
        && parts.Any(part => part.FileHeader.CompressedSize > 0);

    // A solid entry continues the decoder state left by the entry before it, which the archive's
    // shared unpacker holds only right after decoding that entry. Opened in any other order, the
    // decoder would work on the wrong history.
    private void TrackSolidOrder()
    {
        if (!UsesDecoderState)
        {
            return;
        }

        if (FileHeader.IsSolid)
        {
            var previous = previousEntry;
            while (previous is not null && previous.index != archive.LastUnpackedEntryIndex)
            {
                if (previous.UsesDecoderState)
                {
                    throw new ExtractionException(
                        $"Entry '{Key}' of a solid RAR archive can only be opened right after '{previous.Key}', because it continues the data of the entries before it. Open the entries in archive order, or use ExtractAllEntries to read the archive sequentially."
                    );
                }
                previous = previous.previousEntry;
            }
        }

        archive.LastUnpackedEntryIndex = index;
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
