using System;
using System.IO;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using Xunit;
using Bcl = System.IO.Compression;

namespace SharpCompress.Test.Streams;

public class DeflateWorkspaceTests
{
    [Fact]
    public void Failed_Finish_And_Repeated_Disposal_Leave_Other_Encoders_Independent()
    {
        using var failedOutput = new MemoryStream();
        var failed = new DeflateStream(
            failedOutput,
            CompressionMode.Compress,
            CompressionLevel.Default,
            true
        );
        var input = new byte[32768];
        failed.Write(input, 0, 128);
        failedOutput.Dispose();
        Assert.Throws<ObjectDisposedException>(() => failed.Dispose());

        // The next encoder can now be using the first one's returned workspace.
        using var output = new MemoryStream();
        using (
            var encoder = new DeflateStream(
                output,
                CompressionMode.Compress,
                CompressionLevel.Default,
                true
            )
        )
        {
            encoder.Write(input, 0, 128);
            failed.Dispose();
            var noise = new byte[65536];
            new Random(31).NextBytes(noise);
            Encode(noise, CompressionLevel.Default);
            encoder.Write(input, 128, input.Length - 128);
        }
        output.Position = 0;
        using var decoder = new Bcl.DeflateStream(output, Bcl.CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        decoder.CopyTo(decoded);
        Assert.Equal(input, decoded.ToArray());
    }

    [Theory]
    [InlineData(CompressionLevel.BestSpeed)]
    [InlineData(CompressionLevel.Default)]
    [InlineData(CompressionLevel.BestCompression)]
    public void Alternating_Inputs_Produce_Independent_Streams(CompressionLevel level)
    {
        var noise = new byte[131072];
        new Random(42).NextBytes(noise);
        var repeated = new byte[65536];
        var sample = Encode(repeated, level);
        Encode(noise, level);
        Encode(new byte[128], level);
        Assert.Equal(sample, Encode(repeated, level));
    }

    private static byte[] Encode(byte[] input, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var encoder = new DeflateStream(output, CompressionMode.Compress, level, true))
        {
            var split = input.Length / 2;
            encoder.FlushMode = FlushType.Sync;
            encoder.Write(input, 0, split);
            encoder.Flush();
            encoder.FlushMode = FlushType.None;
            encoder.Write(input, split, input.Length - split);
        }
        output.Position = 0;
        using var decoder = new Bcl.DeflateStream(output, Bcl.CompressionMode.Decompress, true);
        using var decoded = new MemoryStream();
        decoder.CopyTo(decoded);
        Assert.Equal(input, decoded.ToArray());
        return output.ToArray();
    }
}
