#nullable disable

using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Crypto;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA.RangeCoder;

internal partial class Encoder
{
    private const int AsyncOutputBufferSize = 8192;
    private byte[] _asyncOutputBuffer;
    private int _asyncOutputCount;

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask ShiftLowAsync(CancellationToken cancellationToken = default)
    {
        if ((uint)_low < 0xFF000000 || (uint)(_low >> 32) == 1)
        {
            var temp = _cache;
            var buffer = _asyncOutputBuffer ??= ArrayPool<byte>.Shared.Rent(AsyncOutputBufferSize);
            do
            {
                if (_asyncOutputCount == AsyncOutputBufferSize)
                {
                    await FlushBufferedOutputAsync(cancellationToken).ConfigureAwait(false);
                }
                buffer[_asyncOutputCount++] = (byte)(temp + (_low >> 32));
                temp = 0xFF;
            } while (--_cacheSize != 0);
            _cache = (byte)(((uint)_low) >> 24);
        }
        _cacheSize++;
        _low = ((uint)_low) << 8;
    }

    public async ValueTask EncodeBitAsync(
        uint size0,
        int numTotalBits,
        uint symbol,
        CancellationToken cancellationToken = default
    )
    {
        var newBound = (_range >> numTotalBits) * size0;
        if (symbol == 0)
        {
            _range = newBound;
        }
        else
        {
            _low += newBound;
            _range -= newBound;
        }
        while (_range < K_TOP_VALUE)
        {
            _range <<= 8;
            await ShiftLowAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask EncodeDirectBitsAsync(
        uint v,
        int numTotalBits,
        CancellationToken cancellationToken = default
    )
    {
        for (var i = numTotalBits - 1; i >= 0; i--)
        {
            _range >>= 1;
            if (((v >> i) & 1) == 1)
            {
                _low += _range;
            }
            if (_range < K_TOP_VALUE)
            {
                _range <<= 8;
                await ShiftLowAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask FlushBufferedOutputAsync(CancellationToken cancellationToken)
    {
        if (_asyncOutputCount != 0)
        {
#if !LEGACY_DOTNET
            if (_stream is Crc32Stream crcStream)
            {
                await crcStream
                    .WriteArrayAsync(_asyncOutputBuffer, 0, _asyncOutputCount, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
#endif
            {
                await _stream
                    .WriteAsync(_asyncOutputBuffer, 0, _asyncOutputCount, cancellationToken)
                    .ConfigureAwait(false);
            }
            _asyncOutputCount = 0;
        }
    }

    public async ValueTask FlushStreamAsync(CancellationToken cancellationToken = default)
    {
        await FlushBufferedOutputAsync(cancellationToken).ConfigureAwait(false);
        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal partial class Decoder
{
#if !LEGACY_DOTNET
    internal bool CanBufferLzmaInput => _fastLimit >= 5;

    // A normal match takes at most 2 flags, 10 length bits, 6 slot bits and 30
    // distance bits. Each bit consumes at most one byte during normalization.
    // Every non-terminal symbol produces at least one byte of output.
    private const int MaxInputPerSymbol = 48;

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<int> BufferLzmaInputAsync(CancellationToken cancellationToken)
    {
        var available = _fastBufferLen - _fastBufferPos;
        if (available >= MaxInputPerSymbol)
        {
            return available / MaxInputPerSymbol;
        }

        var remaining = _fastLimit - _total;
        var capacity = (int)Math.Min(FastBufferSize, remaining);
        _fastBuffer ??= ArrayPool<byte>.Shared.Rent(capacity);
        // Keep the unread suffix across refills, including a canceled partial fill.
        _fastBuffer.AsSpan(_fastBufferPos, available).CopyTo(_fastBuffer);
        _fastBufferPos = 0;
        _fastBufferLen = available;
        while (_fastBufferLen < capacity)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requested = capacity - _fastBufferLen;
            var read = await _stream
                .ReadAsync(_fastBuffer.AsMemory(_fastBufferLen, requested), cancellationToken)
                .ConfigureAwait(false);
            if ((uint)read > (uint)requested)
            {
                throw new InvalidFormatException("LZMA: invalid compressed input read count.");
            }
            if (read == 0)
            {
                break;
            }
            _fastBufferLen += read;
            if (
                _fastBufferLen < remaining
                && _fastBufferLen >= MaxInputPerSymbol
                && _fastLimit > FastBufferSize
            )
            {
                return _fastBufferLen / MaxInputPerSymbol;
            }
        }

        // After buffering, the CPU decoder cannot refill synchronously. A short fill
        // is rejected if a decode actually needs bytes beyond what was available.
        _stream = null;
        return int.MaxValue;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask InitLzma2ChunkAsync(
        Stream stream,
        int compressedSize,
        CancellationToken cancellationToken
    )
    {
        // LZMA2 explicitly bounds each compressed payload to at most 64 KiB. Fill the
        // existing fast input lease asynchronously; decoding can then be CPU-only,
        // without a synchronous read from the caller's stream or the next chunk header.
        if (compressedSize < 5 || compressedSize > FastBufferSize)
        {
            throw new DataErrorException();
        }
        cancellationToken.ThrowIfCancellationRequested();
        _fastBuffer ??= System.Buffers.ArrayPool<byte>.Shared.Rent(FastBufferSize);
        var offset = 0;
        while (offset < compressedSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await stream
                .ReadAsync(_fastBuffer.AsMemory(offset, compressedSize - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                // A truncated compressed payload is LZMA2 data corruption, not an
                // incomplete outer header. Keep the decoder's existing error category.
                throw new DataErrorException();
            }
            offset += read;
        }
        _stream = null;
        _range = uint.MaxValue;
        _code = 0;
        for (var i = 0; i < 5; i++)
        {
            _code = (_code << 8) | _fastBuffer[i];
        }
        _total = 5;
        _fastLimit = compressedSize;
        _fastBufferPos = 5;
        _fastBufferLen = compressedSize;
        // A corrupt payload may request more range bytes than the chunk holds. The fast
        // decoder then throws DataErrorException; it never fetches bytes from a following chunk.
        EndOfInputIsDataError = true;
    }
#endif

    private byte[] SingleByteBuffer => _singleByteBuffer ??= new byte[1];

    public ValueTask InitAsync(Stream stream, CancellationToken cancellationToken = default) =>
        InitAsync(stream, -1, cancellationToken);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask InitAsync(
        Stream stream,
        long inputSize,
        CancellationToken cancellationToken = default
    )
    {
        ResetInput(stream, inputSize);
        // Initialization is shared with callers that may choose synchronous decoding.
        // Do not read ahead until the first asynchronous range read.
        var buffer = SingleByteBuffer;
        for (var i = 0; i < 5; i++)
        {
            var read = await _stream
                .ReadAsync(buffer, 0, 1, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw CreateEndOfInputException();
            }
            _code = (_code << 8) | buffer[0];
        }
        _total = 5;
    }

    private ValueTask<byte> ReadRangeByteAsync(CancellationToken cancellationToken)
    {
#if !LEGACY_DOTNET
        if (_fastBufferPos < _fastBufferLen)
        {
            return new ValueTask<byte>(_fastBuffer[_fastBufferPos++]);
        }
#endif
        return RefillRangeByteAsync(cancellationToken);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<byte> RefillRangeByteAsync(CancellationToken cancellationToken)
    {
        // Never consume the next LZMA2 chunk header or bytes after a bounded stream.
        if (_fastLimit >= 0 && _total >= _fastLimit)
        {
            throw CreateEndOfInputException();
        }
#if !LEGACY_DOTNET
        if (_fastLimit >= 0)
        {
            // ZIP entries with unknown compressed sizes may share their source with the
            // next entry. Only prefetch when the caller supplied an explicit boundary.
            var count = (int)Math.Min(FastBufferSize, _fastLimit - _total);
            _fastBuffer ??= System.Buffers.ArrayPool<byte>.Shared.Rent(count);
            _fastBufferLen = await _stream
                .ReadAsync(_fastBuffer.AsMemory(0, count), cancellationToken)
                .ConfigureAwait(false);
            if (_fastBufferLen == 0)
            {
                throw CreateEndOfInputException();
            }
            _fastBufferPos = 1;
            return _fastBuffer[0];
        }
#endif
        var buffer = SingleByteBuffer;
        if (await _stream.ReadAsync(buffer, 0, 1, cancellationToken).ConfigureAwait(false) == 0)
        {
            throw CreateEndOfInputException();
        }
        return buffer[0];
    }

    public async ValueTask NormalizeAsync(CancellationToken cancellationToken = default)
    {
        while (_range < K_TOP_VALUE)
        {
            _code =
                (_code << 8) | await ReadRangeByteAsync(cancellationToken).ConfigureAwait(false);
            _range <<= 8;
            _total++;
        }
    }

    internal bool TryNormalizeBuffered()
    {
        if (_range >= K_TOP_VALUE)
        {
            return true;
        }
#if !LEGACY_DOTNET
        if (_fastBufferPos < _fastBufferLen)
        {
            _code = (_code << 8) | _fastBuffer[_fastBufferPos++];
            _range <<= 8;
            _total++;
            return true;
        }
#endif
        return false;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask Normalize2WithRefillAsync(CancellationToken cancellationToken)
    {
        _code = (_code << 8) | await RefillRangeByteAsync(cancellationToken).ConfigureAwait(false);
        _range <<= 8;
        _total++;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<uint> DecodeDirectBitsAsync(
        int numTotalBits,
        CancellationToken cancellationToken = default
    )
    {
        var range = _range;
        var code = _code;
        uint result = 0;
        for (var i = numTotalBits; i > 0; i--)
        {
            range >>= 1;
            var t = (code - range) >> 31;
            code -= range & (t - 1);
            result = (result << 1) | (1 - t);

            if (range < K_TOP_VALUE)
            {
                code =
                    (code << 8) | await ReadRangeByteAsync(cancellationToken).ConfigureAwait(false);
                range <<= 8;
                _total++;
            }
        }
        _range = range;
        _code = code;
        return result;
    }

    public async ValueTask<uint> DecodeBitAsync(
        uint size0,
        int numTotalBits,
        CancellationToken cancellationToken = default
    )
    {
        var newBound = (_range >> numTotalBits) * size0;
        uint symbol;
        if (_code < newBound)
        {
            symbol = 0;
            _range = newBound;
        }
        else
        {
            symbol = 1;
            _code -= newBound;
            _range -= newBound;
        }
        await NormalizeAsync(cancellationToken).ConfigureAwait(false);
        return symbol;
    }

    public async ValueTask DecodeAsync(
        uint start,
        uint size,
        CancellationToken cancellationToken = default
    )
    {
        _code -= start * _range;
        _range *= size;
        await NormalizeAsync(cancellationToken).ConfigureAwait(false);
    }
}
