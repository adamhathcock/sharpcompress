using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.Deflate64;
using Xunit;

namespace SharpCompress.Test.Streams;

public class Deflate64StreamTests
{
    [Fact]
    public void Dynamic_Fixed_Dynamic_With_Split_Headers_And_Window_Wrap()
    {
        // Dynamic 'A', fixed 'B' plus four distance-one matches of length 65538,
        // then a different dynamic tree containing 'C' instead of 'A'.
        using var input = new SingleByteInput(
            "BMCBAAAAAACQNv9TKKfR/38w+v8PRv//wej/PwAUAAcCAAAAAEDi/D8h"
        );
        using var decoder = new Deflate64Stream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        decoder.CopyTo(output, 4096);
        Assert.Equal(
            "A" + new string('B', 1 + 4 * 65538) + "C",
            System.Text.Encoding.ASCII.GetString(output.ToArray())
        );
    }

    [Theory]
    [InlineData("BMCBAAAAAACQNv9TWAAcCAAAAAAAifMfRQ==", typeof(ZlibException))]
    [InlineData("BMCBAAAAAACQNv9TWAAAAP7/AQ==", typeof(InvalidFormatException))]
    public void Rejects_Missing_End_Code_Or_Empty_Code_Tree_After_Valid_Block(
        string data,
        Type error
    )
    {
        using var input = new SingleByteInput(data);
        using var decoder = new Deflate64Stream(input, CompressionMode.Decompress);
        Assert.Throws(error, () => decoder.CopyTo(Stream.Null));
    }

    private sealed class SingleByteInput(string data) : MemoryStream(Convert.FromBase64String(data))
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(1, count));
    }

    [Fact]
    public async Task Dispose_Closes_Decoder_Even_If_Input_Disposal_Throws()
    {
        using var decoder = new Deflate64Stream(
            new ThrowingDisposeStream(),
            CompressionMode.Decompress
        );

        Assert.Throws<IOException>(decoder.Dispose);
        decoder.Dispose();
        Assert.False(decoder.CanRead);

        var buffer = new byte[1];
        Assert.Throws<ObjectDisposedException>(() => decoder.Read(buffer, 0, buffer.Length));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            decoder.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None)
        );
    }

    private sealed class ThrowingDisposeStream : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                throw new IOException("Dispose failed.");
            }
        }
    }
}
