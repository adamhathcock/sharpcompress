using System;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Zip;

internal partial class PkwareTraditionalCryptoStream
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        if (_mode == CryptoMode.Encrypt)
        {
            throw new NotSupportedException("This stream does not encrypt via Read()");
        }

        ThrowHelper.ThrowIfNull(buffer);

        var readBytes = await _stream
            .ReadAsync(buffer, offset, count, cancellationToken)
            .ConfigureAwait(false);
        _encryptor.Decrypt(buffer.AsSpan(offset, readBytes));
        return readBytes;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        if (_mode == CryptoMode.Encrypt)
        {
            throw new NotSupportedException("This stream does not encrypt via Read()");
        }

        var readBytes = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        _encryptor.Decrypt(buffer.Span.Slice(0, readBytes));
        return readBytes;
    }
#endif

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        if (_mode != CryptoMode.Encrypt)
        {
            throw new NotSupportedException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        while (count > 0)
        {
            _writeBuffer ??= _pool.Rent(WriteBufferSize);
            var length = Math.Min(count, WriteBufferSize);
            _encryptor.Encrypt(buffer.AsSpan(offset, length), _writeBuffer);
            await _stream
                .WriteAsync(_writeBuffer, 0, length, cancellationToken)
                .ConfigureAwait(false);
            offset += length;
            count -= length;
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken) =>
        CanWrite ? _stream.FlushAsync(cancellationToken) : Task.CompletedTask;
}
