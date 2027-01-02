using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;

namespace SharpCompress.Archives.Rar;

public partial class RarArchiveEntry
{
    public async ValueTask<Stream> OpenEntryStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (FileHeader.IsFileReference)
        {
            var isSolid = await archive.IsSolidAsync().ConfigureAwait(false);
            return await GetContentEntry(isSolid)
                .OpenEntryStreamAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        ThrowIfCannotDecrypt();
        TrackSolidOrder();
        var readStream = await MultiVolumeReadOnlyAsyncStream
            .Create(Parts.ToAsyncEnumerable().CastAsync<RarFilePart>())
            .ConfigureAwait(false);
        var stream = CreateDecoder(
            IsRarV3 ? archive.UnpackV1.Value : archive.UnpackV2017.Value,
            readStream
        );

        try
        {
            await stream.InitializeAsync(cancellationToken).ConfigureAwait(false);
            return stream;
        }
        catch
        {
            // Initialization can fail before the caller can dispose the pooled stream buffers.
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Preserve the initialization failure.
            }
            throw;
        }
    }
}
