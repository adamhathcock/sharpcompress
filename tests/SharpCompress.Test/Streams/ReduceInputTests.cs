using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Reduce;
using SharpCompress.IO;
using Xunit;

namespace SharpCompress.Test.Streams;

public class ReduceInputTests
{
    // 256 empty six-bit follower tables, followed by literal bytes.
    private const int TableSize = 192;

    [Fact]
    public async Task Short_Refills_Stop_Before_Trailer_Across_Api_Switches()
    {
        const int size = 5000;
        var bytes = new byte[TableSize + size + 1];
        bytes[TableSize] = 12;
        bytes[^2] = 34;
        bytes[^1] = 56;
        using var source = new ShortStream(bytes);
        using var bounded = new ReadOnlySubStream(source, bytes.Length);
        using var decoder = await ReduceStream.CreateAsync(bounded, bytes.Length - 1, size, 1);
        Assert.Equal(12, decoder.ReadByte());
        var output = new byte[size];
        Assert.Equal(
            size - 1,
            await decoder.ReadAsync(output, 1, size - 1, CancellationToken.None)
        );
        Assert.Equal(34, output[^1]);
        Assert.Equal(size, decoder.Position);
        Assert.Equal(-1, decoder.ReadByte());
        Assert.True(source.Calls < 100);
        Assert.Equal(56, bounded.ReadByte());
    }

    [Fact]
    public void Early_Disposal_Leaves_Unbounded_Stream_At_Consumed_Position()
    {
        using var source = new MemoryStream(new byte[TableSize + 5000]);
        using (var decoder = ReduceStream.Create(source, source.Length, 5000, 1))
        {
            Assert.Equal(0, decoder.ReadByte());
        }
        Assert.Equal(TableSize + 1, source.Position);
    }

    [Fact]
    public void Truncated_Refill_Throws_Instead_Of_Reusing_Stale_Bytes()
    {
        using var source = new MemoryStream(new byte[TableSize + 8]);
        using var bounded = new ReadOnlySubStream(source, 600);
        using var decoder = ReduceStream.Create(bounded, 600, 400, 1);
        Assert.Throws<InvalidFormatException>(() => decoder.CopyTo(Stream.Null));
    }

    [Fact]
    public async Task Cancellation_While_Refilling_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        using var source = new ShortStream(new byte[TableSize + 5000]);
        using var bounded = new ReadOnlySubStream(source, source.Length);
        using var decoder = await ReduceStream.CreateAsync(bounded, source.Length, 5000, 1);
        source.CancelOnRead = cancellation;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await decoder.ReadAsync(new byte[5000], 0, 5000, cancellation.Token)
        );
        Assert.True(cancellation.IsCancellationRequested);
    }

    private sealed class ShortStream(byte[] data) : MemoryStream(data)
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
}
