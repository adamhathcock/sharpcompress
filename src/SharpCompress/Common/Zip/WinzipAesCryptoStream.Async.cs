using System;
using System.Buffers;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Zip;

internal partial class WinzipAesCryptoStream
{
    public override async ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            await base.DisposeAsync().ConfigureAwait(false);
            return;
        }
        _isDisposed = true;
        try
        {
            if (_writing)
            {
                await _stream
                    .WriteAsync(FinishAuthentication(), 0, _authenticationTag.Length)
                    .ConfigureAwait(false);
            }
            else if (!_authRead)
            {
                await DrainAndVerifyAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            ReleaseResources();
            await _stream.DisposeAsyncCompat().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private async ValueTask VerifyAuthenticationAsync(CancellationToken cancellationToken)
    {
        _authenticationFailure?.Throw();
        if (_authRead)
        {
            return;
        }
        try
        {
            while (_authenticationTagBytesRead < _authenticationTag.Length)
            {
                var read = await _stream
                    .ReadAsync(
                        _authenticationTag,
                        _authenticationTagBytesRead,
                        _authenticationTag.Length - _authenticationTagBytesRead,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IncompleteArchiveException(
                        "Unexpected end of WinZip AES authentication tag."
                    );
                }
                _authenticationTagBytesRead += read;
            }
            ValidateAuthentication(_authenticationTag);
            _authRead = true;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is transient; keep the tag prefix so disposal can finish verification.
            throw;
        }
        catch (Exception exception)
        {
            _authRead = true;
            _authenticationFailure = ExceptionDispatchInfo.Capture(exception);
            throw;
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask DrainAndVerifyAsync(CancellationToken cancellationToken = default)
    {
        // Only authentication is needed for discarded ciphertext, not decryption.
        while (_totalBytesLeftToRead > 0)
        {
            _ioBuffer ??= _pool.Rent(BatchSize);
            await ReadCiphertextAsync(_ioBuffer, 0, BatchSize, cancellationToken)
                .ConfigureAwait(false);
        }
        await VerifyAuthenticationAsync(cancellationToken).ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(WinzipAesCryptoStream));
        }
        if (!_writing)
        {
            throw new NotSupportedException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        while (count > 0)
        {
            // The caller owns the plaintext. Transform a bounded copy and authenticate ciphertext.
            _ioBuffer ??= _pool.Rent(BatchSize);
            var length = Math.Min(count, BatchSize);
            Buffer.BlockCopy(buffer, offset, _ioBuffer, 0, length);
            TransformBlocks(_ioBuffer, 0, length);
            _authentication.TransformBlock(_ioBuffer, 0, length, null, 0);
            await _stream.WriteAsync(_ioBuffer, 0, length, cancellationToken).ConfigureAwait(false);
            offset += length;
            count -= length;
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken) =>
        CanWrite ? _stream.FlushAsync(cancellationToken) : Task.CompletedTask;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(WinzipAesCryptoStream));
        }
        if (_writing)
        {
            throw new NotSupportedException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        _authenticationFailure?.Throw();
        if (count == 0)
        {
            return 0;
        }
        if (_totalBytesLeftToRead == 0)
        {
            await VerifyAuthenticationAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }
        var read = await ReadCiphertextAsync(buffer, offset, count, cancellationToken)
            .ConfigureAwait(false);
        if (_totalBytesLeftToRead == 0)
        {
            await VerifyAuthenticationAsync(cancellationToken).ConfigureAwait(false);
        }

        TransformBlocks(buffer, offset, read);
        // ZIP64 and descriptor readers can keep the underlying stream open after EOF.
        if (_totalBytesLeftToRead == 0)
        {
            ReleaseKeystream();
        }
        return read;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<int> ReadCiphertextAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        var bytesToRead = count;
        if (count > _totalBytesLeftToRead)
        {
            bytesToRead = (int)_totalBytesLeftToRead;
        }
        var read = await _stream
            .ReadAsync(buffer, offset, bytesToRead, cancellationToken)
            .ConfigureAwait(false);
        if (read == 0)
        {
            _authRead = true;
            throw new IncompleteArchiveException("Unexpected end of WinZip AES ciphertext.");
        }
        _authentication.TransformBlock(buffer, offset, read, null, 0);
        _totalBytesLeftToRead -= read;
        return read;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var segment))
        {
            return await ReadAsync(segment.Array!, segment.Offset, segment.Count, cancellationToken)
                .ConfigureAwait(false);
        }
        var rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var read = await ReadAsync(rented, 0, buffer.Length, cancellationToken)
                .ConfigureAwait(false);
            rented.AsSpan(0, read).CopyTo(buffer.Span);
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }
#endif
}
