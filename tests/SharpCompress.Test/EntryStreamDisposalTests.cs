using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using Xunit;

namespace SharpCompress.Test;

public class EntryStreamDisposalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Failed_Read_Or_Drain_Preserves_First_Error_And_Releases_Stream(
        bool useAsync,
        bool readFirst
    )
    {
        using var reader = new TarReader(
            Stream.Null,
            ReaderOptions.ForExternalStream,
            CompressionType.None
        );
        var source = new FailedStream();
        var entry = new EntryStream(reader, source);

        async Task Read()
        {
            if (useAsync)
            {
                await entry.ReadAsync(new byte[1], 0, 1, TestContext.Current.CancellationToken);
            }
            else
            {
                entry.ReadByte();
            }
        }

        async Task Close()
        {
            if (useAsync)
            {
                await entry.DisposeAsync();
            }
            else
            {
                entry.Dispose();
            }
        }

        if (readFirst)
        {
            Assert.Same(source.Error, await Assert.ThrowsAsync<IOException>(Read));
            await Close();
        }
        else
        {
            Assert.Same(source.Error, await Assert.ThrowsAsync<IOException>(Close));
        }
        await Close();
        Assert.Equal(1, source.Reads);
        Assert.Equal(1, source.Disposals);
        Assert.True(reader.Cancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wrapped_Fault_Prevents_Drain_And_Leaves_Source_Open(bool useAsync)
    {
        using var reader = new TarReader(
            Stream.Null,
            ReaderOptions.ForExternalStream,
            CompressionType.None
        );
        using var source = new FailedStream { FailOnDispose = false };
        var wrapper = SharpCompressStream.CreateNonDisposing(new ReadOnlySubStream(source, 10));
        var entry = new EntryStream(reader, wrapper);
        if (useAsync)
        {
            await Assert.ThrowsAsync<IOException>(() => entry.SkipEntryAsync().AsTask());
            await entry.DisposeAsync();
        }
        else
        {
            Assert.Throws<IOException>(() => entry.SkipEntry());
            entry.Dispose();
        }
        Assert.True(reader.Cancelled);
        Assert.Equal(1, source.Reads);
        Assert.Equal(0, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Read_Does_Not_Prevent_Drain(bool useAsync)
    {
        using var reader = new TarReader(
            Stream.Null,
            ReaderOptions.ForExternalStream,
            CompressionType.None
        );
        using var source = new MemoryStream(new byte[10]);
        var entry = new EntryStream(reader, new ReadOnlySubStream(source, 5));
        if (useAsync)
        {
            Assert.Equal(0, await entry.ReadAsync(Array.Empty<byte>(), 0, 0));
#if !LEGACY_DOTNET
            Assert.Equal(0, await entry.ReadAsync(Memory<byte>.Empty));
#endif
            await entry.DisposeAsync();
        }
        else
        {
            Assert.Equal(0, entry.Read(Array.Empty<byte>(), 0, 0));
            entry.Dispose();
        }
        Assert.Equal(5, source.Position);
        Assert.False(reader.Cancelled);
    }

    private sealed class FailedStream : Stream, IFaultableStream
    {
        public IOException Error { get; } = new("read failed");
        public int Reads { get; private set; }
        public int Disposals { get; private set; }
        public bool FailOnDispose { get; set; } = true;
        public bool IsFaulted => Reads > 0;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Reads++;
            throw Error;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            Reads++;
            return Task.FromException<int>(Error);
        }

        protected override void Dispose(bool disposing)
        {
            Disposals++;
            base.Dispose(disposing);
            if (FailOnDispose)
            {
                throw new InvalidOperationException("cleanup failed");
            }
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
