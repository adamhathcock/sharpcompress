using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.LZMA;

internal class Bcj2DecoderStream : DecoderStream2, IFaultableStream
{
    private const int K_NUM_TOP_BITS = 24;
    private const uint K_TOP_VALUE = (1 << K_NUM_TOP_BITS);

    private class RangeDecoder
    {
        internal readonly Stream _mStream;
        internal uint _range;
        internal uint _code;

        public RangeDecoder(Stream stream)
        {
            _mStream = stream;
            _range = 0xFFFFFFFF;
            for (var i = 0; i < 5; i++)
            {
                _code = (_code << 8) | ReadByte();
            }
        }

        public byte ReadByte()
        {
            var bt = _mStream.ReadByte();
            if (bt < 0)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }

            return (byte)bt;
        }

        public void Dispose() => _mStream.Dispose();
    }

    private class StatusDecoder
    {
        private const int NUM_MOVE_BITS = 5;

        private const int K_NUM_BIT_MODEL_TOTAL_BITS = 11;
        private const uint K_BIT_MODEL_TOTAL = 1u << K_NUM_BIT_MODEL_TOTAL_BITS;

        private uint _prob;

        public StatusDecoder() => _prob = K_BIT_MODEL_TOTAL / 2;

        public uint Decode(RangeDecoder decoder)
        {
            var newBound = (decoder._range >> K_NUM_BIT_MODEL_TOTAL_BITS) * _prob;
            if (decoder._code < newBound)
            {
                decoder._range = newBound;
                _prob += (K_BIT_MODEL_TOTAL - _prob) >> NUM_MOVE_BITS;
                if (decoder._range < K_TOP_VALUE)
                {
                    decoder._code = (decoder._code << 8) | decoder.ReadByte();
                    decoder._range <<= 8;
                }
                return 0;
            }
            decoder._range -= newBound;
            decoder._code -= newBound;
            _prob -= _prob >> NUM_MOVE_BITS;
            if (decoder._range < K_TOP_VALUE)
            {
                decoder._code = (decoder._code << 8) | decoder.ReadByte();
                decoder._range <<= 8;
            }
            return 1;
        }
    }

    private readonly Stream _mMainStream;
    private readonly Stream _mCallStream;
    private readonly Stream _mJumpStream;
    private readonly RangeDecoder _mRangeDecoder;
    private readonly StatusDecoder[] _mStatusDecoder;
    private long _mWritten;
    private byte _previous;
    private int _pendingBranch = -1;
    private uint _address;
    private int _addressBytes;
    private bool _mFinished;
    private bool _isDisposed;
    private bool _faulted;

    // A failure in any input leaves the others out of step, so the folder cannot resume.
    bool IFaultableStream.IsFaulted => _faulted;

    public Bcj2DecoderStream(Stream[] streams)
    {
        if (streams.Length != 4)
        {
            throw new NotSupportedException();
        }

        _mMainStream = streams[0];
        _mCallStream = streams[1];
        _mJumpStream = streams[2];
        _mRangeDecoder = new RangeDecoder(streams[3]);

        _mStatusDecoder = new StatusDecoder[256 + 2];
        for (var i = 0; i < _mStatusDecoder.Length; i++)
        {
            _mStatusDecoder[i] = new StatusDecoder();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        base.Dispose(disposing);
        _mMainStream.Dispose();
        _mCallStream.Dispose();
        _mJumpStream.Dispose();
    }

    private static bool IsJcc(byte b0, byte b1) => b0 == 0x0F && (b1 & 0xF0) == 0x80;

    private static bool IsJ(byte b0, byte b1) => (b1 & 0xFE) == 0xE8 || IsJcc(b0, b1);

    private static int GetIndex(byte b0, byte b1)
    {
        if (b1 == 0xE8)
        {
            return b0;
        }
        if (b1 == 0xE9)
        {
            return 256;
        }
        return 257;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadCore(buffer.AsSpan(offset, count));

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer) => ReadCore(buffer);
#endif

    private int ReadCore(Span<byte> buffer)
    {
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
        if (buffer.IsEmpty || _mFinished)
        {
            return 0;
        }

        var written = 0;
        while (written < buffer.Length)
        {
#if !LEGACY_DOTNET
            if (buffer.Length - written >= 80 && _pendingBranch < 0 && _addressBytes == 0)
            {
                written += ReadBulk(buffer.Slice(written));
                if (_mFinished)
                {
                    break;
                }
            }
#endif
            if (written == buffer.Length)
            {
                break;
            }
            var value = DecodeByte();
            if (value < 0)
            {
                break;
            }
            buffer[written++] = (byte)value;
        }
        return written;
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Bcj2DecoderStream uses complex state machine with multiple streams
        return Task.FromResult(Read(buffer, offset, count));
    }

    public override int ReadByte()
    {
        try
        {
            return DecodeByte();
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    private int DecodeByte()
    {
        if (_mFinished)
        {
            return -1;
        }

        // Defer the side streams until the caller requests the byte after the opcode.
        if (_pendingBranch >= 0)
        {
            var index = _pendingBranch;
            _pendingBranch = -1;
            if (_mStatusDecoder[index].Decode(_mRangeDecoder) != 0)
            {
                _address = ReadAddress(index);
                _addressBytes = 4;
            }
        }
        if (_addressBytes > 0)
        {
            _previous = (byte)_address;
            _address >>= 8;
            _addressBytes--;
            _mWritten++;
            return _previous;
        }
        var value = _mMainStream.ReadByte();
        if (value < 0)
        {
            _mFinished = true;
            return -1;
        }
        if (IsJ(_previous, (byte)value))
        {
            _pendingBranch = GetIndex(_previous, (byte)value);
        }
        _previous = (byte)value;
        _mWritten++;
        return value;
    }

    private uint ReadAddress(int index)
    {
        var stream = index < 256 ? _mCallStream : _mJumpStream;
        uint source = 0;
        for (var i = 0; i < 4; i++)
        {
            var value = stream.ReadByte();
            if (value < 0)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }
            source = (source << 8) | (uint)value;
        }
        return source - (uint)(_mWritten + 4);
    }

#if !LEGACY_DOTNET
    private int ReadBulk(Span<byte> output)
    {
        Span<byte> scratch = stackalloc byte[512];
        var written = 0;
        // Each main byte expands to at most five bytes. Bound the read so even
        // an all-branch input never consumes bytes needed by the next request.
        while (output.Length - written >= 80)
        {
            var count = Math.Min(scratch.Length, (output.Length - written) / 5);
            var read = _mMainStream.Read(scratch.Slice(0, count));
            if (read == 0)
            {
                _mFinished = true;
                break;
            }
            var input = scratch.Slice(0, read);
            while (!input.IsEmpty)
            {
                if (!IsJ(_previous, input[0]))
                {
                    // Include the 0F prefix in the literal run. The next byte
                    // may be a conditional jump, even across a refill.
                    var next = input.IndexOfAny((byte)0xe8, (byte)0xe9, (byte)0x0f);
                    if (next < 0)
                    {
                        next = input.Length;
                    }
                    else if (input[next] == 0x0f)
                    {
                        next++;
                    }
                    input.Slice(0, next).CopyTo(output.Slice(written));
                    _previous = input[next - 1];
                    input = input.Slice(next);
                    written += next;
                    _mWritten += next;
                    continue;
                }
                var index = GetIndex(_previous, input[0]);
                _previous = output[written++] = input[0];
                input = input.Slice(1);
                _mWritten++;
                if (_mStatusDecoder[index].Decode(_mRangeDecoder) != 0)
                {
                    var address = ReadAddress(index);
                    BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(written), address);
                    _previous = (byte)(address >> 24);
                    written += 4;
                    _mWritten += 4;
                }
            }
        }
        return written;
    }
#endif
}
