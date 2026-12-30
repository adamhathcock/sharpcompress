using System;
using System.IO;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Reduce;

public partial class ReduceStream : Stream
{
    private readonly long unCompressedSize;
    private readonly long compressedSize;
    private readonly Stream inStream;

    private long inByteCount;
    private readonly byte[] input;
    private byte[]? singleByte;
    private int inputIndex;
    private int inputLength;
    private const int EOF = 1234;

    private readonly int factor;
    private readonly int distanceMask;
    private readonly int lengthMask;

    private long outBytesCount;

    private readonly byte[] windowsBuffer;
    private int windowIndex;
    private int length;
    private int distance;

    private ReduceStream(Stream inStr, long compsize, long unCompSize, int factor)
    {
        inStream = inStr;
        compressedSize = compsize;
        // ZIP isolates known-size payloads in a substream. Arbitrary caller streams
        // may need their unread tail, so retain exact reads for those.
        input = new byte[
            inStr is ReadOnlySubStream && compsize > 0 ? (int)Math.Min(1024, compsize) : 1
        ];
        unCompressedSize = unCompSize;
        inByteCount = 0;
        outBytesCount = 0;

        this.factor = factor;
        distanceMask = (int)mask_bits[factor] << 8;
        lengthMask = 0xff >> factor;

        windowIndex = 0;
        length = 0;
        distance = 0;

        // ZIP Reduce encodes a distance minus one in eight low bits plus
        // the factor's high bits. Keep the old fallback for non-ZIP callers.
        windowsBuffer = new byte[factor is >= 1 and <= 4 ? 256 << factor : 0x4000];

        outByte = 0;
    }

    public static ReduceStream Create(Stream inStr, long compsize, long unCompSize, int factor)
    {
        var stream = new ReduceStream(inStr, compsize, unCompSize, factor);
        stream.LoadNextByteTable();
        return stream;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
    }

    public override void Flush()
    {
        throw new NotSupportedException();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        throw new NotSupportedException();
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => unCompressedSize;
    public override long Position
    {
        get => outBytesCount;
        set { }
    }

    private const int RunLengthCode = 144;

    private static readonly uint[] mask_bits = new uint[]
    {
        0x0000,
        0x0001,
        0x0003,
        0x0007,
        0x000f,
        0x001f,
        0x003f,
        0x007f,
        0x00ff,
        0x01ff,
        0x03ff,
        0x07ff,
        0x0fff,
        0x1fff,
        0x3fff,
        0x7fff,
        0xffff,
    };

    private int bitBufferCount;
    private ulong bitBuffer;
    private bool _inputExhausted;

    private int NextByte()
    {
        if (inputIndex == inputLength && !Refill())
        {
            return EOF;
        }
        inByteCount++;
        return input[inputIndex++];
    }

    private void READBITS(int nbits, out byte zdest)
    {
        if (nbits > bitBufferCount)
        {
            int temp;
            while (bitBufferCount <= 8 * (int)(4 - 1) && (temp = NextByte()) != EOF)
            {
                bitBuffer |= (ulong)temp << bitBufferCount;
                bitBufferCount += 8;
            }
        }
        zdest = (byte)(bitBuffer & (ulong)mask_bits[nbits]);
        bitBuffer >>= nbits;
        bitBufferCount -= nbits;
    }

    private static readonly byte[] bitCountTable = CreateBitCountTable();

    private static byte[] CreateBitCountTable()
    {
        byte[] bitPos = { 0, 2, 4, 8, 16, 32, 64, 128, 255 };
        var table = new byte[256];

        for (byte i = 1; i <= 8; i++)
        {
            int vMin = bitPos[i - 1] + 1;
            int vMax = bitPos[i];
            for (int j = vMin; j <= vMax; j++)
            {
                table[j] = i;
            }
        }
        return table;
    }

    private byte[][] nextByteTable = [];

    private void LoadNextByteTable()
    {
        nextByteTable = new byte[256][];
        for (int x = 255; x >= 0; x--)
        {
            READBITS(6, out byte Slen);
            nextByteTable[x] = Slen == 0 ? Array.Empty<byte>() : new byte[Slen];
            for (int i = 0; i < Slen; i++)
            {
                READBITS(8, out nextByteTable[x][i]);
            }
        }
    }

    private byte outByte;

    private byte GetNextByte()
    {
        if (nextByteTable[outByte].Length == 0)
        {
            READBITS(8, out outByte);
            return outByte;
        }
        READBITS(1, out byte nextBit);
        if (nextBit == 1)
        {
            READBITS(8, out outByte);
            return outByte;
        }
        READBITS(bitCountTable[nextByteTable[outByte].Length], out byte nextByteIndex);
        if (nextByteIndex >= nextByteTable[outByte].Length)
        {
            throw new InvalidFormatException("ReduceStream: next byte table index out of range");
        }
        outByte = nextByteTable[outByte][nextByteIndex];
        return outByte;
    }

    public override int ReadByte() => this.ReadSingleByte(ref singleByte);

    public override int Read(byte[] buffer, int offset, int count)
    {
        var windowSize = windowsBuffer.Length;
        int countIndex = 0;
        while (countIndex < count && outBytesCount < unCompressedSize)
        {
            if (length == 0)
            {
                if (_inputExhausted && bitBufferCount <= 0)
                {
                    throw new InvalidFormatException(
                        "ReduceStream: compressed data exhausted before uncompressed size reached"
                    );
                }

                byte nextByte = GetNextByte();
                if (nextByte != RunLengthCode)
                {
                    buffer[offset + (countIndex++)] = nextByte;
                    windowsBuffer[windowIndex++] = nextByte;
                    outBytesCount++;
                    if (windowIndex == windowSize)
                    {
                        windowIndex = 0;
                    }

                    continue;
                }

                nextByte = GetNextByte();
                if (nextByte == 0)
                {
                    buffer[offset + (countIndex++)] = RunLengthCode;
                    windowsBuffer[windowIndex++] = RunLengthCode;
                    outBytesCount++;
                    if (windowIndex == windowSize)
                    {
                        windowIndex = 0;
                    }

                    continue;
                }

                int lengthDistanceByte = nextByte;
                length = lengthDistanceByte & lengthMask;
                if (length == lengthMask)
                {
                    length += GetNextByte();
                }
                length += 3;

                int distanceHighByte = (lengthDistanceByte << factor) & distanceMask;
                distance = windowIndex - (distanceHighByte + GetNextByte() + 1);

                distance &= windowSize - 1;
            }

            while (length != 0 && countIndex < count)
            {
                byte nextByte = windowsBuffer[distance++];
                buffer[offset + (countIndex++)] = nextByte;
                windowsBuffer[windowIndex++] = nextByte;
                outBytesCount++;

                if (distance == windowSize)
                {
                    distance = 0;
                }

                if (windowIndex == windowSize)
                {
                    windowIndex = 0;
                }

                length--;
            }
        }

        return countIndex;
    }
}
