using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA;

public partial class LzmaStream : Stream, IStreamStack, IAsyncDisposable, IFaultableStream
{
    // A failed block may have advanced the range decoder without delivering its output.
    private bool _faulted;
    bool IFaultableStream.IsFaulted => _faulted;

    private readonly Stream? _inputStream;
    private readonly long _inputSize;
    private readonly long _outputSize;
    private readonly bool _leaveOpen;

    private readonly int _dictionarySize;
    private readonly OutWindow _outWindow;
    private RangeCoder.Decoder? _rangeDecoder;
    private Decoder? _decoder;

    private long _position;
    private bool _endReached;
    private long _availableBytes;
    private long _rangeDecoderLimit;
    private long _inputPosition;

    // LZMA2
    private readonly bool _isLzma2;
    private bool _uncompressedChunk;
    private bool _needDictReset = true;
    private bool _needProps = true;
#if !LEGACY_DOTNET
    private bool _bufferedAsyncInputReady;
#endif

    private readonly Encoder? _encoder;
    private byte[]? _asyncHeaderBuffer;
    private bool _isDisposed;
    private ReadMode _readMode;

    private enum ReadMode
    {
        None,
        Synchronous,
        Asynchronous,
    }

    private LzmaStream(
        byte[] properties,
        Stream inputStream,
        long inputSize,
        long outputSize,
        bool isLzma2,
        bool leaveOpen = false,
        OutWindow? reusableWindow = null
    )
    {
        _inputStream = inputStream;
        _inputSize = inputSize;
        _outputSize = outputSize;
        _isLzma2 = isLzma2;
        _leaveOpen = leaveOpen;
        _outWindow = reusableWindow ?? new OutWindow();
        if (!isLzma2)
        {
            _dictionarySize = BinaryPrimitives.ReadInt32LittleEndian(properties.AsSpan(1));
            DictionarySizeLimits.Validate(_dictionarySize, DictionarySizeLimits.Lzma, "LZMA");
            _decoder = new Decoder();
            _decoder.SetDecoderProperties(properties);
            Properties = properties;

            _availableBytes = outputSize < 0 ? long.MaxValue : outputSize;
            _rangeDecoderLimit = inputSize;
            // Validate decoder properties before acquiring the dictionary buffer.
            _outWindow.Create(_dictionarySize);
        }
        else
        {
            _dictionarySize = GetLzma2DictionarySize(properties[0]);

            Properties = new byte[1];
            _availableBytes = 0;
            // Keep the declared window for ring positions and match distances, but limit storage
            // as history grows. A small stream need not fill its declared window.
            _outWindow.Create(_dictionarySize, DictionarySizeLimits.Lzma2);
        }
    }

    internal static LzmaStream CreateLzma2WithWindow(
        byte[] properties,
        Stream inputStream,
        long outputSize,
        OutWindow reusableWindow
    ) =>
        new(properties, inputStream, -1, outputSize, isLzma2: true, reusableWindow: reusableWindow);

    // Only the empty window object is reused. Disposal has already returned its dictionary.
    internal OutWindow? ReusableLzma2Window => _isDisposed && _isLzma2 ? _outWindow : null;

    internal static int GetLzma2DictionarySize(byte property)
    {
        if (property > 40)
        {
            throw new InvalidParamException();
        }
        // Properties 38-40 declare valid windows beyond Int32. Property 37 (1.5 GiB)
        // is the largest representable LZMA2 window. OutWindow also enforces the
        // configured history limit, and the decoder rejects matches beyond this window.
        property = Math.Min(property, (byte)37);
        return (2 | (property & 1)) << ((property >> 1) + 11);
    }

    public static LzmaStream Create(
        byte[] properties,
        Stream inputStream,
        bool leaveOpen = false
    ) => Create(properties, inputStream, -1, -1, null, properties.Length < 5, leaveOpen);

    public static LzmaStream Create(
        byte[] properties,
        Stream inputStream,
        long inputSize,
        bool leaveOpen = false
    ) => Create(properties, inputStream, inputSize, -1, null, properties.Length < 5, leaveOpen);

    public static LzmaStream Create(
        byte[] properties,
        Stream inputStream,
        long inputSize,
        long outputSize,
        bool leaveOpen = false
    ) =>
        Create(
            properties,
            inputStream,
            inputSize,
            outputSize,
            null,
            properties.Length < 5,
            leaveOpen
        );

    public static LzmaStream Create(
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
                    lzma._outWindow.Train(presetDictionary);
                }

