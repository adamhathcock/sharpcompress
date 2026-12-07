using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate64;
using Xunit;

namespace SharpCompress.Test.Streams;

public class Deflate64StreamTests
{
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
