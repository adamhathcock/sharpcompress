using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Filters;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.PPMd.H;
using SharpCompress.Compressors.RLE90;
using Xunit;
using ArjReader = SharpCompress.Compressors.Arj.BitReader;
using SqueezedReader = SharpCompress.Compressors.Squeezed.BitReader;

namespace SharpCompress.Test.Streams;

public class DecoderScratchTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(79)]
    [InlineData(80)]
    [InlineData(512)]
    [InlineData(4096)]
    public void Bcj2_Follows_Calls_Jumps_And_Split_Conditional_Jumps(int size)
    {
        // Put the conditional jump prefix at the last byte of a 512-byte refill.
        var main = new byte[518];
        byte[] suffix = [0x0f, 0x85, 0xe8, 0xe9, 0x90, 0x0f, 0x90];
        suffix.CopyTo(main, 511);
        using var input = new MemoryStream(main);
        using var calls = new MemoryStream([0, 0, 2, 0x0b]);
        using var jumps = new MemoryStream([0, 0, 2, 6, 0, 0, 2, 0x10]);
        using var control = new MemoryStream([0, 0xff, 0xff, 0xff, 0xfe]);
        using var decoder = new Bcj2DecoderStream([input, calls, jumps, control]);
        var buffer = new byte[size + 2];
        using var output = new MemoryStream();
        int read;
        while ((read = decoder.Read(buffer, 1, size)) != 0)
        {
            output.Write(buffer, 1, read);
            if (output.Length == 512)
            {
                Assert.Equal(512, input.Position);
                Assert.Equal(0, jumps.Position);
                Assert.Equal(0, calls.Position);
            }
            Assert.Equal(0, buffer[0]);
            Assert.Equal(0, buffer[size + 1]);
        }
        var expected = new byte[530];
        byte[] decoded =
        [
            0x0f,
            0x85,
            1,
            0,
            0,
            0,
            0xe8,
            1,
            0,
            0,
            0,
            0xe9,
            1,
            0,
            0,
            0,
            0x90,
            0x0f,
            0x90,
        ];
        decoded.CopyTo(expected, 511);
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void Bcj2_Delays_Truncated_Call_Until_Operand_Is_Requested()
    {
        var main = new byte[81];
        main[79] = 0xe8;
        using var input = new MemoryStream(main);
        using var calls = new MemoryStream([0, 0, 0]);
        using var control = new MemoryStream([0, 0x80, 0, 0, 0]);
        using var decoder = new Bcj2DecoderStream([input, calls, Stream.Null, control]);
        Assert.Equal(80, decoder.Read(new byte[80], 0, 80));
        Assert.Equal(80, input.Position);
        Assert.Equal(0, calls.Position);
        Assert.Throws<IncompleteArchiveException>(() => decoder.ReadByte());
    }

    [Fact]
    public void RiscV_Branch_Position_Is_Independent_Of_Array_Offset()
    {
        byte[] packed = [0xef, 0, 0, 0, 0, 0, 0, 0];
        using var decoder = new BCJFilterRISCV(false, new MemoryStream(packed));
        var output = new byte[packed.Length + 3];
        Assert.Equal(packed.Length, decoder.Read(output, 3, packed.Length));
        Assert.Equal(packed, output.AsSpan(3).ToArray());
    }

#if !LEGACY_DOTNET
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(17)]
    public void Bcj_Span_Reads_Preserve_Split_Instructions_And_Guards(int length)
    {
        byte[] packed = [0x90, 0xe8, 6, 0, 0, 0, 0xe9, 11, 0, 0, 0, 0xe8, 1, 2];
        byte[] expected = [0x90, 0xe8, 0, 0, 0, 0, 0xe9, 0, 0, 0, 0, 0xe8, 1, 2];
        using var filter = new BCJFilter(false, new MemoryStream(packed));
        Span<byte> buffer = stackalloc byte[19];
        buffer.Fill(0xcc);
        using var output = new MemoryStream();
        int read;
        while ((read = filter.Read(buffer.Slice(1, length))) > 0)
        {
            output.Write(buffer.Slice(1, read));
            Assert.Equal(0, filter.Read(Span<byte>.Empty));
            Assert.Equal(0xcc, buffer[0]);
            Assert.Equal(0xcc, buffer[length + 1]);
        }
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void Bcj2_Span_Reads_Resume_Across_Converted_Address()
    {
        using var decoder = new Bcj2DecoderStream([
            new MemoryStream([0xe8, 0x90]),
            new MemoryStream([0, 0, 0, 6]),
            Stream.Null,
            new MemoryStream([0, 0x80, 0, 0, 0]),
        ]);
        Span<byte> output = stackalloc byte[6];
        Assert.Equal(2, decoder.Read(output.Slice(0, 2)));
        Assert.Equal(0, decoder.Read(Span<byte>.Empty));
        Assert.Equal(4, decoder.Read(output.Slice(2)));
        Assert.Equal(0, decoder.Read(output));
        Assert.Equal(new byte[] { 0xe8, 1, 0, 0, 0, 0x90 }, output.ToArray());
    }
#endif

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(31)]
    [InlineData(8191)]
    public void X86_Filter_Finds_Dense_And_Distant_Branches_And_Leaves_The_Tail(int prefix)
    {
        var data = new byte[prefix + 14];
        byte[] instructions = [0xe8, 0, 0, 0, 0, 0xe9, 0, 0, 0, 0, 0xe8, 1, 2, 3];
        instructions.CopyTo(data, prefix);
        var original = (byte[])data.Clone();
        using var output = new MemoryStream();
        using var encoder = new BCJFilter(true, output);
        encoder.Write(data, 0, data.Length);
        Assert.Equal(
            prefix + 5,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(prefix + 1))
        );
        Assert.Equal(
            prefix + 10,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(prefix + 6))
        );
        uint state = 0;
        BranchExecFilter.X86Converter(data, 0, ref state);
        Assert.Equal(original, data);
    }

