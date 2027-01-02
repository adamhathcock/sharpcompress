using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA;

public partial class LzmaStream
{
    public static ValueTask<LzmaStream> CreateAsync(
        byte[] properties,
        Stream inputStream,
        long inputSize,
        long outputSize,
        bool leaveOpen = false
    ) =>
        CreateAsync(
            properties,
            inputStream,
            inputSize,
            outputSize,
            null,
            properties.Length < 5,
            leaveOpen
        );

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LzmaStream> CreateAsync(
        byte[] properties,
        Stream inputStream,
        long inputSize,
        long outputSize,
        Stream? presetDictionary,
        bool isLzma2,
        bool leaveOpen = false
    )
    {
        var lzma = new LzmaStream(
            properties,
            inputStream,
            inputSize,
            outputSize,
            isLzma2,
            leaveOpen
        );
        try
        {
            if (!isLzma2)
            {
                if (presetDictionary != null)
                {
                    await lzma._outWindow.TrainAsync(presetDictionary).ConfigureAwait(false);
                }

                var rangeDecoder = lzma._rangeDecoder = new RangeCoder.Decoder();
                await rangeDecoder
                    .InitAsync(inputStream, inputSize: inputSize)
                    .ConfigureAwait(false);
            }
            else
            {
                if (presetDictionary != null)
                {
                    await lzma._outWindow.TrainAsync(presetDictionary).ConfigureAwait(false);
                    lzma._needDictReset = false;
                }
            }
            return lzma;
        }
        catch
        {
            await lzma.ReleaseBuffersAsync().ConfigureAwait(false);
            throw;
        }
    }

    /*public static async ValueTask<LzmaStream> CreateAsync(
        LzmaEncoderProperties properties,
        bool isLzma2,
        Stream? presetDictionary,
        Stream outputStream
    )
    {
        var lzma = new LzmaStream(properties, isLzma2, presetDictionary);

        lzma._encoder!.SetStreams(null, outputStream, -1, -1);

        if (presetDictionary != null)
        {
            lzma._encoder.Train(presetDictionary);
        }
        return lzma;
    }*/

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask DecodeChunkHeaderAsync(CancellationToken cancellationToken = default)
    {
#if !LEGACY_DOTNET
        _bufferedAsyncInputReady = false;
#endif
        var headerBuffer = GetAsyncHeaderBuffer();
        await _inputStream!
            .ReadExactAsync(headerBuffer, 0, 1, cancellationToken)
            .ConfigureAwait(false);
        var control = headerBuffer[0];
        _inputPosition++;

        if (control == 0x00)
        {
            if (_isLzma2 && _decoder is { HasEndMarker: true })
            {
                throw new DataErrorException();
            }

            _endReached = true;
            return;
        }

        if (control >= 0xE0 || control == 0x01)
        {
            _needProps = true;
            _needDictReset = false;
            _outWindow.Reset();
        }
        else if (_needDictReset)
        {
            throw new DataErrorException();
        }

        if (control >= 0x80)
        {
            var rangeDecoder = _rangeDecoder ??= new RangeCoder.Decoder();
            _uncompressedChunk = false;

            _availableBytes = (control & 0x1F) << 16;
            await _inputStream!
                .ReadExactAsync(headerBuffer, 0, 2, cancellationToken)
                .ConfigureAwait(false);
            _availableBytes += (headerBuffer[0] << 8) + headerBuffer[1] + 1;
            _inputPosition += 2;

            await _inputStream!
                .ReadExactAsync(headerBuffer, 0, 2, cancellationToken)
                .ConfigureAwait(false);
            _rangeDecoderLimit = (headerBuffer[0] << 8) + headerBuffer[1] + 1;
            _inputPosition += 2;

            if (control >= 0xC0)
            {
                _needProps = false;
                await _inputStream!
                    .ReadExactAsync(headerBuffer, 0, 1, cancellationToken)
                    .ConfigureAwait(false);
                _inputPosition++;
                SetChunkProperties(headerBuffer[0]);
            }
            else if (_needProps)
            {
                throw new DataErrorException();
            }
            else if (control >= 0xA0)
            {
                _decoder ??= new Decoder();
                _decoder.SetDecoderProperties(Properties);
            }

#if !LEGACY_DOTNET
            await rangeDecoder
                .InitLzma2ChunkAsync(
                    _inputStream,
                    checked((int)_rangeDecoderLimit),
                    cancellationToken
                )
                .ConfigureAwait(false);
            _bufferedAsyncInputReady = true;
#else
            // Bound range input to this chunk, as InitLzma2ChunkAsync does on modern targets.
            rangeDecoder.EndOfInputIsDataError = true;
            await rangeDecoder
                .InitAsync(_inputStream, _rangeDecoderLimit, cancellationToken)
                .ConfigureAwait(false);
#endif
        }
        else if (control > 0x02)
        {
            throw new DataErrorException();
        }
        else
        {
            _uncompressedChunk = true;
            await _inputStream!
                .ReadExactAsync(headerBuffer, 0, 2, cancellationToken)
                .ConfigureAwait(false);
            _availableBytes = (headerBuffer[0] << 8) + headerBuffer[1] + 1;
            _inputPosition += 2;
        }
    }

