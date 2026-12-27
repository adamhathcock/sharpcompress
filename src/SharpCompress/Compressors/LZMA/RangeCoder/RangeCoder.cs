#nullable disable

using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using SharpCompress.Common;

namespace SharpCompress.Compressors.LZMA.RangeCoder;

internal partial class Encoder
{
    public const uint K_TOP_VALUE = (1 << 24);

    private Stream _stream;

    public ulong _low;
    public uint _range;
    private uint _cacheSize;
    private byte _cache;

    public void SetStream(Stream stream) => _stream = stream;

    public void ReleaseStream()
    {
        _stream = null;
        _asyncOutputCount = 0;
        if (_asyncOutputBuffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_asyncOutputBuffer, clearArray: true);
            _asyncOutputBuffer = null;
        }
    }

    public void Init()
    {
        //StartPosition = Stream.Position;

        _low = 0;
        _range = 0xFFFFFFFF;
        _cacheSize = 1;
        _cache = 0;
        _asyncOutputCount = 0;
    }

    internal long FinalRangeFlushBytes { get; private set; }

    public void FlushData()
    {
        const int shifts = 5;
        // Each shift adds one pending byte; anything no longer pending was emitted.
        // The flush can also release a run of previously delayed carry bytes.
        var pending = (long)_cacheSize + shifts;
        for (var i = 0; i < shifts; i++)
        {
            ShiftLow();
        }
        FinalRangeFlushBytes = pending - _cacheSize;
    }

    public void FlushStream() => _stream.Flush();

    public void CloseStream() => _stream.Dispose();

    public void ShiftLow()
    {
        if (_asyncOutputCount != 0)
        {
            _stream.Write(_asyncOutputBuffer, 0, _asyncOutputCount);
            _asyncOutputCount = 0;
        }

        if ((uint)_low < 0xFF000000 || (uint)(_low >> 32) == 1)
        {
            var temp = _cache;
            do
            {
                _stream.WriteByte((byte)(temp + (_low >> 32)));
                temp = 0xFF;
            } while (--_cacheSize != 0);
            _cache = (byte)(((uint)_low) >> 24);
        }
        _cacheSize++;
        _low = ((uint)_low) << 8;
    }

    public void EncodeDirectBits(uint v, int numTotalBits)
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
                ShiftLow();
            }
        }
    }

    public long GetProcessedSizeAdd() => -1;
}

internal partial class Decoder
{
    public const uint K_TOP_VALUE = (1 << 24);
    public uint _range;
    public uint _code;

    public Stream _stream;
    public long _total;
    private byte[] _singleByteBuffer;

    // Upper bound (in terms of _total) on the compressed bytes this decoder may consume. -1 means
    // unbounded. This matters for formats like LZMA2 where multiple independent chunks share one
    // underlying stream: chunk headers are read directly from that stream between decode
    // sessions, so the decoder must not read past the end of the current chunk's compressed
    // data, or it would desynchronize the stream position for the next chunk header read.
    // A valid LZMA or PPMd payload contains every byte its range decoder consumes, so a decoder
    // that needs a byte beyond this bound or beyond the end of the stream is decoding corrupt or
    // truncated input (7-Zip and liblzma reject it). It must throw, never invent input: earlier
    // versions turned the end of input into 0xFF bytes, which let a few bytes of truncated raw
    // LZMA with an unknown size decode to unbounded output. Set by Init/InitAsync.
    private long _fastLimit = -1;

    // LZMA2 reports a short chunk payload as corrupt data (see InitLzma2ChunkAsync); raw LZMA and
    // PPMd report the end of their input as an incomplete archive. Set before Init by LZMA2.
    internal bool EndOfInputIsDataError { get; set; }

    private Exception CreateEndOfInputException() =>
        EndOfInputIsDataError
            ? new DataErrorException()
            : new IncompleteArchiveException("Unexpected end of stream.");

    private void ResetInput(Stream stream, long inputSize)
    {
        _stream = stream;
        // Capture the remaining 7z pack size before initialization. Padding is legal,
        // so this bounds reads without changing LzmaStream's exact size validation.
        _fastLimit =
            inputSize < 0 && stream is SharpCompress.IO.BufferedSubStream packed
                ? packed.Length
                : inputSize;
        if (_fastLimit is >= 0 and < 5)
        {
            throw CreateEndOfInputException();
        }
        _total = 0;
#if !LEGACY_DOTNET
        _fastBufferPos = 0;
        _fastBufferLen = 0;
#endif
        _code = 0;
        _range = 0xFFFFFFFF;
    }

