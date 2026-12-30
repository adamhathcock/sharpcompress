using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Cab;

public sealed partial class CabFilePart : FilePart
{
    private readonly CabFolderDecoder _decoder;
    private readonly CabSharedData? _sharedData;

    internal CabFilePart(
        CabFileHeader header,
        CabFolderDecoder decoder,
        CabSharedData? sharedData,
        IArchiveEncoding archiveEncoding
    )
        : base(archiveEncoding)
    {
        Header = header;
        _decoder = decoder;
        _sharedData = sharedData;
    }

    internal CabFileHeader Header { get; }

    internal override string FilePartName => Header.Name;

    // The decoder finds the data of the next entry itself, so an unused entry is not decompressed.
    internal override bool NeedsSkip => false;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        // Empty files have no data, so their offset and folder don't matter.
        if (Header.Size != 0)
        {
            if (Header.ContinuedFromPrevious || Header.ContinuedToNext)
            {
                throw new MultiVolumeExtractionException(
                    "Files that are split over several cabinets are not supported."
                );
            }
            if (
                Header.Folder.Method
                is not (
                    CabCompressionMethod.None
                    or CabCompressionMethod.MsZip
                    or CabCompressionMethod.Lzx
                )
            )
            {
                throw new NotSupportedException(
                    $"{Header.Folder.Method} compression in cabinets is not supported."
                );
            }
            if (_sharedData is not null)
            {
                return await _sharedData
                    .OpenAsync(_decoder, Header, cancellationToken)
                    .ConfigureAwait(false);
            }
            await _decoder.SkipToAsync(Header.Offset, cancellationToken).ConfigureAwait(false);
        }
        return new CabEntryStream(_decoder, Header.Size);
    }

    internal override Stream? GetRawStream() => null;
}
