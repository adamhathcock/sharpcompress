#nullable disable

using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Rar;

internal partial class RarStream
{
    public override async ValueTask DisposeAsync()
    {
        if (isDisposed)
        {
            return;
        }

        ReleaseReadBuffer();
        try
        {
            await readStream.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asynchronously initializes the RAR stream for reading.
    /// </summary>
    public async ValueTask InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized)
        {
            return;
        }

        fetch = true;
        await unpack
            .DoUnpackAsync(fileHeader, packedStream, this, cancellationToken)
            .ConfigureAwait(false);
        fetch = false;
        initialized = true;
        _position = 0;
    }

    /// <summary>
    /// Asynchronously reads bytes from the current stream into a buffer.
    /// </summary>
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        return await ReadImplAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadImplAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsFaulted)
        {
            throw new InvalidOperationException(
                "The RAR unpacker cannot resume after a failed read."
            );
        }
        if (count == 0)
        {
            return 0;
        }

        try
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            outTotal = 0;
            if (tmpCount > 0)
            {
                var toCopy = tmpCount < count ? tmpCount : count;
                Buffer.BlockCopy(tmpBuffer, tmpOffset, buffer, offset, toCopy);
                tmpOffset += toCopy;
                tmpCount -= toCopy;
                offset += toCopy;
                count -= toCopy;
                outTotal += toCopy;
            }
            if (count > 0 && unpack.DestSize > 0)
            {
                outBuffer = buffer;
                outOffset = offset;
                outCount = count;
                fetch = true;
                await unpack.DoUnpackAsync(cancellationToken).ConfigureAwait(false);
                fetch = false;
            }
            _position += outTotal;
            if (
                count > 0
                && outTotal == 0
                && (
                    fileHeader.IsSizeUnknown
                        ? !readStream.AllPartsConsumed
                            || (!readStream.CurrentHeader.IsSizeUnknown && _position != Length)
                        : _position < Length
                )
            )
            {
                // sanity check, eg if we try to decompress a redir entry
                throw new ArchiveOperationException(
                    $"unpacked file size does not match header: expected {Length} found {_position}"
                );
            }
            return outTotal;
        }
        catch
        {
            IsFaulted = true;
            throw;
        }
    }

#if !LEGACY_DOTNET
    /// <summary>
    /// Asynchronously reads bytes from the current stream into a memory buffer.
    /// </summary>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (MemoryMarshal.TryGetArray<byte>(buffer, out var segment))
        {
            return await ReadImplAsync(
                    segment.Array!,
                    segment.Offset,
                    buffer.Length,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        var array = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var bytesRead = await ReadImplAsync(array, 0, buffer.Length, cancellationToken)
                .ConfigureAwait(false);
            new ReadOnlySpan<byte>(array, 0, bytesRead).CopyTo(buffer.Span);
            return bytesRead;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array);
        }
    }
#endif

    /// <summary>
    /// Asynchronously writes bytes to the current stream.
    /// </summary>
    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }
}
