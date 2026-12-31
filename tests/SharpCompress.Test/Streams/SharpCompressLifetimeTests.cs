using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class SharpCompressLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedDisposeReleasesRingAndRejectsRecording(bool asyncDispose)
    {
        using var pool = new SharedArrayPoolRecorder();
        var source = new ThrowingDisposeStream();
        var stream = new SharpCompressStream(source);
        stream.StartRecording();
        Assert.Single(pool.ActiveLengths<byte>());
        if (asyncDispose)
        {
#if STREAM_DISPOSEASYNC
            await Assert.ThrowsAsync<IOException>(async () => await stream.DisposeAsync());
#else
            Assert.Throws<IOException>(() => stream.Dispose());
            await Task.CompletedTask;
#endif
        }
        else
        {
            Assert.Throws<IOException>(() => stream.Dispose());
        }
        stream.Dispose();
        pool.AssertAllReturned();
        Assert.Throws<ObjectDisposedException>(() => stream.StartRecording());
        Assert.Throws<ObjectDisposedException>(() => stream.Read(new byte[1], 0, 1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            stream.ReadAsync(new byte[1], 0, 1, CancellationToken.None)
        );
    }

    private sealed class ThrowingDisposeStream : MemoryStream
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            throw new IOException("Injected disposal failure");
        }
    }
}
