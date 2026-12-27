using System;
using System.Buffers;
using SharpCompress.Compressors;
using Xunit;

namespace SharpCompress.Test.Streams;

public class CodecBufferTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void RentCleared_Initializes_Only_Requested_Elements(int length)
    {
        var pool = new DirtyPool();
        var buffer = pool.RentCleared(length);
        try
        {
            Assert.Same(pool.Buffer, buffer);
            for (var i = 0; i < buffer.Length; i++)
            {
                Assert.Equal(i < length ? 0 : 123, buffer[i]);
            }
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    private sealed class DirtyPool : ArrayPool<int>
    {
        internal readonly int[] Buffer = new int[16];

        public override int[] Rent(int minimumLength)
        {
            Buffer.AsSpan().Fill(123);
            return Buffer;
        }

        public override void Return(int[] array, bool clearArray = false) =>
            Assert.Same(Buffer, array);
    }
}
