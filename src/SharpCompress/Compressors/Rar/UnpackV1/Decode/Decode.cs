namespace SharpCompress.Compressors.Rar.UnpackV1.Decode;

internal class Decode
{
    internal Decode()
        : this(new int[2]) { }

    protected Decode(int[] customDecodeNum)
    {
        DecodeLen = new int[16];
        DecodePos = new int[16];
        DecodeNum = customDecodeNum;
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
    /// <see cref="QuickNum"/> instead of searching <see cref="DecodeLen"/> (as unrar does).
    /// </summary>
    internal int QuickBits { get; set; }

    /// <summary>Bit length of the code that starts with each <see cref="QuickBits"/>-bit value</summary>
    internal byte[] QuickLen { get; } = new byte[1 << MaxQuickBits];

    /// <summary>Alphabet item of the code that starts with each <see cref="QuickBits"/>-bit value</summary>
    internal int[] QuickNum { get; } = new int[1 << MaxQuickBits];

    internal const int MaxQuickBits = 10;
}