#if !LEGACY_DOTNET
    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(4096)]
    public async Task Bcj_Transforms_NonArray_Slices_Across_Short_Reads(int size)
    {
        var bytes = new byte[8195];
        new Random(42).NextBytes(bytes);
        // Place a relative call across a read boundary.
        new byte[] { 0xe8, 1, 0, 0, 0 }.CopyTo(bytes, 4094);
        using var source = new MemoryStream(bytes);
        using var reference = new BCJFilter(false, source);
        using var expected = new MemoryStream();
        reference.CopyTo(expected);

        using var input = new DelayedInput(bytes);
        using var filter = new BCJFilter(false, input);
        var output = new byte[bytes.Length + 2];
        using var manager = new NonArrayMemory(output);
        var total = 0;
        while (total < bytes.Length)
        {
            var slice = manager.Memory.Slice(1 + total, Math.Min(size, bytes.Length - total));
            var read = await filter.ReadAsync(slice, TestContext.Current.CancellationToken);
            Assert.InRange(read, 1, slice.Length);
            total += read;
        }
        Assert.Equal(0, await filter.ReadAsync(manager.Memory[..1]));
        Assert.Equal(0, output[0]);
        Assert.Equal(0, output[^1]);
        Assert.Equal(expected.ToArray(), output[1..^1]);
    }
#endif

    [Fact]
    public async Task BitReaders_Refill_In_Their_Own_Bit_Order()
    {
        using var msb = new MemoryStream([0x81, 0x42, 0x07]);
        using var lsb = new MemoryStream(msb.ToArray());
        var arj = new ArjReader(msb);
        var squeezed = new SqueezedReader(lsb);
        var canceled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            arj.ReadBitAsync(canceled).AsTask()
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            squeezed.ReadBitAsync(canceled).AsTask()
        );
        foreach (var value in msb.ToArray())
        {
            for (var bit = 0; bit < 8; bit++)
            {
                Assert.Equal((value >> (7 - bit)) & 1, await arj.ReadBitAsync(default));
                Assert.Equal((value & (1 << bit)) != 0, await squeezed.ReadBitAsync());
            }
        }
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            arj.ReadBitAsync(default).AsTask()
        );
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            squeezed.ReadBitAsync().AsTask()
        );
    }

    [Fact]
    public async Task Rle90_Invalid_Array_Range_Returns_A_Faulted_Task()
    {
        using var reader = new RunLength90Stream(Stream.Null, 0);
        var missing = reader.ReadAsync(null!, 0, 1, default);
        var invalid = reader.ReadAsync(new byte[2], 1, int.MaxValue, default);
        await Assert.ThrowsAsync<ArgumentNullException>(() => missing);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => invalid);
    }

    [Fact]
    public async Task Rle90_Resumes_Repeats_Without_Reading_The_Next_Entry()
    {
        using var input = new MemoryStream([7, 0x90, 4, 0x90, 0, 8, 99]);
        using var reader = new RunLength90Stream(input, 6);
        var output = new byte[6];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync(output, 0, 2, new CancellationToken(true))
        );
        Assert.Equal(2, await reader.ReadAsync(output, 0, 2, default));
        Assert.Equal(4, await reader.ReadAsync(output, 2, 4, default));
        Assert.Equal(new byte[] { 7, 7, 7, 7, 0x90, 8 }, output);
        Assert.Equal(0, await reader.ReadAsync(output, 0, 1, default));
        Assert.Equal(99, input.ReadByte());
    }

    [Fact]
    public async Task PpmdH_Normalization_Zero_Pads_After_The_Last_Byte()
    {
        using var input = new MemoryStream([0, 0, 0, 0, 0x7f]);
        var coder = new RangeCoder(input);
        // A 16-bit shift forces two refills, the second at EOF.
        coder.GetCurrentShiftCount(16);
        await coder.AriDecNormalizeAsync();
        Assert.Equal(0x7f00L, coder.GetCurrentShiftCount(31));
    }

