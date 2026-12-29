using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Data that several files refer to. Installers store identical files only once.
/// </summary>
/// <remarks>
/// The cabinet is read forward only, so the data has to stay in memory for the later files.
/// </remarks>
internal sealed partial class CabSharedData
{
    private MemoryStream? _data;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask<Stream> OpenAsync(
        CabFolderDecoder decoder,
        CabFileHeader header,
        CancellationToken cancellationToken
    )
    {
        if (_data is null)
        {
            await decoder.SkipToAsync(header.Offset, cancellationToken).ConfigureAwait(false);
            var data = new MemoryStream();
            var source = new CabEntryStream(decoder, header.Size);
            await source
                .CopyToAsync(data, Constants.BufferSize, cancellationToken)
                .ConfigureAwait(false);
            _data = data;
        }
        return new MemoryStream(_data.GetBuffer(), 0, (int)_data.Length, writable: false);
    }
}
