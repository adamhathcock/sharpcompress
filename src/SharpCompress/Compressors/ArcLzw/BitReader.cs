using System;
using SharpCompress.IO;

namespace SharpCompress.Compressors.ArcLzw;

public partial class ArcLzwStream
{
    public class BitReader
    {
        private readonly byte[]? data;
        private readonly PooledMemoryStream? stream;
        private int bytePosition;
        private int bits;
        private int available;

        public BitReader(byte[] inputData)
            : this(inputData, 0) { }

        internal BitReader(byte[] inputData, int offset)
        {
            data = inputData;
            bytePosition = offset;
        }

        internal BitReader(PooledMemoryStream input) => stream = input;

        public int? ReadBits(int bitCount)
        {
            if (bitCount <= 0 || bitCount > 16)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(bitCount),
                    "Bit count must be between 1 and 16"
                );
            }

            while (available < bitCount)
            {
                var next =
                    stream is not null ? stream.ReadByte()
                    : bytePosition < data!.Length ? data[bytePosition++]
                    : -1;
                if (next < 0)
                {
                    available = bits = 0;
                    return null;
                }
                bits |= next << available;
                available += 8;
            }
            var result = bits & ((1 << bitCount) - 1);
            bits >>= bitCount;
            available -= bitCount;
            return result;
        }
    }
}