#if !LEGACY_DOTNET
    [Fact]
    public async Task BitReaders_Resume_After_Suspended_Cancellation_And_Refills()
    {
        byte[] data = [0x81, 0x42, 0x07, 0xFA];
        using var msb = new DelayedInput(data);
        using var lsb = new DelayedInput(data);
        var arj = new ArjReader(msb);
        var squeezed = new SqueezedReader(lsb);
        var canceled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            arj.ReadBitsAsync(16, canceled).AsTask()
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            squeezed.ReadBitAsync(canceled).AsTask()
        );

        Assert.Equal(0x8142, await arj.ReadBitsAsync(16, default));
        Assert.Equal(0x07FA, await arj.ReadBitsAsync(16, default));
        foreach (byte value in data)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                Assert.Equal((value & (1 << bit)) != 0, await squeezed.ReadBitAsync());
            }
        }
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            arj.ReadBitsAsync(1, default).AsTask()
        );
        await Assert.ThrowsAsync<IncompleteArchiveException>(() =>
            squeezed.ReadBitAsync().AsTask()
        );
    }

    [Fact]
    public async Task PpmdH_Suspended_Normalization_Preserves_Byte_Order_And_Eof()
    {
        using var input = new DelayedInput([0, 0, 0, 0, 1, 2, 3]);
        var coder = new RangeCoder(input);
        coder.GetCurrentShiftCount(16);
        await coder.AriDecNormalizeAsync();
        coder.GetCurrentShiftCount(16);
        await coder.AriDecNormalizeAsync();
        Assert.Equal(0x01020300L, coder.GetCurrentShiftCount(31));
    }

    private sealed class DerivedRle90() : RunLength90Stream(Stream.Null, 0)
    {
        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            buffer[offset] = 42;
            return Task.FromResult(1);
        }
    }

    [Fact]
    public async Task Rle90_Memory_Respects_Derived_Array_Override()
    {
        using var reader = new DerivedRle90();
        var output = new byte[3];
        Assert.Equal(1, await reader.ReadAsync(output.AsMemory(1, 1), default));
        Assert.Equal(new byte[] { 0, 42, 0 }, output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rle90_Memory_Resumes_Across_Sliced_Reads(bool nonArray)
    {
        using var input = new DelayedInput([7, 0x90, 5, 0x90, 0, 8, 99]);
        using var reader = new RunLength90Stream(input, 6);
        var output = new byte[10];
        output.AsSpan().Fill(42);
        using var owner = new NonArrayMemory(output);
        var buffer = (nonArray ? owner.Memory : output.AsMemory()).Slice(1, 8);
        Assert.Equal(0, await reader.ReadAsync(Memory<byte>.Empty, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync(buffer, new CancellationToken(true)).AsTask()
        );
        Assert.Equal(0, input.Position);
        Assert.Equal(2, await reader.ReadAsync(buffer.Slice(0, 2), default));
        Assert.Equal(2, await reader.ReadAsync(output, 3, 2, default));
        Assert.Equal(3, await reader.ReadAsync(buffer.Slice(4), default));
        Assert.Equal(0, await reader.ReadAsync(buffer, default));
        Assert.Equal(new byte[] { 42, 7, 7, 7, 7, 7, 0x90, 8, 42, 42 }, output);
        Assert.Equal(99, input.ReadByte());
    }

    private sealed class DelayedInput(byte[] bytes) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer.Span);
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer, offset, count);
        }
    }

    private sealed class NonArrayMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }
#endif
}
