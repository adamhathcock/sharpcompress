using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA;

/// <summary>
/// Write-only stream that compresses data using the LZMA2 framing format.
/// Buffers input, compresses in chunks, and writes LZMA2-framed output to the underlying stream.
/// Each chunk is independently compressed with reset LZMA state and reusable workspaces.
/// </summary>
internal sealed class Lzma2EncoderStream : Stream
{
    // Max uncompressed chunk size per LZMA2 spec: (0x1F << 16) + 0xFFFF + 1 = 2MB
    private const int MAX_UNCOMPRESSED_CHUNK_SIZE = (0x1F << 16) + 0xFFFF + 1;

    // Max compressed payload per LZMA2 chunk header: 0xFFFF + 1 = 64KB
    private const int MAX_COMPRESSED_CHUNK_SIZE = 0xFFFF + 1;

    // Max uncompressed sub-chunk for raw (uncompressed) chunks: 0xFFFF + 1 = 64KB
    private const int MAX_UNCOMPRESSED_SUBCHUNK_SIZE = 0xFFFF + 1;

    private readonly Stream _output;
    private readonly int _dictionarySize;
    private readonly int _numFastBytes;
    private readonly byte[] _buffer;
    private readonly ArrayPool<byte> _bufferPool;
    private readonly byte[] _properties;
    private readonly Encoder _encoder;
    private PooledMemoryStream? _compressedOutput;
    private Decoder? _trialDecoder;
    private RangeCoder.Decoder? _trialRangeDecoder;
    private int _bufferPosition;
    private bool _isFirstChunk = true;
    private bool _isDisposed;
    private byte _lzmaPropertiesByte;

    /// <summary>
    /// Creates a new LZMA2 encoder stream.
    /// </summary>
    /// <param name="output">The stream to write LZMA2-framed compressed data to.</param>
    /// <param name="dictionarySize">Dictionary size for LZMA compression.</param>
    /// <param name="numFastBytes">Number of fast bytes for LZMA compression.</param>
    /// <param name="encoder">Encoder to reuse once this stream is disposed, or null for a new one.</param>
    public Lzma2EncoderStream(
        Stream output,
        int dictionarySize,
        int numFastBytes,
        Encoder? encoder = null
    )
        : this(output, dictionarySize, numFastBytes, ArrayPool<byte>.Shared, encoder) { }

    internal Lzma2EncoderStream(
        Stream output,
        int dictionarySize,
        int numFastBytes,
        ArrayPool<byte> bufferPool,
        Encoder? encoder = null
    )
    {
        _output = output;
        _dictionarySize = dictionarySize;
        _numFastBytes = numFastBytes;
        _bufferPool = bufferPool;
        _bufferPosition = 0;

        var encoderProps = new LzmaEncoderProperties(eos: false, _dictionarySize, _numFastBytes);
        _encoder = encoder ?? new Encoder();
        _encoder.SetCoderProperties(encoderProps.PropIDs, encoderProps.Properties);

        Span<byte> lzmaProperties = stackalloc byte[5];
        _encoder.WriteCoderProperties(lzmaProperties);
        _lzmaPropertiesByte = lzmaProperties[0];
        _properties = [EncodeDictionarySize(_dictionarySize)];

        // Rent last so failed property validation or setup cannot strand a pooled buffer.
        _buffer = bufferPool.Rent(MAX_UNCOMPRESSED_CHUNK_SIZE);
    }

    /// <summary>
    /// Gets the 1-byte LZMA2 properties (encoded dictionary size).
    /// </summary>
    public byte[] Properties => _properties;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => !_isDisposed;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        WriteCore(buffer.AsSpan(offset, count));
    }

#if !LEGACY_DOTNET
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ThrowIfDisposed();
        WriteCore(buffer);
    }
