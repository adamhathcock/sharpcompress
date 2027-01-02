using System;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Lzx;

/// <summary>
/// Reads the bits of one frame. They are stored in 16-bit little-endian words, highest bit first.
/// </summary>
internal sealed class LzxBitReader
{
    private byte[] _data = [];
    private int _length;

    // The next word to load. It moves past the end of the data, where the bits are zero.
    private int _position;

    // The loaded bits start at the highest one.
    private uint _bits;
    private int _bitCount;

    internal void Reset(byte[] data, int length)
    {
        _data = data;
        _length = length;
        _position = 0;
        _bits = 0;
        _bitCount = 0;
    }

    /// <summary>
    /// More bits were used than there are. Looking ahead with <see cref="Peek16"/> is fine.
    /// </summary>
    internal bool IsOverrun => _position - _bitCount / 8 > _length + (_length & 1);

    internal uint Peek16()
    {
        if (_bitCount < 16)
        {
            uint word = 0;
            if (_position < _length)
            {
                word = _data[_position];
                if (_position + 1 < _length)
                {
                    word |= (uint)_data[_position + 1] << 8;
                }
            }
            _position += 2;
            _bits |= word << (16 - _bitCount);
            _bitCount += 16;
        }
        return _bits >> 16;
    }

    /// <summary>
    /// Moves on by up to 16 bits that were peeked before.
    /// </summary>
    internal void Skip(int count)
    {
        _bits <<= count;
        _bitCount -= count;
    }

    internal int Read(int count)
    {
        if (count > 16)
        {
            var high = Read(count - 16);
            return (high << 16) | Read(16);
        }
        var value = (int)(Peek16() >> (16 - count));
        Skip(count);
        return value;
    }

    /// <summary>
    /// Moves to the bytes of an uncompressed block. There is padding of 1 to 16 bits before them.
    /// </summary>
    internal void AlignToBytes()
    {
        Read(1);
        Skip(_bitCount % 16);
        _position -= _bitCount / 8;
        _bits = 0;
        _bitCount = 0;
    }

    /// <summary>
    /// Reads bytes after <see cref="AlignToBytes"/>, or at the start of a frame.
    /// </summary>
    internal void ReadBytes(Span<byte> buffer)
    {
        if (buffer.Length > _length - _position)
        {
            throw new InvalidFormatException("An LZX block is longer than its data.");
        }
        _data.AsSpan(_position, buffer.Length).CopyTo(buffer);
        _position += buffer.Length;
    }

    /// <summary>
    /// Skips the byte that pads an uncompressed block with an odd size, unless the frame ends.
    /// </summary>
    internal bool TrySkipByte()
    {
        if (_position >= _length)
        {
            return false;
        }
        _position++;
        return true;
    }
}