    private ValueTask<bool> DecodeBlockAsync(CancellationToken cancellationToken)
    {
#if !LEGACY_DOTNET
        if (_bufferedAsyncInputReady)
        {
            cancellationToken.ThrowIfCancellationRequested();
#pragma warning disable VSTHRD103 // The compressed payload is already in memory; this call performs CPU work only.
            return new ValueTask<bool>(_decoder!.Code(_dictionarySize, _outWindow, _rangeDecoder!));
#pragma warning restore VSTHRD103
        }
        if (_isLzma2)
        {
            // Do not enter the decoder after a canceled or failed chunk fill.
            throw new DataErrorException();
        }
        if (_rangeDecoder!.CanBufferLzmaInput)
        {
            return DecodeBufferedLzmaAsync(cancellationToken);
        }
#endif
        return _decoder!.CodeAsync(_dictionarySize, _outWindow, _rangeDecoder!, cancellationToken);
    }

#if !LEGACY_DOTNET
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> DecodeBufferedLzmaAsync(CancellationToken cancellationToken)
    {
        var budget = await _rangeDecoder!
            .BufferLzmaInputAsync(cancellationToken)
            .ConfigureAwait(false);
        _bufferedAsyncInputReady = budget == int.MaxValue;
        cancellationToken.ThrowIfCancellationRequested();
        // Stop before another symbol could require synchronous I/O. The read loop
        // drains this output before requesting more compressed input asynchronously.
        _outWindow.SetLimit(Math.Min(budget, _outWindow.FastLimit - _outWindow.Total));
#pragma warning disable VSTHRD103 // The input budget covers all symbols in this batch.
        return _decoder!.Code(_dictionarySize, _outWindow, _rangeDecoder);
#pragma warning restore VSTHRD103
    }

    private bool CanDecodeBufferedInput =>
        _bufferedAsyncInputReady || (!_isLzma2 && _rangeDecoder!.CanBufferLzmaInput);
#endif

    private bool CanResumeRead(Exception error, long startPosition)
    {
#if !LEGACY_DOTNET
        // Raw LZMA can resume a partial fill; LZMA2 needs a fully buffered chunk.
        // Neither decoder can replay output already produced by this read.
        return error is OperationCanceledException
            && _position == startPosition
            && CanDecodeBufferedInput;
#else
        return false;
#endif
    }

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        cancellationToken.ThrowIfCancellationRequested();
        if (count > 0)
        {
            EnsureReadMode(ReadMode.Asynchronous);
        }

