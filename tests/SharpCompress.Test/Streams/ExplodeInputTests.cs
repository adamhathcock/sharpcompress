using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Compressors.Explode;
using SharpCompress.IO;
using Xunit;

namespace SharpCompress.Test.Streams;

public class ExplodeInputTests
{
    private const int Size = 4096;

    private static byte[] Literals()
    {
        // Two trees of 64 six-bit codes, then a one-bit flag and eight bits per literal.
        var data = new byte[10 + Size * 9 / 8 + 1];
        new byte[] { 3, 245, 245, 245, 245, 3, 245, 245, 245, 245 }.CopyTo(data, 0);
        for (var i = 0; i < Size; i++)
        {
            var offset = 10 + i * 9 / 8;
            var bits = (1 | ((i & 255) << 1)) << (i % 8);
            data[offset] |= (byte)bits;
            data[offset + 1] |= (byte)(bits >> 8);
        }
        data[^1] = 42;
        return data;
    }

    [Fact]
    public async Task Short_Refills_Preserve_Trailer_Across_Api_Switches()
    {
        using var source = new ShortRefillStream(Literals());
        using var bounded = new ReadOnlySubStream(source, source.Length);
        using var decoder = await ExplodeStream.CreateAsync(
            bounded,
            source.Length - 1,
            Size,
            HeaderFlags.None,
            CancellationToken.None
        );
        var output = new byte[Size];
        Assert.Equal(257, decoder.Read(output, 0, 257));
        Assert.Equal(
            Size - 257,
            await decoder.ReadAsync(output, 257, Size - 257, CancellationToken.None)
        );
        for (var i = 0; i < Size; i++)
        {
            Assert.Equal((byte)i, output[i]);
        }
        Assert.True(source.Calls < 100);
        Assert.Equal(42, bounded.ReadByte());
    }

    [Fact]
    public async Task Cancellation_During_Refill_Propagates()
    {
        using var source = new ShortRefillStream(Literals());
        using var bounded = new ReadOnlySubStream(source, source.Length);
        using var decoder = ExplodeStream.Create(
            bounded,
            source.Length - 1,
            Size,
            HeaderFlags.None
        );
        using var cancellation = new CancellationTokenSource();
        source.CancelOnRead = cancellation;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            decoder.ReadAsync(new byte[Size], 0, Size, cancellation.Token)
        );
    }

    [Fact]
    public void Unbounded_Input_Is_Not_Prefetched()
    {
        using var source = new MemoryStream(Literals());
        using var decoder = ExplodeStream.Create(source, source.Length - 1, Size, HeaderFlags.None);
        Assert.Equal(0, decoder.ReadByte());
        Assert.Equal(12, source.Position);
    }
}

internal sealed class ShortRefillStream(byte[] data) : MemoryStream(data)
{
    public int Calls { get; private set; }
    public CancellationTokenSource? CancelOnRead { get; set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Calls++;
        return base.Read(buffer, offset, Math.Min(89, count));
    }

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        await Task.Yield();
        CancelOnRead?.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        return Read(buffer, offset, count);
    }
}
