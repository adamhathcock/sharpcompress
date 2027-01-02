using System;
using System.Buffers.Binary;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Lzx;

/// <summary>
/// Decompresses LZX as it is used in cabinets: in frames of 32 KB that share a window.
/// </summary>
/// <remarks>
/// The format is described in [MS-PATCH] and in the documentation of the Microsoft Cabinet SDK.
/// Blocks have their own Huffman trees and can span frames, but a match ends in its frame.
/// </remarks>
internal sealed class LzxDecoder
{
    internal const int FrameSize = 0x8000;
    internal const int MinWindowBits = 15;
    internal const int MaxWindowBits = 21;

    private const int LiteralCount = 256;
    private const int MinMatchLength = 2;

    // The low bits of a match symbol hold the length, up to the value that starts a longer one.
    private const int LengthHeaderBits = 3;
    private const int LongLength = (1 << LengthHeaderBits) - 1;
    private const int LengthSymbolCount = 249;
    private const int PreTreeSymbolCount = 20;

    private const int AlignedBits = 3;
    private const int AlignedSymbolCount = 1 << AlignedBits;

    // x86 calls are only translated in the first gigabyte.
    private const long TranslationLimit = 0x40000000;
    private const int CallOpcode = 0xE8;

    private enum BlockType
    {
        None = 0,
        Verbatim = 1,
        AlignedOffset = 2,
        Uncompressed = 3,
    }

    // Distances are split into slots with a base and a number of extra bits.
    private static readonly int[] _slotBase = new int[51];
    private static readonly byte[] _slotExtraBits = new byte[50];

    static LzxDecoder()
    {
        for (var slot = 0; slot < _slotExtraBits.Length; slot++)
        {
            _slotExtraBits[slot] = (byte)Math.Min(Math.Max(slot / 2 - 1, 0), 17);
            _slotBase[slot + 1] = _slotBase[slot] + (1 << _slotExtraBits[slot]);
        }
    }

    private readonly LzxBitReader _reader = new();
    private readonly byte[] _window;
    private int _windowPosition;
    private long _total;

    private readonly byte[] _mainLengths;
    private readonly byte[] _lengthLengths = new byte[LengthSymbolCount];
    private readonly byte[] _smallLengths = new byte[PreTreeSymbolCount];
    private readonly LzxHuffmanTree _mainTree;
    private readonly LzxHuffmanTree _lengthTree = new(LengthSymbolCount);
    private readonly LzxHuffmanTree _alignedTree = new(AlignedSymbolCount);
    private readonly LzxHuffmanTree _preTree = new(PreTreeSymbolCount);

    private BlockType _blockType;
    private int _blockRemaining;
    private bool _hasPadding;

    // The last three distances, which have short codes.
    private uint _distance0 = 1;
    private uint _distance1 = 1;
    private uint _distance2 = 1;

    private int _translationSize;

    internal LzxDecoder(int windowBits)
    {
        if (windowBits is < MinWindowBits or > MaxWindowBits)
        {
            throw new InvalidFormatException($"Invalid LZX window size 2^{windowBits}.");
        }
        _window = new byte[1 << windowBits];
        var slotCount = Array.IndexOf(_slotBase, _window.Length);
        _mainLengths = new byte[LiteralCount + (slotCount << LengthHeaderBits)];
        _mainTree = new LzxHuffmanTree(_mainLengths.Length);
    }

    /// <summary>
    /// Decompresses the next frame. Only the last one can be shorter than <see cref="FrameSize"/>.
    /// </summary>
    internal void DecodeFrame(byte[] input, int inputLength, Span<byte> output)
    {
        if (output.Length > FrameSize || _total % FrameSize != 0)
        {
            throw new InvalidFormatException("Invalid size of an LZX frame.");
        }
        _reader.Reset(input, inputLength);
        if (_total == 0 && _reader.Read(1) != 0)
        {
            _translationSize = _reader.Read(32);
        }

        // Frames start at a multiple of their size, so none of them wraps around in the window.
        var start = _windowPosition;
        var end = start + output.Length;
        while (_windowPosition < end)
        {
            if (_blockRemaining == 0)
            {
                ReadBlockHeader();
            }
            var runStart = _windowPosition;
            var runEnd = Math.Min(end, runStart + _blockRemaining);
            if (_blockType == BlockType.Uncompressed)
            {
                _reader.ReadBytes(_window.AsSpan(runStart, runEnd - runStart));
                _windowPosition = runEnd;
            }
            else
            {
                Decode(runEnd);
            }
            _blockRemaining -= runEnd - runStart;
        }
        if (_reader.IsOverrun)
        {
            throw new InvalidFormatException("An LZX frame is longer than its data.");
        }
        if (_hasPadding && _blockRemaining == 0 && _reader.TrySkipByte())
        {
            _hasPadding = false;
        }

        _window.AsSpan(start, output.Length).CopyTo(output);
        // The window keeps the original bytes, because matches refer to those.
        if (_translationSize != 0 && _total < TranslationLimit)
        {
            TranslateCalls(output, (int)_total, _translationSize);
        }
        _total += output.Length;
        _windowPosition = end & (_window.Length - 1);
    }

