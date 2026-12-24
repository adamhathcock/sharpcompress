using System;
using System.Buffers.Binary;

namespace SharpCompress.Compressors.Rar;

internal static class RarX86Filter
{
    private const uint FileSize = 1 << 24;

    internal static void Decode(Span<byte> data, uint fileOffset, bool includeJumps, bool rar5)
    {
        // Only RAR5 wraps the file-relative operand position at 16 MiB.
        var offsetMask = rar5 ? FileSize - 1 : uint.MaxValue;
        var opcodeMask = includeJumps ? 0xfe : 0xff;
        var end = data.Length - 4;
        for (var i = 0; i < end; )
        {
            // Avoid restarting a vector search across short gaps between branches.
            var start = i;
            while (i < end && (data[i] & opcodeMask) != 0xe8)
            {
                if (++i - start < 8)
                {
                    continue;
                }
                var candidates = data.Slice(i, end - i);
                var skip = includeJumps
                    ? candidates.IndexOfAny((byte)0xe8, (byte)0xe9)
                    : candidates.IndexOf((byte)0xe8);
                if (skip < 0)
                {
                    return;
                }
                i += skip;
                break;
            }
            if (i == end)
            {
                break;
            }

            i++;
            var offset = (fileOffset + (uint)i) & offsetMask;
            var operand = data.Slice(i, 4);
            var address = BinaryPrimitives.ReadUInt32LittleEndian(operand);
            if ((int)address < 0)
            {
                if ((int)(address + offset) >= 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(operand, address + FileSize);
                }
            }
            else if (address < FileSize)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(operand, address - offset);
            }
            i += 4;
        }
    }
}
