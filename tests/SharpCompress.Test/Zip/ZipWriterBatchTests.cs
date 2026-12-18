using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Zip;
using Xunit;
#if !LEGACY_DOTNET
using Bcl = System.IO.Compression;
#endif

namespace SharpCompress.Test.Zip;

public class ZipWriterBatchTests
{
    private static readonly DateTime Modified = new(2024, 1, 1);

#if !LEGACY_DOTNET
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NonArray_Payload_Matches_Array_Crc_And_Descriptor(bool forwardOnly)
    {
        var bytes = new byte[1026];
        new Random(42).NextBytes(bytes);
        using var memory = new NonArrayMemory(bytes);
        using var output = new MemoryStream();
        using var expected = new MemoryStream();
        using var target = forwardOnly ? new ForwardOnlyStream(output) : (Stream)output;
        using var reference = forwardOnly ? new ForwardOnlyStream(expected) : (Stream)expected;
        var settings = new ZipWriterOptions(CompressionType.Deflate) { UseZip64 = true };
        var options = new ZipWriterEntryOptions { ModificationDateTime = Modified };
        using (var writer = new ZipWriter(reference, settings))
        using (var entry = writer.WriteToStream("file", options))
        {
            entry.Write(bytes, 1, 1024);
        }
        await using (var writer = new ZipWriter(target, settings))
        await using (var entry = writer.WriteToStream("file", options))
        {
            await entry.WriteAsync(memory.Memory.Slice(1, 1024));
        }
        Assert.Equal(expected.ToArray(), output.ToArray());
    }

    private sealed class NonArrayMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }
#endif

    [Fact]
    public async Task Zip64_Patch_Follows_The_Entire_Maximum_Length_Name()
    {
        var name = new string('n', ushort.MaxValue);
        using var output = new MemoryStream();
        using var payload = new MemoryStream(new byte[] { 1, 2, 3 });
        await using (
            var writer = new ZipWriter(
                output,
                new ZipWriterOptions(CompressionType.None)
                {
                    UseZip64 = true,
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            await writer.WriteAsync(name, payload, Modified);
        }
        var bytes = output.ToArray();
        var extra = 30 + name.Length;
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(extra)));
        Assert.Equal(3UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(extra + 4)));
        Assert.Equal(3UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(extra + 12)));
        Assert.Equal(name, System.Text.Encoding.ASCII.GetString(bytes, 30, name.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Async_Batches_Match_Sync_Headers_And_Directory(bool forwardOnly)
    {
        using var expected = new MemoryStream();
        using var actual = new MemoryStream();
        using var syncOutput = forwardOnly ? new ForwardOnlyStream(expected) : (Stream)expected;
        using var asyncOutput = new BatchOutput(
            forwardOnly ? new ForwardOnlyStream(actual) : actual
        );
        var settings = new ZipWriterOptions(CompressionType.None)
        {
            UseZip64 = true,
            LeaveStreamOpen = true,
        };
        using (var sync = new ZipWriter(syncOutput, settings))
        await using (var writer = new ZipWriter(asyncOutput, settings))
        {
            for (var i = 0; i < 512; i++)
            {
                var name = i == 100 ? new string('x', 8192) : $"file-{i}";
                var options = new ZipWriterEntryOptions
                {
                    ModificationDateTime = Modified,
                    EntryComment = new string('c', i == 200 ? 60000 : 128),
                };
                using var payload = new MemoryStream(new byte[] { (byte)i });
                sync.Write(name, payload, options);
                payload.Position = 0;
                await writer.WriteAsync(name, payload, options);
            }
            asyncOutput.Finalizing = true;
        }
        Assert.True(asyncOutput.Writes > 1);
        Assert.InRange(asyncOutput.LargestWrite, 1, 64 * 1024);
        Assert.Equal(expected.ToArray(), actual.ToArray());
#if !LEGACY_DOTNET
        actual.Position = 0;
        using var archive = new Bcl.ZipArchive(actual, Bcl.ZipArchiveMode.Read);
        Assert.Equal(512, archive.Entries.Count);
        using var last = archive.Entries[511].Open();
        Assert.Equal(255, last.ReadByte());
        Assert.Equal(-1, last.ReadByte());
#endif
    }

    [Fact]
    public async Task Failed_Directory_Batch_Is_Not_Retried_On_Dispose()
    {
        using var bytes = new MemoryStream();
        using var output = new BatchOutput(bytes) { FailOnSecondWrite = true };
        var writer = new ZipWriter(
            output,
            new ZipWriterOptions(CompressionType.None) { LeaveStreamOpen = true }
        );
        for (var i = 0; i < 8; i++)
        {
            await writer.WriteDirectoryAsync(new string('x', 10000) + i, Modified);
        }
        output.Finalizing = true;
        await Assert.ThrowsAsync<IOException>(async () => await writer.DisposeAsync());
        var length = bytes.Length;
        await writer.DisposeAsync();
        Assert.Equal(length, bytes.Length);
        Assert.Equal(2, output.Writes);
        Assert.True(bytes.CanWrite);
    }

    private sealed class BatchOutput(Stream destination)
        : AsyncOnlyStream(destination, disposeStream: false)
    {
        public bool Finalizing { get; set; }
        public bool FailOnSecondWrite { get; set; }
        public int Writes { get; private set; }
        public int LargestWrite { get; private set; }

        private async Task BeforeWrite(int length)
        {
            if (Finalizing)
            {
                LargestWrite = Math.Max(LargestWrite, length);
                await Task.Yield();
                if (++Writes == 2 && FailOnSecondWrite)
                {
                    throw new IOException("injected write failure");
                }
            }
        }

        public override async Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            await BeforeWrite(count);
            await base.WriteAsync(buffer, offset, count, cancellationToken);
        }

#if !LEGACY_DOTNET
        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            await BeforeWrite(buffer.Length);
            await base.WriteAsync(buffer, cancellationToken);
        }
#endif
    }
}