#endif

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            var toCopy = Math.Min(buffer.Length, MAX_UNCOMPRESSED_CHUNK_SIZE - _bufferPosition);
            buffer.Slice(0, toCopy).CopyTo(_buffer.AsSpan(_bufferPosition));
            _bufferPosition += toCopy;
            buffer = buffer.Slice(toCopy);

            if (_bufferPosition == MAX_UNCOMPRESSED_CHUNK_SIZE)
            {
                FlushChunk();
            }
        }
    }

    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfDisposed();
        while (count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var toCopy = Math.Min(count, MAX_UNCOMPRESSED_CHUNK_SIZE - _bufferPosition);
            Buffer.BlockCopy(buffer, offset, _buffer, _bufferPosition, toCopy);
            _bufferPosition += toCopy;
            offset += toCopy;
            count -= toCopy;

            if (_bufferPosition == MAX_UNCOMPRESSED_CHUNK_SIZE)
            {
                await FlushChunkAsync(cancellationToken).ConfigureAwait(false);
            }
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
        var offset = 0;
        var count = buffer.Length;
        while (count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var toCopy = Math.Min(count, MAX_UNCOMPRESSED_CHUNK_SIZE - _bufferPosition);
            buffer.Slice(offset, toCopy).Span.CopyTo(_buffer.AsSpan(_bufferPosition, toCopy));
            _bufferPosition += toCopy;
            offset += toCopy;
            count -= toCopy;

            if (_bufferPosition == MAX_UNCOMPRESSED_CHUNK_SIZE)
            {
                await FlushChunkAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
#endif

    public override void Flush() { }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(Lzma2EncoderStream));
        }
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;

            try
            {
                // Flush remaining buffered data
                if (_bufferPosition > 0)
                {
                    FlushChunk();
                }

                // Write LZMA2 end marker
                _output.WriteByte(0x00);
            }
            finally
            {
                ReleaseBuffers();
            }
        }
        base.Dispose(disposing);
    }

    private static readonly byte[] _endMarker = [0x00];

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
#if STREAM_DISPOSEASYNC
    public override async ValueTask DisposeAsync()
#else
    public async ValueTask DisposeAsync()