        var startPosition = _position;
        try
        {
            return await ReadCoreAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (!CanResumeRead(error, startPosition))
        {
            _faulted = true;
            throw;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadCoreAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (_endReached)
        {
            return 0;
        }

        var total = 0;
        while (total < count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_availableBytes == 0)
            {
                if (_isLzma2)
                {
                    await DecodeChunkHeaderAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _endReached = true;
                }
                if (_endReached)
                {
                    break;
                }
            }

            if (_availableBytes < 0)
            {
                throw new DataErrorException();
            }

            var toProcess = count - total;
            if (toProcess > _availableBytes)
            {
                toProcess = (int)_availableBytes;
            }
#if !LEGACY_DOTNET
            if (!_uncompressedChunk && CanDecodeBufferedInput)
            {
                // Bound CPU-only work between cancellation checks, even for huge caller buffers.
                toProcess = Math.Min(toProcess, 16 * 1024);
            }
#endif

            _outWindow.SetLimit(toProcess);
            if (_uncompressedChunk)
            {
                _inputPosition += await _outWindow
                    .CopyStreamAsync(_inputStream, toProcess, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (await DecodeBlockAsync(cancellationToken).ConfigureAwait(false))
            {
                HandleEndMarker();
            }

            var read = _outWindow.Read(buffer, offset, toProcess);
            if (read == 0 && _availableBytes > 0)
            {
                throw new DataErrorException();
            }
            total += read;
            offset += read;
            _position += read;
            _availableBytes -= read;

            if (_availableBytes == 0 && !_uncompressedChunk)
            {
                var rangeDecoder = _rangeDecoder!;
                if (_isLzma2 && _decoder!.HasEndMarker)
                {
                    throw new DataErrorException();
                }

                if (
                    !rangeDecoder.IsFinished
                    || (_rangeDecoderLimit >= 0 && rangeDecoder._total != _rangeDecoderLimit)
                )
                {
                    _outWindow.SetLimit(toProcess + 1);
                    if (!await DecodeBlockAsync(cancellationToken).ConfigureAwait(false))
                    {
                        rangeDecoder.ReleaseStream();
                        throw new DataErrorException();
                    }
                }

                rangeDecoder.ReleaseStream();

                _inputPosition += rangeDecoder._total;
                if (_outWindow.HasPending)
                {
                    throw new DataErrorException();
                }
            }
        }

        if (_endReached)
        {
            if (_inputSize >= 0 && _inputPosition != _inputSize)
            {
                throw new DataErrorException();
            }
            if (_outputSize >= 0 && _position != _outputSize)
            {
                throw new DataErrorException();
            }
        }

        return total;
    }

#if !LEGACY_DOTNET
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (!buffer.IsEmpty)
        {
            EnsureReadMode(ReadMode.Asynchronous);
        }

        var startPosition = _position;
        try
        {
            return await ReadCoreAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!CanResumeRead(error, startPosition))
        {
            _faulted = true;
            throw;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadCoreAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    )
    {
        if (_endReached)
        {
            return 0;
        }

        var total = 0;
        var offset = 0;
        var count = buffer.Length;
        while (total < count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_availableBytes == 0)
            {
                if (_isLzma2)
                {
                    await DecodeChunkHeaderAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    _endReached = true;
                }
                if (_endReached)
                {
                    break;
                }
            }

            if (_availableBytes < 0)
            {
                throw new DataErrorException();
            }

            var toProcess = count - total;
            if (toProcess > _availableBytes)
            {
                toProcess = (int)_availableBytes;
            }
#if !LEGACY_DOTNET
            if (!_uncompressedChunk && CanDecodeBufferedInput)
            {
                toProcess = Math.Min(toProcess, 16 * 1024);
            }
#endif

            _outWindow.SetLimit(toProcess);
            if (_uncompressedChunk)
            {
                _inputPosition += await _outWindow
                    .CopyStreamAsync(_inputStream, toProcess, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (await DecodeBlockAsync(cancellationToken).ConfigureAwait(false))
            {
                HandleEndMarker();
            }

            var read = _outWindow.Read(buffer, offset, toProcess);
            if (read == 0 && _availableBytes > 0)
            {
                throw new DataErrorException();
            }
            total += read;
            offset += read;
            _position += read;
            _availableBytes -= read;

            if (_availableBytes == 0 && !_uncompressedChunk)
            {
                var rangeDecoder = _rangeDecoder!;
                if (_isLzma2 && _decoder!.HasEndMarker)
                {
                    throw new DataErrorException();
                }

                if (
                    !rangeDecoder.IsFinished
                    || (_rangeDecoderLimit >= 0 && rangeDecoder._total != _rangeDecoderLimit)
                )
                {
                    _outWindow.SetLimit(toProcess + 1);
                    if (!await DecodeBlockAsync(cancellationToken).ConfigureAwait(false))
                    {
                        rangeDecoder.ReleaseStream();
                        throw new DataErrorException();
                    }
                }

                rangeDecoder.ReleaseStream();

                _inputPosition += rangeDecoder._total;
                if (_outWindow.HasPending)
                {
                    throw new DataErrorException();
                }
            }
        }

        if (_endReached)
        {
            if (_inputSize >= 0 && _inputPosition != _inputSize)
            {
                throw new DataErrorException();
            }
            if (_outputSize >= 0 && _position != _outputSize)
            {
                throw new DataErrorException();
            }
        }

        return total;
    }
#endif

    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_encoder != null)
        {
            using var input = _encoder.BorrowInput(buffer, offset, count);
            _position = await _encoder
                .CodeAsync(input.Stream, false, cancellationToken)
                .ConfigureAwait(false);
        }
    }

#if !LEGACY_DOTNET
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_encoder != null)
        {
            using var input = _encoder.BorrowInput(buffer);
            _position = await _encoder
                .CodeAsync(input.Stream, false, cancellationToken)
                .ConfigureAwait(false);
        }
    }
#endif

#if STREAM_DISPOSEASYNC
    public override async ValueTask DisposeAsync()
#else
    public async ValueTask DisposeAsync()
#endif
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        try
        {
            if (_encoder != null)
            {
                _position = await _encoder.CodeAsync(null, true).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                await ReleaseBuffersAsync().ConfigureAwait(false);
            }
            finally
            {
                if (!_leaveOpen)
                {
                    if (_inputStream is IAsyncDisposable asyncDisposableInputStream)
                    {
                        await asyncDisposableInputStream.DisposeAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        _inputStream?.Dispose();
                    }
                }
            }
        }

#if STREAM_DISPOSEASYNC
        await base.DisposeAsync().ConfigureAwait(false);
#endif
        GC.SuppressFinalize(this);
    }

    private async ValueTask ReleaseBuffersAsync()
    {
        try
        {
#pragma warning disable VSTHRD103 // Encoder.Dispose only returns buffers; finalization is separate.
            try
            {
                _encoder?.Dispose();
            }
            finally
            {
                if (_decoder is not null)
                {
                    await _decoder.DisposeAsync().ConfigureAwait(false);
                }
            }
#pragma warning restore VSTHRD103
        }
        finally
        {
            try
            {
                await _outWindow.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _rangeDecoder?.ReleaseStream();
                ReturnAsyncHeaderBuffer();
            }
        }
    }
}
