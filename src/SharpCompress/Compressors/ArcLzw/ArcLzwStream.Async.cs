using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.ArcLzw;

public partial class ArcLzwStream
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count == 0 || _finished)
        {
            return 0;
        }
        if (_decoder is null)
        {
            await LoadInputAsync(cancellationToken).ConfigureAwait(false);
        }
        return ReadDecoded(buffer.AsSpan(offset, count));
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask LoadInputAsync(CancellationToken cancellationToken)
    {
        // Validate the full compressed extent before emitting even a single byte.
        // Allocate blocks only for bytes actually read, never for the claimed size.
        using var limited = new ReadOnlySubStream(_stream, _compressedSize);
        var data = new PooledMemoryStream();
        try
        {
            await limited.CopyToAsync(data, 81920, cancellationToken).ConfigureAwait(false);
            if (data.Length != _compressedSize)
            {
                throw new IncompleteArchiveException("Truncated ARC compressed data.");
            }
            data.Position = 0;
            if (_useCrunched)
            {
                ValidateHeader(data.ReadByte());
            }
            _decoder = new Decoder(new BitReader(data), _useCrunched);
            _input = data;
        }
        catch
        {
#if SYNC_ONLY
            data.Dispose();
#else
            await data.DisposeAsyncCompat().ConfigureAwait(false);
#endif
            throw;
        }
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_finished)
        {
            return 0;
        }
        if (_decoder is null)
        {
            await LoadInputAsync(cancellationToken).ConfigureAwait(false);
        }
        return ReadDecoded(buffer.Span);
    }
#endif
}
