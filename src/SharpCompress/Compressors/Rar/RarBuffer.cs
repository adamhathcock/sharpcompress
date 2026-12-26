using System;
using System.Buffers;

namespace SharpCompress.Compressors.Rar;

internal static class RarBuffer
{
    // Dictionary matches, VM filters and bit lookahead can read unwritten bytes.
    // Initialize on rent because the previous pool user may be unrelated to RAR.
    internal static byte[] RentCleared(int length)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        Array.Clear(buffer, 0, length);
        return buffer;
    }
}