    private void ReadBlockHeader()
    {
        if (_hasPadding)
        {
            _reader.TrySkipByte();
            _hasPadding = false;
        }
        _blockType = (BlockType)_reader.Read(3);
        _blockRemaining = _reader.Read(24);
        switch (_blockType)
        {
            case BlockType.Verbatim:
                ReadTrees();
                break;
            case BlockType.AlignedOffset:
                var lengths = _smallLengths.AsSpan(0, AlignedSymbolCount);
                ReadPlainLengths(lengths, 3);
                _alignedTree.Build(lengths);
                ReadTrees();
                break;
            case BlockType.Uncompressed:
                _reader.AlignToBytes();
                Span<byte> distances = stackalloc byte[12];
                _reader.ReadBytes(distances);
                _distance0 = BinaryPrimitives.ReadUInt32LittleEndian(distances);
                _distance1 = BinaryPrimitives.ReadUInt32LittleEndian(distances.Slice(4));
                _distance2 = BinaryPrimitives.ReadUInt32LittleEndian(distances.Slice(8));
                _hasPadding = (_blockRemaining & 1) != 0;
                break;
            default:
                throw new InvalidFormatException($"Invalid LZX block type {(int)_blockType}.");
        }
    }

    private void ReadTrees()
    {
        ReadLengths(_mainLengths.AsSpan(0, LiteralCount));
        ReadLengths(_mainLengths.AsSpan(LiteralCount));
        _mainTree.Build(_mainLengths);
        ReadLengths(_lengthLengths);
        _lengthTree.Build(_lengthLengths);
    }

    private void ReadPlainLengths(Span<byte> lengths, int bits)
    {
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] = (byte)_reader.Read(bits);
        }
    }

    /// <summary>
    /// Reads code lengths, which are stored as the difference to those of the previous block.
    /// </summary>
    private void ReadLengths(Span<byte> lengths)
    {
        ReadPlainLengths(_smallLengths, 4);
        _preTree.Build(_smallLengths);
        var position = 0;
        while (position < lengths.Length)
        {
            var symbol = _preTree.Decode(_reader);
            var count = 1;
            byte length = 0;
            switch (symbol)
            {
                case 17:
                    count = 4 + _reader.Read(4);
                    break;
                case 18:
                    count = 20 + _reader.Read(5);
                    break;
                case 19:
                    count = 4 + _reader.Read(1);
                    length = ChangedLength(lengths[position], _preTree.Decode(_reader));
                    break;
                default:
                    length = ChangedLength(lengths[position], symbol);
                    break;
            }
            if (count > lengths.Length - position)
            {
                throw new InvalidFormatException("Too many code lengths in the LZX data.");
            }
            lengths.Slice(position, count).Fill(length);
            position += count;
        }
    }

    private static byte ChangedLength(byte length, int difference)
    {
        if (difference > 16)
        {
            throw new InvalidFormatException("Invalid code length in the LZX data.");
        }
        return (byte)((length - difference + 17) % 17);
    }

    private void Decode(int end)
    {
        while (_windowPosition < end)
        {
            var symbol = _mainTree.Decode(_reader);
            if (symbol < LiteralCount)
            {
                _window[_windowPosition++] = (byte)symbol;
                continue;
            }
            symbol -= LiteralCount;
            var length = symbol & LongLength;
            if (length == LongLength)
            {
                length += _lengthTree.Decode(_reader);
            }
            length += MinMatchLength;
            var distance = ReadDistance(symbol >> LengthHeaderBits);
            if (length > end - _windowPosition)
            {
                throw new InvalidFormatException("An LZX match is longer than its block.");
            }
            CopyMatch(distance, length);
        }
    }

    private uint ReadDistance(int slot)
    {
        uint distance;
        switch (slot)
        {
            case 0:
                return _distance0;
            case 1:
                distance = _distance1;
                _distance1 = _distance0;
                break;
            case 2:
                distance = _distance2;
                _distance2 = _distance0;
                break;
            default:
                var extraBits = _slotExtraBits[slot];
                int extra;
                if (_blockType == BlockType.AlignedOffset && extraBits >= AlignedBits)
                {
                    extra = _reader.Read(extraBits - AlignedBits) << AlignedBits;
                    extra |= _alignedTree.Decode(_reader);
                }
                else
                {
                    extra = _reader.Read(extraBits);
                }
                // The first values stand for the three last distances, so they are shifted by two.
                distance = (uint)(_slotBase[slot] + extra - 2);
                _distance2 = _distance1;
                _distance1 = _distance0;
                break;
        }
        _distance0 = distance;
        return distance;
    }

    private void CopyMatch(uint distance, int length)
    {
        var frameStart = _windowPosition & ~(FrameSize - 1);
        var available = Math.Min(_total + _windowPosition - frameStart, _window.Length);
        if (distance == 0 || distance > available)
        {
            throw new InvalidFormatException("An LZX match refers to data before the start.");
        }
        var target = _windowPosition;
        var source = target - (int)distance;
        if (source < 0)
        {
            source += _window.Length;
        }
        _windowPosition += length;
        if (distance >= length && source + length <= _window.Length)
        {
            _window.AsSpan(source, length).CopyTo(_window.AsSpan(target));
            return;
        }
        for (var i = 0; i < length; i++)
        {
            _window[target + i] = _window[(source + i) & (_window.Length - 1)];
        }
    }

    /// <summary>
    /// Turns the targets of x86 calls back into relative ones. The compressor makes them absolute,
    /// because calls to the same function then look the same.
    /// </summary>
    private static void TranslateCalls(Span<byte> frame, int position, int size)
    {
        // The last 10 bytes of a frame are never translated.
        for (var i = 0; i < frame.Length - 10; i++)
        {
            if (frame[i] != CallOpcode)
            {
                continue;
            }
            var operand = frame.Slice(i + 1, 4);
            var target = BinaryPrimitives.ReadInt32LittleEndian(operand);
            var current = position + i;
            if (target >= -current && target < size)
            {
                BinaryPrimitives.WriteInt32LittleEndian(
                    operand,
                    target >= 0 ? target - current : target + size
                );
            }
            i += 4;
        }
    }
}