#endif
    {
        if (!_isDisposed)
        {
            _isDisposed = true;

            try
            {
                if (_bufferPosition > 0)
                {
                    await FlushChunkAsync().ConfigureAwait(false);
                }
#if !LEGACY_DOTNET || NETSTANDARD2_1

                await _output.WriteAsync(new Memory<byte>(_endMarker)).ConfigureAwait(false);
#else
                await _output.WriteAsync(_endMarker, 0, 1).ConfigureAwait(false);
#endif
            }
            finally
            {
                ReleaseBuffers();
            }
        }

#if STREAM_DISPOSEASYNC
        await base.DisposeAsync().ConfigureAwait(false);
#endif
    }

    private void ReleaseBuffers()
    {
        // Returning the input buffer must not depend on successful output or encoder cleanup.
        try
        {
            _compressedOutput?.Dispose();
            _compressedOutput = null;
            ReleaseTrialBuffers();
            _encoder.Dispose();
        }
        finally
        {
            _bufferPool.Return(_buffer);
        }
    }

    private void ReleaseTrialBuffers()
    {
        _trialRangeDecoder?.ReleaseStream();
        _trialRangeDecoder = null;
        _trialDecoder?.Dispose();
    }

    private void FlushChunk()
    {
        if (_bufferPosition == 0)
        {
            return;
        }

        var uncompressedSize = _bufferPosition;
        var uncompressedData = _buffer.AsSpan(0, uncompressedSize);
        _bufferPosition = 0;

        try
        {
            var compressed = TryCompressBlock(_buffer, uncompressedSize);
            if (compressed is not null)
            {
                WriteCompressedChunk(uncompressedData.Length, compressed, (int)compressed.Length);
            }
            else
            {
                WriteUncompressedChunks(uncompressedData);
            }
        }
        finally
        {
            ResetCompressedOutput();
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask FlushChunkAsync(CancellationToken cancellationToken = default)
    {
        if (_bufferPosition == 0)
        {
            return;
        }

        var uncompressedSize = _bufferPosition;
        var uncompressedData = _buffer.AsMemory(0, uncompressedSize);
        _bufferPosition = 0;

        try
        {
            var compressed = TryCompressBlock(_buffer, uncompressedSize);
            if (compressed is not null)
            {
                await WriteCompressedChunkAsync(
                        uncompressedData.Length,
                        compressed,
                        (int)compressed.Length,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            else
            {
                await WriteUncompressedChunksAsync(uncompressedData, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            ResetCompressedOutput();
        }
    }

    private void ResetCompressedOutput()
    {
        if (_compressedOutput is { } output)
        {
            output.SetLength(0);
            // A rejected compression attempt can produce far more than a valid chunk.
            if (output.Capacity > MAX_COMPRESSED_CHUNK_SIZE)
            {
                output.Capacity = MAX_COMPRESSED_CHUNK_SIZE;
            }
        }
    }

    private PooledMemoryStream? TryCompressBlock(byte[] data, int length)
    {
        try
        {
            using var input = _encoder.BorrowInput(data.AsMemory(0, length));
            var outputMs = _compressedOutput ??= new PooledMemoryStream(
                capacity: 0,
                blockSize: MAX_COMPRESSED_CHUNK_SIZE
            );
            _encoder.Code(input.Stream, outputMs, length, -1, null);
            // This encoder does not emit an end marker. All bytes emitted before
            // the final range flush are needed to decode the input symbols, so
            // trimming the flush cannot make this lower bound any smaller.
            var bytesBeforeFlush = outputMs.Length - _encoder.FinalRangeFlushBytes;
            if (bytesBeforeFlush > MAX_COMPRESSED_CHUNK_SIZE || bytesBeforeFlush >= length)
            {
                return null;
            }

            // Trial-decode to exclude trailing range-encoder bytes from the chunk size.
            outputMs.Position = 0;
            var consumed = FindConsumedBytes(outputMs, length);
            if (consumed > MAX_COMPRESSED_CHUNK_SIZE || consumed >= length)
            {
                return null;
            }
            outputMs.SetLength(consumed);
            outputMs.Position = 0;
            return outputMs;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // A failed trial must not carry dictionary/output state into the next block.
            ReleaseTrialBuffers();
            _trialDecoder = null;
            return null;
        }
    }

    private int FindConsumedBytes(PooledMemoryStream input, int uncompressedSize)
    {
        // Build 5-byte LZMA property header: [pb/lp/lc byte] [dictSize as LE int32]
        Span<byte> props = stackalloc byte[5];
        props[0] = _lzmaPropertiesByte;
        props[1] = (byte)_dictionarySize;
        props[2] = (byte)(_dictionarySize >> 8);
        props[3] = (byte)(_dictionarySize >> 16);
        props[4] = (byte)(_dictionarySize >> 24);

        // This decoder verifies our own output using trusted encoder properties.
        // An independent LZMA input limit must not disable LZMA2 compression.
        var decoder = _trialDecoder ??= new Decoder(enforceDictionarySizeLimit: false);
        decoder.SetDecoderProperties(props);
        var rangeDecoder = _trialRangeDecoder ??= new RangeCoder.Decoder();
        decoder.DecodeTrial(input, uncompressedSize, rangeDecoder);

        return (int)input.Position;
    }

    /// <summary>
    /// Writes a compressed LZMA2 chunk.
    /// Header: [control] [uncompSize_hi] [uncompSize_lo] [compSize_hi] [compSize_lo] [props?]
    /// </summary>
    private void WriteCompressedChunk(
        int uncompressedSize,
        PooledMemoryStream compressedData,
        int compressedSize
    )
    {
        var uncompSizeMinus1 = uncompressedSize - 1;
        var compSizeMinus1 = compressedSize - 1;

        // Each chunk is compressed independently with reset LZMA encoder state,
        // so we must use 0xE0 (full reset: dictionary + state + properties) every time.
        // The decoder uses outWindow.Total for literal context and posState;
        // 0xE0 triggers outWindow.Reset() which zeros Total, matching the encoder's
        // assumption that position starts at 0 for each chunk.
        var control = (byte)(0xE0 | ((uncompSizeMinus1 >> 16) & 0x1F));
        _isFirstChunk = false;

        _output.WriteByte(control);
        _output.WriteByte((byte)((uncompSizeMinus1 >> 8) & 0xFF));
        _output.WriteByte((byte)(uncompSizeMinus1 & 0xFF));
        _output.WriteByte((byte)((compSizeMinus1 >> 8) & 0xFF));
        _output.WriteByte((byte)(compSizeMinus1 & 0xFF));

        // 0xE0 (>= 0xC0) requires properties byte
        _output.WriteByte(_lzmaPropertiesByte);

        compressedData.WriteTo(_output);
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask WriteCompressedChunkAsync(
        int uncompressedSize,
        PooledMemoryStream compressedData,
        int compressedSize,
        CancellationToken cancellationToken = default
    )
    {
        var uncompSizeMinus1 = uncompressedSize - 1;
        var compSizeMinus1 = compressedSize - 1;
        var control = (byte)(0xE0 | ((uncompSizeMinus1 >> 16) & 0x1F));
        _isFirstChunk = false;

        var header = ArrayPool<byte>.Shared.Rent(6);
        try
        {
            header[0] = control;
            header[1] = (byte)((uncompSizeMinus1 >> 8) & 0xFF);
            header[2] = (byte)(uncompSizeMinus1 & 0xFF);
            header[3] = (byte)((compSizeMinus1 >> 8) & 0xFF);
            header[4] = (byte)(compSizeMinus1 & 0xFF);
            header[5] = _lzmaPropertiesByte;
            await _output.WriteAsync(header, 0, 6, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
        await compressedData.WriteToAsync(_output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes data as uncompressed LZMA2 sub-chunks (max 64KB each).
    /// Header: [control] [size_hi] [size_lo]
    /// </summary>
    private void WriteUncompressedChunks(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var chunkSize = Math.Min(data.Length - offset, MAX_UNCOMPRESSED_SUBCHUNK_SIZE);
            var sizeMinus1 = chunkSize - 1;

            byte control;
            if (_isFirstChunk)
            {
                // 0x01: uncompressed with dictionary reset
                control = 0x01;
                _isFirstChunk = false;
            }
            else
            {
                // 0x02: uncompressed without dictionary reset
                control = 0x02;
            }

            _output.WriteByte(control);
            _output.WriteByte((byte)((sizeMinus1 >> 8) & 0xFF));
            _output.WriteByte((byte)(sizeMinus1 & 0xFF));

            _output.Write(data.Slice(offset, chunkSize));
            offset += chunkSize;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask WriteUncompressedChunksAsync(
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default
    )
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var chunkSize = Math.Min(data.Length - offset, MAX_UNCOMPRESSED_SUBCHUNK_SIZE);
            var sizeMinus1 = chunkSize - 1;

            byte control;
            if (_isFirstChunk)
            {
                control = 0x01;
                _isFirstChunk = false;
            }
            else
            {
                control = 0x02;
            }

            var header = ArrayPool<byte>.Shared.Rent(3);
            try
            {
                header[0] = control;
                header[1] = (byte)((sizeMinus1 >> 8) & 0xFF);
                header[2] = (byte)(sizeMinus1 & 0xFF);
                await _output.WriteAsync(header, 0, 3, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(header);
            }

#if !LEGACY_DOTNET || NETSTANDARD2_1
            await _output
                .WriteAsync(data.Slice(offset, chunkSize), cancellationToken)
                .ConfigureAwait(false);
#else
            var chunk = ArrayPool<byte>.Shared.Rent(chunkSize);
            try
            {
                data.Slice(offset, chunkSize).CopyTo(chunk);
                await _output
                    .WriteAsync(chunk, 0, chunkSize, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }
#endif
            offset += chunkSize;
        }
    }

    /// <summary>
    /// Encodes a dictionary size into the 1-byte LZMA2 properties format.
    /// Reverse of the decoder formula: dictSize = (2 | (p and 1)) shl ((p shr 1) + 11)
    /// Finds the smallest p where the formula result >= target dictSize.
    /// </summary>
    internal static byte EncodeDictionarySize(int dictSize)
    {
        // Special case: very small dictionary sizes
        if (dictSize <= (2 << 11))
        {
            return 0;
        }

        for (byte p = 0; p < 40; p++)
        {
            var shift = (p >> 1) + 11;
            if (shift >= 31)
            {
                return p;
            }

            var size = (2 | (p & 1)) << shift;
            if (size >= dictSize)
            {
                return p;
            }
        }

        return 40;
    }
}
