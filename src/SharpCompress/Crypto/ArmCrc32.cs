#if NET8_0_OR_GREATER
using System;
using System.Buffers.Binary;
using System.Runtime.Intrinsics.Arm;

namespace SharpCompress.Crypto;

// ARM has an IEEE CRC-32 instruction. The similarly named SSE4.2 instruction
// uses CRC-32C and cannot replace this update.
internal static class ArmCrc32
{
    internal static bool IsSupported => Crc32.Arm64.IsSupported;

    // The caller owns the seed and final complement, including across split writes.
    internal static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        while (data.Length >= sizeof(ulong))
        {
            crc = Crc32.Arm64.ComputeCrc32(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data.Slice(sizeof(ulong));
        }
        foreach (var value in data)
        {
            crc = Crc32.ComputeCrc32(crc, value);
        }
        return crc;
    }
}
#endif
