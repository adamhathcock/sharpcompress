using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Data that several files refer to. Installers store identical files only once.
/// </summary>
/// <remarks>
/// The reader owns one replay stream for the current group of identical files.
/// </remarks>
internal sealed partial class CabSharedData : IDisposable
{
    internal const int MemoryLimit = 1024 * 1024;
    private Stream? _data;

    private static Stream CreateStorage(uint size) =>
        size <= MemoryLimit
            ? new MemoryStream((int)size)
            : new FileStream(
                Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                Constants.BufferSize,
                FileOptions.DeleteOnClose | FileOptions.Asynchronous
            );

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
            var data = CreateStorage(header.Size);
            try
            {
                using var source = new CabEntryStream(decoder, header.Size);
                await source
                    .CopyToAsync(data, Constants.BufferSize, cancellationToken)
                    .ConfigureAwait(false);
                _data = data;
            }
            catch
            {
                await data.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        _data.Position = 0;
        return SharpCompressStream.CreateNonDisposing(_data);
    }

    public void Dispose() => _data?.Dispose();
}
