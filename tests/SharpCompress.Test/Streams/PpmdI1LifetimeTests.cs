using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.PPMd;
using Xunit;

namespace SharpCompress.Test.Streams;

public class PpmdI1LifetimeTests
{
    private static MemoryStream Encode(byte[] data)
    {
        var output = new MemoryStream();
        using (var encoder = PpmdStream.Create(new PpmdProperties(1 << 20, 6), output, true))
        {
            encoder.Write(data, 0, data.Length);
        }
        output.Position = 0;
        return output;
    }

    [Fact]
    public async Task Suspended_Range_Coding_Matches_Sync_And_Rejects_Truncation()
    {
        var data = new byte[512];
        new Random(42).NextBytes(data);
        using var expected = Encode(data);
        using var output = new DelayedStream();
        var properties = new PpmdProperties(1 << 20, 6);
        await using (
            var encoder = await PpmdStream.CreateAsync(
                properties,
                output,
                true,
                CancellationToken.None
            )
        )
        {
            await encoder.WriteAsync(data, 0, data.Length, CancellationToken.None);
        }
        Assert.Equal(expected.ToArray(), output.ToArray());
        output.Position = 0;
        await using (
            var decoder = await PpmdStream.CreateAsync(
                properties,
                output,
                false,
                CancellationToken.None
            )
        )
        {
            using var decoded = new MemoryStream();
            await decoder.CopyToAsync(decoded, 128, CancellationToken.None);
            Assert.Equal(data, decoded.ToArray());
        }
        output.Position = 0;
        output.SetLength(5);
        await using (
            var decoder = await PpmdStream.CreateAsync(
                properties,
                output,
                false,
                CancellationToken.None
            )
        )
        {
            await Assert.ThrowsAsync<InvalidFormatException>(() =>
                decoder.ReadAsync(data, 0, data.Length, CancellationToken.None)
            );
        }
        output.Position = 0;
        output.SetLength(3);
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await PpmdStream.CreateAsync(properties, output, false, CancellationToken.None)
        );
    }

    private sealed class DelayedStream : MemoryStream
    {
        public override async Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            await base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            return await base.ReadAsync(buffer, offset, Math.Min(1, count), cancellationToken);
        }

#if !LEGACY_DOTNET
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await Task.Yield();
            return await base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
        }
#endif
    }

    [Fact]
    public async Task Overlapping_Decoders_Sharing_Settings_Have_Independent_Contexts()
    {
        var properties = new PpmdProperties(1 << 20, 6);
        var expected = new byte[8192];
        new Random(42).NextBytes(expected);
        using var first = Encode(expected);
        using var second = Encode(new byte[1024]);
        using var decoder = PpmdStream.Create(properties, first, false);
        using var output = new MemoryStream();
        output.WriteByte((byte)decoder.ReadByte());
        await using (
            var other = await PpmdStream.CreateAsync(
                properties,
                second,
                false,
                CancellationToken.None
            )
        )
        {
            var buffer = new byte[23];
            Assert.Equal(
                buffer.Length,
                await other.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None)
            );
            Assert.Equal(new byte[23], buffer);
        }
        decoder.CopyTo(output);
        Assert.Equal(expected, output.ToArray());
        Assert.True(second.CanRead);
    }

    [Fact]
    public async Task Cancelled_Open_And_Early_Disposal_Leave_Settings_Usable()
    {
        var properties = new PpmdProperties(1 << 20, 6);
        using var source = Encode(new byte[] { 3, 5, 7 });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await PpmdStream.CreateAsync(properties, source, false, new CancellationToken(true))
        );
        source.Position = 0;
        using var decoder = PpmdStream.Create(properties, source, false);
        Assert.Equal(3, decoder.ReadByte());
        decoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoder.ReadByte());
        Assert.True(source.CanRead);
    }
}