                var rangeDecoder = lzma._rangeDecoder = new RangeCoder.Decoder();
                // Bound the range decoder to the known compressed size (when available) so it
                // never reads past this entry's data even on unbounded/shared streams. When the
                // size is unknown (e.g. Zip data-descriptor entries), RangeCoder.Decoder falls back
                // to conservative per-byte reads on streams that cannot report a safe Length.
                rangeDecoder.Init(inputStream, lzma._rangeDecoderLimit);
            }
            else
            {
                if (presetDictionary != null)
                {
                    lzma._outWindow.Train(presetDictionary);
                    lzma._needDictReset = false;
                }
            }
            return lzma;
        }
        catch
        {
            lzma.ReleaseBuffers();
            throw;
        }
    }

    private LzmaStream(LzmaEncoderProperties properties, bool isLzma2, Encoder encoder)
    {
        _outWindow = new OutWindow();
        _isLzma2 = isLzma2;
        _availableBytes = 0;
        _endReached = true;

        if (isLzma2)
        {
            throw new NotImplementedException();
        }

        _encoder = encoder;
        _encoder.SetCoderProperties(properties.PropIDs, properties.Properties);
        var prop = new byte[5];
        _encoder.WriteCoderProperties(prop);
        Properties = prop;
    }

    public static LzmaStream Create(
        LzmaEncoderProperties properties,
        bool isLzma2,
        Stream outputStream
    ) => Create(properties, isLzma2, null, outputStream);

    public static LzmaStream Create(
        LzmaEncoderProperties properties,
        bool isLzma2,
        Stream? presetDictionary,
        Stream outputStream
    ) => Create(properties, isLzma2, presetDictionary, outputStream, new Encoder());

    // Disposal returns the encoder's pooled buffers, after which the caller can reuse it.
    internal static LzmaStream Create(
        LzmaEncoderProperties properties,
        bool isLzma2,
        Stream? presetDictionary,
        Stream outputStream,
        Encoder encoder
    )
    {
        var lzma = new LzmaStream(properties, isLzma2, encoder);
        try
        {
            lzma._encoder!.SetStreams(null, outputStream, -1, -1);

            if (presetDictionary != null)
            {
                lzma._encoder.Train(presetDictionary);
            }
            return lzma;
        }
        catch
        {
            lzma.ReleaseBuffers();
            throw;
        }
    }

    public override bool CanRead => !_isDisposed && _encoder == null;

    public override bool CanSeek => false;

    public override bool CanWrite => !_isDisposed && _encoder != null;

    public override void Flush() { }

    Stream IStreamStack.BaseStream() => _inputStream!;

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        try
        {
            if (disposing && _encoder != null)
            {
                _position = _encoder.Code(null, true);
            }
        }
        finally
        {
            if (disposing)
            {
                try
                {
                    ReleaseBuffers();
                }
                finally
                {
                    if (!_leaveOpen)
                    {
                        _inputStream?.Dispose();
                    }
                }
            }
            base.Dispose(disposing);
        }
    }

    private void ReleaseBuffers()
    {
        try
        {
            try
            {
                _encoder?.Dispose();
            }
            finally
            {
                _decoder?.Dispose();
            }
        }
        finally
        {
            try
            {
                _outWindow.Dispose();
            }
            finally
            {
                // Partial reads and failed decodes may not reach the normal
                // end-of-chunk path that returns the range decoder's fast buffer.
                _rangeDecoder?.ReleaseStream();
                ReturnAsyncHeaderBuffer();
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(LzmaStream));
        }
    }

    private byte[] GetAsyncHeaderBuffer() => _asyncHeaderBuffer ??= ArrayPool<byte>.Shared.Rent(6);

    private void ReturnAsyncHeaderBuffer()
    {
        if (_asyncHeaderBuffer is null)
        {
            return;
        }

        ArrayPool<byte>.Shared.Return(_asyncHeaderBuffer);
        _asyncHeaderBuffer = null;
    }

    public override long Length => _position + _availableBytes;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        return ReadCore(buffer.AsSpan(offset, count));
    }

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();
        return ReadCore(buffer);
    }
