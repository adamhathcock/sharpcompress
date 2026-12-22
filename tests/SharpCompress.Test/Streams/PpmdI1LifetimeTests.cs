using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.PPMd;
using SharpCompress.Compressors.PPMd.I1;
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
    public async Task Completed_Decoders_Return_One_Cleared_Exclusive_Dictionary()
    {
        var cache = new DecoderArenaCache();
        var props = new PpmdProperties(1 << 20, 6) { DecoderCache = cache };
        var arena = new byte[(1 << 20) + Allocator.HeapOffset];
        cache.Return(arena);
        var data = new byte[4096];
        new Random(66).NextBytes(data);
        using var input = Encode(data);
        using var output = new MemoryStream();
        using (var decoder = PpmdStream.Create(props, input, false))
        {
            Assert.Null(cache.Take(arena.Length));
            decoder.CopyTo(output);
            Assert.Equal(data, output.ToArray());
            Assert.Null(cache.Take(arena.Length));
        }
        Assert.Same(arena, cache.Take(arena.Length));
        Assert.True(Array.TrueForAll(arena, value => value == 0));
        cache.Return(arena);
        input.Position = 0;
        await using (
            var decoder = await PpmdStream.CreateAsync(props, input, false, CancellationToken.None)
        )
        {
            await decoder.CopyToAsync(Stream.Null, 1024, CancellationToken.None);
        }
        Assert.Same(arena, cache.Take(arena.Length));
    }

    [Fact]
    public async Task Incomplete_Or_Failed_Decoders_Do_Not_Publish_Dictionaries()
    {
        var cache = new DecoderArenaCache();
        var props = new PpmdProperties(1 << 20, 6) { DecoderCache = cache };
        var length = (1 << 20) + (int)Allocator.HeapOffset;
        using var input = Encode(new byte[1024]);
        using (var decoder = PpmdStream.Create(props, input, false))
        {
            Assert.Equal(0, decoder.ReadByte());
        }
        Assert.Null(cache.Take(length));
        input.Position = 0;
        await using (
            var decoder = await PpmdStream.CreateAsync(props, input, false, CancellationToken.None)
        )
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                decoder.ReadAsync(new byte[1], 0, 1, new CancellationToken(true))
            );
        }
        Assert.Null(cache.Take(length));
        input.Position = 0;
        input.SetLength(4);
        using (var decoder = PpmdStream.Create(props, input, false))
        {
            Assert.Throws<InvalidFormatException>(() => decoder.CopyTo(Stream.Null));
        }
        Assert.Null(cache.Take(length));
        input.Position = 0;
        input.SetLength(3);
        var idle = new byte[length];
        cache.Return(idle);
        Assert.Throws<InvalidFormatException>(() => PpmdStream.Create(props, input, false));
        Assert.Same(idle, cache.Take(length));
    }

    [Fact]
    public void Dictionary_Cache_Requires_Exact_Size_And_Rejects_Late_Returns()
    {
        var cache = new DecoderArenaCache();
        var small = new byte[1024];
        cache.Return(small);
        Assert.Null(cache.Take(2048));
        var large = new byte[17 << 20];
        cache.Return(large);
        Assert.Null(cache.Take(large.Length));
        cache.Return(small);
        cache.Return(new byte[small.Length]);
        Assert.Same(small, cache.Take(small.Length));
        Assert.Null(cache.Take(small.Length));
        cache.Return(small);
        cache.Close();
        Assert.Null(cache.Take(small.Length));
        cache.Return(small);
        Assert.Null(cache.Take(small.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Overlapping_Decoders_Sharing_Settings_Have_Independent_Contexts(bool reuse)
    {
        var properties = new PpmdProperties(1 << 20, 6)
        {
            DecoderCache = reuse ? new DecoderArenaCache() : null,
        };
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
