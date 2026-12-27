using System;
using System.Buffers;

namespace SharpCompress.Compressors;

internal static class CodecBuffer
{
    // Use for codec state that depends on zero initialization. Pool padding is
    // outside the logical buffer and must never be used as extra history.
    internal static T[] RentCleared<T>(this ArrayPool<T> pool, int length)
    {
        var buffer = pool.Rent(length);
        Array.Clear(buffer, 0, length);
        return buffer;
    }
}
