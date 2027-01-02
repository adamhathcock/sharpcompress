using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal partial class SeekableZipFilePart
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (_openIndependentInput is null)
        {
            await LoadLocalHeaderAsync(BaseStream).ConfigureAwait(false);
            return await base.GetCompressedStreamAsync(cancellationToken).ConfigureAwait(false);
        }

        var input = _openIndependentInput(GetInputBufferSize());
        try
        {
            await LoadLocalHeaderAsync(input).ConfigureAwait(false);
            input.Position = Header.DataStartPosition.NotNull();
            var stream = Header.HasData
                ? await OpenDataAsync(input, cancellationToken).ConfigureAwait(false)
                : Stream.Null;
            // The decoders do not all dispose their input.
            return SharpCompressStream.CreateOwning(stream, input);
        }
        catch
        {
            await input.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask LoadLocalHeaderAsync(Stream input)
    {
        if (!_isLocalHeaderLoaded)
        {
            Header = await _headerFactory
                .GetLocalHeaderAsync(input, _directoryEntryHeader)
                .ConfigureAwait(false);
            _isLocalHeaderLoaded = true;
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask<LocalEntryHeader> GetRawLocalHeaderAsync() =>
        await _headerFactory
            .GetRawLocalHeaderAsync(BaseStream, _directoryEntryHeader)
            .ConfigureAwait(false);
}
