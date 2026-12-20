namespace SharpCompress.Compressors.Rar.UnpackV1.Decode;

internal class Decode
{
    internal Decode()
        : this(new int[2]) { }

    /// <param name="customDecodeNum">The code list, one item per alphabet item</param>
    /// <param name="quickBits">See <see cref="QuickBits"/>: more for larger alphabets, as unrar does</param>
    protected Decode(int[] customDecodeNum, int quickBits = 7)
    {
        DecodeLen = new int[16];
        DecodePos = new int[16];
        DecodeNum = customDecodeNum;
        QuickBits = quickBits;
        QuickLen = new byte[1 << quickBits];
        QuickNum = new ushort[1 << quickBits];
    }

    /// <summary> returns the decode Length array</summary>
    /// <returns> decodeLength
    /// </returns>
    internal int[] DecodeLen { get; }

    /// <summary> returns the decode num array</summary>
    /// <returns> decodeNum
    /// </returns>
    internal int[] DecodeNum { get; }

    /// <summary> returns the decodePos array</summary>
    /// <returns> decodePos
    /// </returns>
    internal int[] DecodePos { get; }

    internal int MaxNum { get; set; }

    /// <summary>
    /// Codes of up to this many bits are decoded with one lookup in <see cref="QuickLen"/> and
    /// <see cref="QuickNum"/> instead of searching <see cref="DecodeLen"/> (as unrar does). More bits
    /// decode more codes quickly but cost more to build with every new table.
    /// </summary>
    internal int QuickBits { get; }

    /// <summary>
    /// Bit fields below this value decode through <see cref="QuickLen"/> and <see cref="QuickNum"/>:
    /// <c>DecodeLen[QuickBits]</c>, or 0 to always search <see cref="DecodeLen"/>. 0 when one code
    /// length covers most of the expected symbols: then the search takes the same branches nearly
    /// every time, the CPU predicts them and decodes faster than through the lookup, whose result the
    /// next symbol's bit position has to wait for. A field, not a property, as it is read per symbol.
    /// </summary>
    internal int QuickLimit;

    /// <summary>Bit length of the code that starts with each <see cref="QuickBits"/>-bit value</summary>
    internal byte[] QuickLen { get; }

    /// <summary>Alphabet item of the code that starts with each <see cref="QuickBits"/>-bit value</summary>
    internal ushort[] QuickNum { get; }
}
