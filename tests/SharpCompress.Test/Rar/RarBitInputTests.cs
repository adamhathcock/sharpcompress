using SharpCompress.Compressors.Rar.VM;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarBitInputTests
{
    [Fact]
    public void GetBits_Reads_Last_Two_Bytes_Of_Full_Buffer()
    {
        using var input = new BitInput { InAddr = BitInput.MAX_SIZE - 2 };
        input.InBuf[input.InAddr] = 0xAB;
        input.InBuf[input.InAddr + 1] = 0xCD;

        Assert.Equal(0xABCD, input.GetBits());
        input.AddBits(4);
        Assert.Equal(0xBCD0, input.GetBits());
        Assert.True(input.Overflow(2));
        input.AddBits(4);
        Assert.Equal(0xCD00, input.GetBits());
        input.AddBits(4);
        Assert.Equal(0xD000, input.GetBits());
    }
}
