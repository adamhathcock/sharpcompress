using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Xz;

public sealed partial class XZBlock
{
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        var bytesRead = 0;
        if (!HeaderIsLoaded)
        {
            await LoadHeaderAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!_streamConnected)
        {
            ConnectStream();
        }

        if (!_endOfStream)
        {
            bytesRead = await _decomStream
                .NotNull()
#if !LEGACY_DOTNET
                .ReadAsync(buffer.AsMemory(offset, count), cancellationToken)
#else
                .ReadAsync(buffer, offset, count, cancellationToken)
#endif
                .ConfigureAwait(false);
            UpdateCheck(buffer, offset, bytesRead);
        }

        if (bytesRead != count)
        {
            _endOfStream = true;
        }

        if (_endOfStream && !_paddingSkipped)
        {
            await SkipPaddingAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_endOfStream && !_crcChecked)
        {
            await CheckCrcAsync(cancellationToken).ConfigureAwait(false);
        }

        return bytesRead;
    }

#if !LEGACY_DOTNET
    internal bool TryReadBuffered(
        Memory<byte> buffer,
        CancellationToken cancellationToken,
        out int read
    )
    {
        read = 0;
        if (
            _streamConnected
            && !_endOfStream
            && _decomStream is Filters.BlockFilter filter
            && filter.BaseStream is Filters.BcjFilterStream buffered
            && buffered.TryReadBuffered(buffer, cancellationToken, out read)
        )
        {
            // Buffered data still contributes to the same block check, exactly once.
            UpdateCheck(buffer.Slice(0, read));
            return true;
        }
        return false;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
        {
            return 0;
        }
        if (!HeaderIsLoaded)
        {
            await LoadHeaderAsync(cancellationToken).ConfigureAwait(false);
        }
        if (!_streamConnected)
        {
            ConnectStream();
        }
        var bytesRead = 0;
        if (!_endOfStream)
        {
            bytesRead = await _decomStream
                .NotNull()
                .ReadAsync(buffer, cancellationToken)
                .ConfigureAwait(false);
            UpdateCheck(buffer.Slice(0, bytesRead));
        }
        if (bytesRead != buffer.Length)
        {
            _endOfStream = true;
        }
        if (_endOfStream && !_paddingSkipped)
        {
            await SkipPaddingAsync(cancellationToken).ConfigureAwait(false);
        }
        if (_endOfStream && !_crcChecked)
        {
            await CheckCrcAsync(cancellationToken).ConfigureAwait(false);
        }
        return bytesRead;
    }

    private void UpdateCheck(ReadOnlyMemory<byte> bytes)
    {
        _uncompressedBytes += (ulong)bytes.Length;
        if (bytes.IsEmpty || _checkType == CheckType.NONE)
        {
            return;
        }
        switch (_checkType)
        {
            case CheckType.CRC32:
                _crc32 = Crc32.Update(_crc32, bytes.Span);
                break;
            case CheckType.CRC64:
                _crc64 = Crc64.UpdateXz(_crc64, bytes.Span);
                break;
            case CheckType.SHA256:
                if (MemoryMarshal.TryGetArray(bytes, out var array))
                {
                    _sha256
                        .NotNull()
                        .TransformBlock(array.Array!, array.Offset, array.Count, null, 0);
                }
                else
                {
                    // HashAlgorithm's streaming API needs arrays. Bound the fallback copy for
                    // native/custom memory instead of allocating a request-sized temporary array.
                    var scratch = ArrayPool<byte>.Shared.Rent(8192);
                    try
                    {
                        while (!bytes.IsEmpty)
                        {
                            var count = Math.Min(bytes.Length, 8192);
                            bytes.Span.Slice(0, count).CopyTo(scratch);
                            _sha256.NotNull().TransformBlock(scratch, 0, count, null, 0);
                            bytes = bytes.Slice(count);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(scratch);
                    }
                }
                break;
        }
    }
#endif

    private async ValueTask SkipPaddingAsync(CancellationToken cancellationToken = default)
    {
        ValidateSizes();
        var bytes = (BaseStream.Position - _startPosition) % 4;
        if (bytes > 0)
        {
            var size = 4 - (int)bytes;
            var paddingBytes = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                await BaseStream
                    .ReadExactAsync(paddingBytes, 0, size, cancellationToken)
                    .ConfigureAwait(false);
                for (var i = 0; i < size; i++)
                {
                    if (paddingBytes[i] != 0)
                    {
                        throw new InvalidFormatException("Padding bytes were non-null");
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(paddingBytes);
            }
        }
        _paddingSkipped = true;
    }

    private async ValueTask CheckCrcAsync(CancellationToken cancellationToken = default)
    {
        var crc = ArrayPool<byte>.Shared.Rent(_checkSize);
        try
        {
            await BaseStream
                .ReadExactAsync(crc, 0, _checkSize, cancellationToken)
                .ConfigureAwait(false);
            VerifyCheck(crc.AsSpan().Slice(0, _checkSize));
            _crcChecked = true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(crc);
        }
    }

    private async ValueTask LoadHeaderAsync(CancellationToken cancellationToken = default)
    {
        await ReadHeaderSizeAsync(cancellationToken).ConfigureAwait(false);
        var headerCache = await CacheHeaderAsync(cancellationToken).ConfigureAwait(false);

        using (var cache = new MemoryStream(headerCache))
        using (var cachedReader = new BinaryReader(cache))
        {
            cachedReader.BaseStream.Position = 1; // skip the header size byte
            ReadBlockFlags(cachedReader);
            ReadFilters(cachedReader);
        }
        HeaderIsLoaded = true;
    }

    private async ValueTask ReadHeaderSizeAsync(CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1);
        try
        {
            await BaseStream.ReadExactAsync(buffer, 0, 1, cancellationToken).ConfigureAwait(false);
            _blockHeaderSizeByte = buffer[0];
            if (_blockHeaderSizeByte == 0)
            {
                throw new XZIndexMarkerReachedException();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async ValueTask<byte[]> CacheHeaderAsync(CancellationToken cancellationToken = default)
    {
        var blockHeaderWithoutCrc = new byte[BlockHeaderSize - 4];
        blockHeaderWithoutCrc[0] = _blockHeaderSizeByte;
        var read = await BaseStream
            .ReadAsync(blockHeaderWithoutCrc, 1, BlockHeaderSize - 5, cancellationToken)
            .ConfigureAwait(false);
        if (read != BlockHeaderSize - 5)
        {
            throw new IncompleteArchiveException("Reached end of stream unexpectedly");
        }

        var crc = await BaseStream
            .ReadLittleEndianUInt32Async(cancellationToken)
            .ConfigureAwait(false);
        var calcCrc = Crc32.Compute(blockHeaderWithoutCrc);
        if (crc != calcCrc)
        {
            throw new InvalidFormatException("Block header corrupt");
        }

        return blockHeaderWithoutCrc;
    }
}
