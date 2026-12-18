using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.ArcLzw;
using Xunit;

namespace SharpCompress.Test.Arc;

public class ArcAllocationTests
{
    [Fact]
    public void Arc_Rejects_Cyclic_Prefixes()
    {
        // Three 257 codes form a self-reference in the first free slot.
        using var input = new MemoryStream(new byte[] { 12, 1, 3, 6, 4 });
        using var decoder = new ArcLzwStream(input, 5);
        Assert.Throws<InvalidFormatException>(() => decoder.CopyTo(Stream.Null));
        Assert.True(input.CanRead);
    }

#if !LEGACY_DOTNET
    [Fact]
    public async Task Arc_Suspended_Memory_Read_Can_Be_Cancelled_Between_Runs()
    {
        using var input = new SuspendedStream(new byte[] { 12, 65, 32, 25, 0, 99 });
        using var decoder = new ArcLzwStream(input, 5);
        var buffer = new byte[4];
        Assert.Equal(2, await decoder.ReadAsync(buffer.AsMemory(1, 2), CancellationToken.None));
        Assert.Equal(new byte[] { 0, 65, 65, 0 }, buffer);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await decoder.ReadAsync(buffer.AsMemory(), new CancellationToken(true))
        );
        Assert.Equal(4, await decoder.ReadAsync(buffer.AsMemory(), CancellationToken.None));
        Assert.Equal(new byte[] { 65, 65, 65, 65 }, buffer);
        await decoder.DisposeAsync();
        Assert.Equal(99, input.ReadByte());
    }

    private sealed class SuspendedStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await Task.Yield();
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
#endif

    [Fact]
    public async Task Arc_Crunched_Splits_Runs_And_Escaped_Markers_Across_Reads()
    {
        // Nine-bit codes: A, DLE, 6, DLE, 0, DLE, 3, B. Escaping DLE leaves
        // the previous literal unchanged for the following repetition.
        var packed = new byte[] { 12, 65, 32, 25, 128, 4, 0, 210, 0, 33 };
        using var input = new MemoryStream(packed);
        using var decoder = new ArcLzwStream(input, packed.Length);
        Assert.Equal(
            new byte[] { 65, 144, 6, 144, 0, 144, 3, 66 },
            decoder.Decompress(packed, true)
        );
        var buffer = new byte[3];
        foreach (var value in new byte[] { 65, 65, 65, 65, 65, 65, 144, 65, 65, 66 })
        {
            Assert.Equal(1, await decoder.ReadAsync(buffer, 1, 1, CancellationToken.None));
            Assert.Equal(value, buffer[1]);
        }
        Assert.Equal(-1, decoder.ReadByte());
    }

    [Fact]
    public void Arc_Resumes_Inside_A_Dictionary_Code_And_After_Clear()
    {
        // A, 257, 258, 259, CLEAR, B.
        using var input = new MemoryStream(new byte[] { 65, 2, 10, 28, 8, 80, 8 });
        using var decoder = new ArcLzwStream(input, 7, false);
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(65, decoder.ReadByte());
        }
        Assert.Equal(66, decoder.ReadByte());
        Assert.Equal(-1, decoder.ReadByte());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arc_Rejects_Huge_Truncated_Compressed_Data(bool useAsync)
    {
        using var input = new MemoryStream(new byte[] { 12, 65, 0 });
        using var stream = new ArcLzwStream(input, int.MaxValue);
        var buffer = new byte[1];
        if (useAsync)
        {
            await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
                stream.ReadAsync(buffer, 0, 1, CancellationToken.None)
            );
        }
        else
        {
            Assert.Throws<IncompleteArchiveException>(() => stream.Read(buffer, 0, 1));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Arc_Preserves_Output_Across_Small_Reads(bool useAsync)
    {
        // Two nine-bit literals, followed by a byte belonging to the next entry.
        using var input = new MemoryStream(new byte[] { 65, 132, 0, 99 });
        using var stream = new ArcLzwStream(input, 3, false);
        var buffer = new byte[3];
        foreach (var expected in new byte[] { 65, 66 })
        {
            var read = useAsync
                ? await stream.ReadAsync(buffer, 1, 1, CancellationToken.None)
                : stream.Read(buffer, 1, 1);
            Assert.Equal(1, read);
            Assert.Equal(expected, buffer[1]);
            Assert.Equal(0, buffer[0]);
        }
        Assert.Equal(0, stream.Read(buffer, 0, 1));
        Assert.Equal(99, input.ReadByte());
    }

    [Fact]
    public void Arc_Rejects_Negative_Compressed_Size() =>
        Assert.Throws<InvalidFormatException>(() => new ArcLzwStream(Stream.Null, -1));
}