    public void Init(Stream stream, long inputSize = -1)
    {
        ResetInput(stream, inputSize);
        for (var i = 0; i < 5; i++)
        {
            _code = (_code << 8) | ReadInputByte();
        }
        _total = 5;
    }

    // Reads one compressed byte for the scalar decode paths (Stream.ReadByte returns -1 at EOF,
    // which must not be truncated to a 0xFF input byte).
    private byte ReadInputByte()
    {
        if (_fastLimit >= 0 && _total >= _fastLimit)
        {
            throw CreateEndOfInputException();
        }
        var value = _stream.ReadByte();
        if (value < 0)
        {
            throw CreateEndOfInputException();
        }
        return (byte)value;
    }

    public void ReleaseStream(bool keepFastBuffer = false)
    {
#if !LEGACY_DOTNET
        if (!keepFastBuffer)
        {
            ReleaseFastBuffer();
        }
#endif
        _stream = null;
    }

#if !LEGACY_DOTNET
    // Shared by the fast decoder and bounded async range reads. Bulk refills avoid a stream
    // call per compressed byte, while _total tracks bytes consumed rather than bytes prefetched.
    private const int FastBufferSize = 1 << 16;
    private byte[] _fastBuffer;
    private int _fastBufferPos;
    private int _fastBufferLen;

    // The fast decode loop (LzmaDecoder.Fast.cs) pins this array and keeps its own local
    // copies of position/length/consumed-byte-count for the duration of a decode call, only
    // syncing back through these accessors when the local buffer is exhausted (rare) or when
    // the decode call ends. This avoids reloading these fields from this object on every bit.
    internal byte[] FastBufferArray => _fastBuffer ??= ArrayPool<byte>.Shared.Rent(FastBufferSize);

    internal int FastBufferPos
    {
        get => _fastBufferPos;
        set => _fastBufferPos = value;
    }

    internal int FastBufferLen => _fastBufferLen;

    internal void AddTotal(long consumed) => _total += consumed;

    internal void RefillFast() => FillFastBuffer();

    private void FillFastBuffer()
    {
        _fastBuffer ??= ArrayPool<byte>.Shared.Rent(FastBufferSize);
        var requestSize = _fastBuffer.Length;
        if (_fastLimit >= 0)
        {
            var remaining = _fastLimit - _total;
            if (remaining <= 0)
            {
                // Never consume the next LZMA2 chunk header or bytes after a bounded stream.
                throw CreateEndOfInputException();
            }
            requestSize = (int)Math.Min(requestSize, remaining);
        }
        else
        {
            // No known limit and the underlying stream cannot report a bounded Length (e.g. a
            // shared, forward-only stream such as a streaming Zip reader). Reading ahead here
            // could consume bytes that belong to whatever comes after this logical LZMA stream
            // (the next Zip entry's header, etc.) with no way to give them back. Fall back to
            // requesting exactly one byte at a time so we never consume more than the decoder
            // actually needs, matching the legacy per-byte ReadByte() behavior.
            requestSize = 1;
        }
        if (_stream is null)
        {
            // Asynchronously buffered input is exhausted and cannot be refilled synchronously.
            throw CreateEndOfInputException();
        }
        var read = _stream.Read(_fastBuffer, 0, requestSize);
        if (read <= 0)
        {
            throw CreateEndOfInputException();
        }
        _fastBufferPos = 0;
        _fastBufferLen = read;
    }

    private void ReleaseFastBuffer()
    {
        if (_fastBuffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_fastBuffer);
            _fastBuffer = null;
        }
        _fastBufferPos = 0;
        _fastBufferLen = 0;
    }
#endif

    public void Normalize()
    {
        while (_range < K_TOP_VALUE)
        {
            _code = (_code << 8) | ReadInputByte();
            _range <<= 8;
            _total++;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Normalize2()
    {
        if (_range < K_TOP_VALUE)
        {
            _code = (_code << 8) | ReadInputByte();
            _range <<= 8;
            _total++;
        }
    }

    public uint GetThreshold(uint total) => _code / (_range /= total);

    public void Decode(uint start, uint size)
    {
        _code -= start * _range;
        _range *= size;
        Normalize();
    }

    public uint DecodeDirectBits(int numTotalBits)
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
                code = (code << 8) | ReadInputByte();
                range <<= 8;
                _total++;
            }
        }
        _range = range;
        _code = code;
        return result;
    }

    public uint DecodeBit(uint size0, int numTotalBits)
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
        Normalize();
        return symbol;
    }

    public bool IsFinished => _code == 0;
}
