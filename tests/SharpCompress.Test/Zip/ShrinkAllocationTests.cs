using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Shrink;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ShrinkAllocationTests
{
    [Fact]
    public void Shrink_Reuses_Scratch_After_Partial_Clears_And_Full_Output()
    {
        // 9-bit codes: A B 257 C clear 257 D clear 257. Code 257 (AB) is
        // a prefix of a longer string at each clear, so it must survive both.
        byte[] packed = [65, 132, 4, 28, 2, 80, 64, 64, 34, 0, 5, 4, 4];
        var output = new byte[10];
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(
                HwUnshrink.UnshrnkStatus.Full,
                HwUnshrink.Unshrink(packed, packed.Length, out _, output, 7, out _)
            );
            Assert.Equal(
                HwUnshrink.UnshrnkStatus.Ok,
                HwUnshrink.Unshrink(
                    packed,
                    packed.Length,
                    out _,
                    output,
                    output.Length,
                    out var used
                )
            );
            Assert.Equal(output.Length, used);
            Assert.Equal("ABABCABDAB", System.Text.Encoding.ASCII.GetString(output));
        }
    }

    [Fact]
    public void Shrink_Decodes_Highest_Thirteen_Bit_Code()
    {
        using var packed = new MemoryStream();
        int bits = 0,
            count = 0;
        void WriteCode(int code, int width)
        {
            bits |= code << count;
            count += width;
            while (count >= 8)
            {
                packed.WriteByte((byte)bits);
                bits >>= 8;
                count -= 8;
            }
        }

        for (var width = 9; width < 13; width++)
        {
            WriteCode(256, width);
            WriteCode(1, width);
        }
        // Codes 257 through 8191 each represent a pair of consecutive literals.
        for (var i = 0; i < 7936; i++)
        {
            WriteCode(i & 255, 13);
        }
        WriteCode(8191, 13);
        if (count != 0)
        {
            packed.WriteByte((byte)bits);
        }
        var output = new byte[7938];
        Assert.Equal(
            HwUnshrink.UnshrnkStatus.Ok,
            HwUnshrink.Unshrink(
                packed.ToArray(),
                (int)packed.Length,
                out _,
                output,
                output.Length,
                out var used
            )
        );
        Assert.Equal(output.Length, used);
        Assert.Equal(254, output[^2]);
        Assert.Equal(255, output[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shrink_Rejects_Huge_Truncated_Output(bool useAsync)
    {
        using var input = new MemoryStream(new byte[] { 65, 0 });
        if (useAsync)
        {
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            {
                using var stream = await ShrinkStream.CreateAsync(
                    input,
                    int.MaxValue,
                    CancellationToken.None
                );
            });
        }
        else
        {
            using var stream = new ShrinkStream(input, int.MaxValue);
            Assert.Throws<InvalidFormatException>(() => stream.ReadByte());
        }
    }

    [Fact]
    public void Shrink_Grows_Only_For_Actual_Output()
    {
        var pool = ArrayPool<byte>.Create();
        var status = HwUnshrink.UnshrinkGrowing(
            new byte[] { 65, 132, 0 },
            3,
            int.MaxValue,
            pool,
            out var output,
            out var used
        );
        try
        {
            Assert.Equal(HwUnshrink.UnshrnkStatus.Ok, status);
            Assert.Equal(2, used);
            Assert.Equal(65, output[0]);
            Assert.Equal(66, output[1]);
            Assert.InRange(output.Length, 2, 131072);
        }
        finally
        {
            pool.Return(output);
        }
    }

    [Fact]
    public void Shrink_Preserves_Fixed_Buffer_API()
    {
        var output = new byte[2];
        Assert.Equal(
            HwUnshrink.UnshrnkStatus.Ok,
            HwUnshrink.Unshrink(new byte[] { 65, 132, 0 }, 3, out _, output, 2, out var used)
        );
        Assert.Equal(2, used);
        Assert.Equal(new byte[] { 65, 66 }, output);
    }
}
