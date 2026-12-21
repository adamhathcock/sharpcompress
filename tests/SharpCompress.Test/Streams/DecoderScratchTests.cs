using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.PPMd.H;
using SharpCompress.Compressors.RLE90;
using Xunit;
using ArjReader = SharpCompress.Compressors.Arj.BitReader;
using SqueezedReader = SharpCompress.Compressors.Squeezed.BitReader;

namespace SharpCompress.Test.Streams;

public class DecoderScratchTests
{
    [Fact]
    public async Task BitReaders_Refill_In_Their_Own_Bit_Order()
    {
        using var msb = new MemoryStream([0x81, 0x42, 0x07]);
        using var lsb = new MemoryStream(msb.ToArray());
        var arj = new ArjReader(msb);
        var squeezed = new SqueezedReader(lsb);
        var canceled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            arj.ReadBitAsync(canceled).AsTask()
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            squeezed.ReadBitAsync(canceled).AsTask()
        );
        foreach (var value in msb.ToArray())
        {
            for (var bit = 0; bit < 8; bit++)
            {
                Assert.Equal((value >> (7 - bit)) & 1, await arj.ReadBitAsync(default));
                Assert.Equal((value & (1 << bit)) != 0, await squeezed.ReadBitAsync());
            }
        }
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            arj.ReadBitAsync(default).AsTask()
        );
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            squeezed.ReadBitAsync().AsTask()
        );
    }

    [Fact]
    public async Task Rle90_Resumes_Repeats_Without_Reading_The_Next_Entry()
    {
        using var input = new MemoryStream([7, 0x90, 4, 0x90, 0, 8, 99]);
        using var reader = new RunLength90Stream(input, 6);
        var output = new byte[6];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync(output, 0, 2, new CancellationToken(true))
        );
        Assert.Equal(2, await reader.ReadAsync(output, 0, 2, default));
        Assert.Equal(4, await reader.ReadAsync(output, 2, 4, default));
        Assert.Equal(new byte[] { 7, 7, 7, 7, 0x90, 8 }, output);
        Assert.Equal(0, await reader.ReadAsync(output, 0, 1, default));
        Assert.Equal(99, input.ReadByte());
    }

    [Fact]
    public async Task PpmdH_Normalization_Zero_Pads_After_The_Last_Byte()
    {
        using var input = new MemoryStream([0, 0, 0, 0, 0x7f]);
        var coder = new RangeCoder(input);
        // A 16-bit shift forces two refills, the second at EOF.
        coder.GetCurrentShiftCount(16);
        await coder.AriDecNormalizeAsync();
        Assert.Equal(0x7f00L, coder.GetCurrentShiftCount(31));
    }
}
