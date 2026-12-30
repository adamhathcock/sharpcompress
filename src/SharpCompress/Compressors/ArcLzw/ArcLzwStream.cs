using System;
using System.Collections.Generic;
using System.IO;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.ArcLzw;

public partial class ArcLzwStream : Stream
{
    private readonly Stream _stream;
    private readonly bool _useCrunched;
    private readonly int _compressedSize;
    private PooledMemoryStream? _input;
    private Decoder? _decoder;
    private bool _finished;
    private int _remaining;
    private byte _last;

    private const int CRUNCH_BITS = 12;
    private const int SQUASH_BITS = 13;
    private const int INIT_BITS = 9;
    private const ushort FIRST = 257;
    private const ushort CLEAR = 256;

    public ArcLzwStream(Stream stream, int compressedSize, bool useCrunched = true)
    {
        if (compressedSize < 0)
        {
            throw new InvalidFormatException("ARC: invalid compressed size.");
        }
        _stream = stream;
        _useCrunched = useCrunched;
        _compressedSize = compressedSize;
    }

    // The public helper returns the LZW bytes before the optional RLE pass.
    public List<byte> Decompress(byte[] input, bool useCrunched)
    {
        if (useCrunched)
        {
            ValidateHeader(input.Length == 0 ? -1 : input[0]);
        }
        var decoder = new Decoder(new BitReader(input, useCrunched ? 1 : 0), useCrunched);
        var result = new List<byte>();
        int value;
        while ((value = decoder.NextByte()) >= 0)
        {
            result.Add((byte)value);
        }
        return result;
    }

    private static void ValidateHeader(int bits)
    {
        if (bits < 0)
        {
            throw new InvalidFormatException("ArcLzwStream: compressed data is empty");
        }
        if (bits != CRUNCH_BITS)
        {
            throw new InvalidFormatException($"File packed with {bits}, expected {CRUNCH_BITS}.");
        }
    }

    private sealed class Decoder(BitReader reader, bool crunched)
    {
        private readonly ushort[] prefix = new ushort[1 << (crunched ? CRUNCH_BITS : SQUASH_BITS)];
        private readonly byte[] suffix = new byte[1 << (crunched ? CRUNCH_BITS : SQUASH_BITS)];
        private readonly Stack<byte> stack = new();
        private int oldCode = -1;
        private byte first;
        private int width = INIT_BITS;
        private int free = FIRST;

        private byte StartDictionary(int literal)
        {
            if (literal >= CLEAR)
            {
                throw new InvalidFormatException("ArcLzwStream: expected initial literal");
            }
            oldCode = literal;
            return first = (byte)literal;
        }

        public int NextByte()
        {
            if (stack.Count != 0)
            {
                return stack.Pop();
            }
            if (free >= (1 << width) && width < CRUNCH_BITS)
            {
                width++;
            }
            if (reader.ReadBits(width) is not int code)
            {
                return -1;
            }
            if (oldCode < 0)
            {
                return StartDictionary(code);
            }
            if (code == CLEAR)
            {
                width = INIT_BITS;
                free = FIRST;
                if (reader.ReadBits(width) is not int next)
                {
                    return -1;
                }
                return StartDictionary(next);
            }
            var incoming = code;
            // Only the entry being defined can be referenced before it exists (KwKwK).
            // After CLEAR this also prevents access to stale prefix links.
            if (code > free)
            {
                throw new InvalidFormatException("ArcLzwStream: undefined dictionary code");
            }
            if (code == free)
            {
                stack.Push(first);
                code = oldCode;
            }
            while (code >= 256)
            {
                // A valid prefix chain cannot visit more nodes than the dictionary.
                if (code >= suffix.Length || stack.Count >= suffix.Length)
                {
                    throw new InvalidFormatException("ArcLzwStream: code out of range");
                }
                stack.Push(suffix[code]);
                code = prefix[code];
            }
            first = (byte)code;
            if (free < prefix.Length)
            {
                prefix[free] = (ushort)oldCode;
                suffix[free++] = first;
            }
            oldCode = incoming;
            return first;
        }
    }

    private int ReadDecoded(Span<byte> output)
    {
        try
        {
            return DecodeInto(output);
        }
        catch
        {
            ReleaseInput();
            throw;
        }
    }

    private int DecodeInto(Span<byte> output)
    {
        var written = 0;
        while (written < output.Length)
        {
            if (_remaining > 0)
            {
                var length = Math.Min(_remaining, output.Length - written);
                output.Slice(written, length).Fill(_last);
                _remaining -= length;
                written += length;
                continue;
            }
            var value = _decoder!.NextByte();
            if (value < 0)
            {
                ReleaseInput();
                break;
            }
            if (_useCrunched && value == 0x90)
            {
                var count = _decoder.NextByte();
                if (count < 0)
                {
                    ReleaseInput();
                    break;
                }
                if (count == 0)
                {
                    output[written++] = 0x90;
                }
                else
                {
                    // The literal preceding the run has already been emitted.
                    _remaining = count - 1;
                }
            }
            else
            {
                output[written++] = _last = (byte)value;
            }
        }
        return written;
    }

    private void ReleaseInput()
    {
        _finished = true;
        _decoder = null;
        _input?.Dispose();
        _input = null;
    }

    private byte[]? _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _stream.Position;
        set => throw new NotSupportedException();
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseInput();
        }
        base.Dispose(disposing);
    }
}
