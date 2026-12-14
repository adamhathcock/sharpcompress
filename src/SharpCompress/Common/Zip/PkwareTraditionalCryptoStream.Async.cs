using System;
using System.Buffers;
using System.IO;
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
        if (_mode == CryptoMode.Encrypt)
        {
            throw new NotSupportedException("This stream does not encrypt via Read()");
        }

        ThrowHelper.ThrowIfNull(buffer);

        var temp = new byte[count];
        var readBytes = await _stream
            .ReadAsync(temp, 0, count, cancellationToken)
            .ConfigureAwait(false);
        var decrypted = _encryptor.Decrypt(temp, readBytes);
        Buffer.BlockCopy(decrypted, 0, buffer, offset, readBytes);
        return readBytes;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (_mode == CryptoMode.Encrypt)
        {
            throw new NotSupportedException("This stream does not encrypt via Read()");
        }

        byte[] temp = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            int readBytes = await _stream
                .ReadAsync(temp.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);
            var decrypted = _encryptor.Decrypt(temp, readBytes);
            decrypted.AsMemory(0, readBytes).CopyTo(buffer);
            return readBytes;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(temp);
        }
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
        if (_writeBuffer is null)
        {
            throw new NotSupportedException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        while (count > 0)
        {
            var length = Math.Min(count, _writeBuffer.Length);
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
