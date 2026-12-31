using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class LzmaLifetimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedFinalizationReleasesEncoderBuffers(bool asyncDispose)
    {
        using var output = new ThrowingOutput();
        using var pool = new SharedArrayPoolRecorder();
        var stream = LzmaStream.Create(new LzmaEncoderProperties(), false, output);
        Assert.NotEmpty(pool.ActiveLengths<uint>());
        if (asyncDispose)
        {
            await Assert.ThrowsAsync<IOException>(async () => await stream.DisposeAsync());
        }
        else
        {
            Assert.Throws<IOException>(() => stream.Dispose());
        }
        stream.Dispose();
        pool.AssertAllReturned();
        Assert.False(stream.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => stream.Write(new byte[1], 0, 1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            stream.WriteAsync(new byte[1], 0, 1, CancellationToken.None)
        );
    }

    [Fact]
    public async Task DisposedLzma2ReaderCannotRentHeaderBuffer()
    {
        using var input = new MemoryStream(new byte[] { 0 });
        var stream = LzmaStream.Create(new byte[] { 0 }, input, leaveOpen: true);
        stream.Dispose();
        using var pool = new SharedArrayPoolRecorder();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            stream.ReadAsync(new byte[1], 0, 1, CancellationToken.None)
        );
        Assert.Equal(0, pool.RentCount);
        Assert.False(stream.CanRead);
        Assert.True(input.CanRead);
    }

    [Fact]
    public void InvalidPropertiesLeaveInputOpen()
    {
        using var input = new MemoryStream();
        Assert.Throws<InvalidParamException>(() =>
            LzmaStream.Create(new byte[] { 225, 0, 0, 16, 0 }, input)
        );
        Assert.True(input.CanRead);
    }

#if !LEGACY_DOTNET
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartiallyReadDecoderReturnsFastBuffer(bool asyncDispose)
    {
        var payload = new byte[100_000];
        new Random(123).NextBytes(payload);
        using var packed = new MemoryStream();
        byte[] properties;
        using (var encoder = LzmaStream.Create(new LzmaEncoderProperties(), false, packed))
        {
            properties = encoder.Properties;
            encoder.Write(payload, 0, payload.Length);
        }
        packed.Position = 0;
        using var pool = new SharedArrayPoolRecorder();
        var stream = LzmaStream.Create(
            properties,
            packed,
            packed.Length,
            payload.Length,
            leaveOpen: true
        );
        var buffer = new byte[1];
        Assert.Equal(1, stream.Read(buffer, 0, 1));
        Assert.Equal(payload[0], buffer[0]);
        Assert.Contains(65536, pool.ActiveLengths<byte>());

        if (asyncDispose)
        {
            await stream.DisposeAsync();
        }
        else
        {
            stream.Dispose();
        }
        stream.Dispose();
        pool.AssertAllReturned();
        Assert.True(packed.CanRead);
    }
#endif

    private sealed class ThrowingOutput : MemoryStream
    {
        public override void WriteByte(byte value) =>
            throw new IOException("Injected output failure");

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => Task.FromException(new IOException("Injected output failure"));
    }
}
