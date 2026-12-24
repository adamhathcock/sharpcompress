using System;
using System.Buffers.Binary;
using SharpCompress.Compressors.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarX86FilterTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Decode_Respects_Opcode_Mode_Operand_Bytes_And_Offset_Wrap(bool jumps, bool rar5)
    {
        var data = new byte[81];
        byte[] code = [0xe8, 0xe8, 0xe9, 0, 0, 0xe9, 0, 0, 0, 0, 0xe8, 1, 2, 3, 4];
        code.CopyTo(data, 66);
        // The logical block begins at index 1 and ends just before the last byte.
        RarX86Filter.Decode(data.AsSpan(1, 79), 0x01000000, jumps, rar5);
        var start = rar5 ? 0 : 0x01000000;
        Assert.Equal(0xe9e8 - start - 66, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(67)));
        Assert.Equal(
            jumps ? -start - 71 : 0,
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(72))
        );
        Assert.Equal(code.AsSpan(10).ToArray(), data.AsSpan(76).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decode_Only_Adjusts_Negative_Addresses_That_Cross_Zero(bool rar5)
    {
        byte[] data = [0xe8, 0xfe, 0xff, 0xff, 0xff, 0xe8, 0xff, 0xff, 0xff, 0xff];
        RarX86Filter.Decode(data, 0, false, rar5);
        Assert.Equal(-2, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1)));
        Assert.Equal(0xffffff, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(6)));
    }
}
