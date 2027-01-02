using System;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Lzx;

/// <summary>
/// A canonical Huffman tree with codes of up to 16 bits.
/// </summary>
internal sealed class LzxHuffmanTree
{
    private const int MaxCodeLength = 16;
    private const int FastBits = 10;
    private const int LengthBits = 5;

    // Symbol and code length for each start of a code. Zero if the code is longer than FastBits.
    private readonly ushort[] _fast = new ushort[1 << FastBits];

    // The symbols in the order of their codes, and for each length the first code and its index.
    private readonly ushort[] _symbols;
    private readonly int[] _firstCode = new int[MaxCodeLength + 1];
    private readonly int[] _firstIndex = new int[MaxCodeLength + 2];
    private bool _isEmpty = true;

    internal LzxHuffmanTree(int symbolCount) => _symbols = new ushort[symbolCount];

    /// <summary>
    /// Builds the tree from the code length of each symbol, which is zero for unused symbols.
    /// </summary>
    internal void Build(ReadOnlySpan<byte> lengths)
    {
        Span<int> counts = stackalloc int[MaxCodeLength + 1];
        counts.Clear();
        foreach (var length in lengths)
        {
            counts[length]++;
        }
        // A block without long matches has no lengths. It must not use the tree then.
        _isEmpty = counts[0] == lengths.Length;
        if (_isEmpty)
        {
            return;
        }

        var code = 0;
        var index = 0;
        for (var length = 1; length <= MaxCodeLength; length++)
        {
            code <<= 1;
            _firstCode[length] = code;
            _firstIndex[length] = index;
            code += counts[length];
            index += counts[length];
        }
        _firstIndex[MaxCodeLength + 1] = index;
        if (code != 1 << MaxCodeLength)
        {
            throw new InvalidFormatException("Invalid Huffman tree in the LZX data.");
        }

        Span<int> next = stackalloc int[MaxCodeLength + 1];
        _firstIndex.AsSpan(0, MaxCodeLength + 1).CopyTo(next);
        Array.Clear(_fast, 0, _fast.Length);
        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            var length = lengths[symbol];
            if (length == 0)
            {
                continue;
            }
            var position = next[length]++;
            _symbols[position] = (ushort)symbol;
            if (length <= FastBits)
            {
                var start = _firstCode[length] + position - _firstIndex[length];
                _fast
                    .AsSpan(start << (FastBits - length), 1 << (FastBits - length))
                    .Fill((ushort)((symbol << LengthBits) | length));
            }
        }
    }

    internal int Decode(LzxBitReader reader)
    {
        if (_isEmpty)
        {
            throw new InvalidFormatException("The LZX data uses an empty Huffman tree.");
        }
        var bits = (int)reader.Peek16();
        var entry = _fast[bits >> (MaxCodeLength - FastBits)];
        if (entry != 0)
        {
            reader.Skip(entry & ((1 << LengthBits) - 1));
            return entry >> LengthBits;
        }
        // The tree is complete, so one of the lengths matches.
        var length = FastBits + 1;
        int index;
        while (
            (index = _firstIndex[length] + (bits >> (MaxCodeLength - length)) - _firstCode[length])
            >= _firstIndex[length + 1]
        )
        {
            length++;
        }
        reader.Skip(length);
        return _symbols[index];
    }
}
