using System.IO;
using SharpCompress.Compressors.Filters;
using Xunit;

namespace SharpCompress.Test.Filters;

public class BCJFilterTests
{
    // Two NOPs and a BL with operand 0, as the encoder writes them.
    [Theory]
    [InlineData(false, new byte[] { 0, 0, 0xA0, 0xE1, 0, 0, 0xA0, 0xE1, 4, 0, 0, 0xEB })]
    [InlineData(true, new byte[] { 0x1F, 0x20, 3, 0xD5, 0x1F, 0x20, 3, 0xD5, 2, 0, 0, 0x94 })]
    public void Arm_Filters_Convert_The_Last_Instruction(bool arm64, byte[] encoded)
    {
        var input = new MemoryStream(encoded);
        using Stream filter = arm64
            ? new BCJFilterARM64(false, input)
            : new BCJFilterARM(false, input);

        Assert.Equal(8, filter.Read(new byte[8], 0, 8));
        var last = new byte[4];
        Assert.Equal(4, filter.Read(last, 0, 4));
        Assert.Equal(new byte[] { 0, 0, 0, encoded[11] }, last);
    }
}