#endif

    private int ReadCore(Span<byte> buffer)
    {
        if (!buffer.IsEmpty)
        {
            EnsureReadMode(ReadMode.Synchronous);
        }

        try
        {
            return Decode(buffer);
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    private int Decode(Span<byte> buffer)
    {
        var count = buffer.Length;
        if (_endReached)
        {
            return 0;
        }

        var total = 0;
        while (total < count)
        {
            if (_availableBytes == 0)
            {
                if (_isLzma2)
                {
                    DecodeChunkHeader();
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

            _outWindow.SetLimit(toProcess);
            if (_uncompressedChunk)
            {
                _inputPosition += _outWindow.CopyStream(_inputStream, toProcess);
            }
            else if (_decoder!.Code(_dictionarySize, _outWindow, _rangeDecoder!))
            {
                HandleEndMarker();
            }

            var read = _outWindow.Read(buffer.Slice(total, toProcess));
            // Unknown-size raw LZMA can end without output; otherwise no progress is corruption.
            if (read == 0 && _availableBytes > 0)
            {
                throw new DataErrorException();
            }
            total += read;
            _position += read;
            _availableBytes -= read;

            if (_availableBytes == 0 && !_uncompressedChunk)
            {
                var rangeDecoder = _rangeDecoder!;
                if (_isLzma2 && _decoder!.HasEndMarker)
                {
                    throw new DataErrorException();
                }

                // Check range corruption scenario
                if (
                    !rangeDecoder.IsFinished
                    || (_rangeDecoderLimit >= 0 && rangeDecoder._total != _rangeDecoderLimit)
                )
                {
                    // Stream might have End Of Stream marker
                    _outWindow.SetLimit(toProcess + 1);
                    if (!_decoder!.Code(_dictionarySize, _outWindow, rangeDecoder))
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

    public override int ReadByte()
    {
        ThrowIfDisposed();
        EnsureReadMode(ReadMode.Synchronous);

        try
        {
            return ReadByteCore();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    private int ReadByteCore()
    {
        if (_endReached)
        {
            return -1;
        }

        if (_availableBytes == 0)
        {
            if (_isLzma2)
            {
                DecodeChunkHeader();
            }
            else
            {
                _endReached = true;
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

            return -1;
        }

        _outWindow.SetLimit(1);
        if (_uncompressedChunk)
        {
            _inputPosition += _outWindow.CopyStream(_inputStream, 1);
        }
        else if (_decoder!.Code(_dictionarySize, _outWindow, _rangeDecoder!))
        {
            HandleEndMarker();
        }

        var value = _outWindow.ReadByte();
        _position++;
        _availableBytes--;

        if (_availableBytes == 0 && !_uncompressedChunk)
        {
            var rangeDecoder = _rangeDecoder!;
            if (_isLzma2 && _decoder!.HasEndMarker)
            {
                throw new DataErrorException();
            }

            // Check range corruption scenario
            if (
                !rangeDecoder.IsFinished
                || (_rangeDecoderLimit >= 0 && rangeDecoder._total != _rangeDecoderLimit)
            )
            {
                // Stream might have End Of Stream marker
                _outWindow.SetLimit(2);
                if (!_decoder!.Code(_dictionarySize, _outWindow, rangeDecoder))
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

        return value;
    }

    private void EnsureReadMode(ReadMode readMode)
    {
        if (_faulted)
        {
            // Preserve the LZMA2 retry error without entering an incomplete chunk.
            if (_isLzma2)
            {
                throw new DataErrorException();
            }
            throw new InvalidOperationException(
                "The LZMA decoder cannot resume after a failed read."
            );
        }
        if (_readMode == ReadMode.None)
        {
            _readMode = readMode;
            return;
        }

        if (_readMode != readMode)
        {
            throw new InvalidOperationException(
                "A LzmaStream cannot mix synchronous and asynchronous reads."
            );
        }
    }

    private int ReadChunkHeaderByte()
    {
        var value = _inputStream!.ReadByte();
        // EOF is not an LZMA2 end marker and must never enter chunk-size arithmetic.
        if (value < 0)
        {
            throw new DataErrorException();
        }
        _inputPosition++;
        return value;
    }

    private void SetChunkProperties(byte properties)
    {
        // A properties byte encodes (pb * 5 + lp) * 9 + lc with pb <= 4; a larger value is
        // corrupt stream data, not an invalid caller argument. LZMA2 also limits lc + lp to 4
        // (as 7-Zip and liblzma do), which bounds the literal probability tables.
        var lc = properties % 9;
        var lp = properties / 9 % 5;
        if (properties >= 9 * 5 * 5 || lc + lp > 4)
        {
            throw new DataErrorException();
        }
        Properties[0] = properties;

        // Properties initialization resets every probability and match-state field.
        _decoder ??= new Decoder();
        _decoder.SetDecoderProperties(Properties);
    }

    private void DecodeChunkHeader()
    {
        var control = ReadChunkHeaderByte();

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
            _availableBytes += (ReadChunkHeaderByte() << 8) + ReadChunkHeaderByte() + 1;

            _rangeDecoderLimit = (ReadChunkHeaderByte() << 8) + ReadChunkHeaderByte() + 1;

            if (control >= 0xC0)
            {
                _needProps = false;
                SetChunkProperties((byte)ReadChunkHeaderByte());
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

            // LZMA2 chunks share one underlying stream with the raw chunk-header bytes read
            // above/below, so the range decoder must never read past this chunk's compressed
            // size, or it would desynchronize the stream position for the next chunk header.
            // A chunk that needs more input than it declares is corrupt (as in the async path).
            rangeDecoder.EndOfInputIsDataError = true;
            rangeDecoder.Init(_inputStream, _rangeDecoderLimit);
        }
        else if (control > 0x02)
        {
            throw new DataErrorException();
        }
        else
        {
            _uncompressedChunk = true;
            _availableBytes = (ReadChunkHeaderByte() << 8) + ReadChunkHeaderByte() + 1;
        }
    }

    private void HandleEndMarker()
    {
        if (_isLzma2)
        {
            throw new DataErrorException();
        }

        if (_outputSize < 0)
        {
            _availableBytes = _outWindow.AvailableBytes;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        if (_encoder != null)
        {
            using var input = _encoder.BorrowInput(buffer, offset, count);
            _position = _encoder.Code(input.Stream, false);
        }
    }

    public byte[] Properties { get; } = new byte[5];

    internal long CompressedBytesRead => _inputPosition;
}
