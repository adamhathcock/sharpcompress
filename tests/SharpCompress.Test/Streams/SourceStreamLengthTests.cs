using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using SharpCompress.Common;
using SharpCompress.IO;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Streams;

/// <summary>
/// SourceStream bounds every read by the current part's length; reading Stream.Length can be a
/// system call per access (fstat for a FileStream on Unix), so each part's length must be read once.
/// </summary>
public class SourceStreamLengthTests
{
    private const int ChunkSize = 7;

    private static readonly byte[] Data = Enumerable
        .Range(0, 1000)
        .Select(i => (byte)(i % 251))
        .ToArray();

    [Fact]
    public void Seek_Indexes_Only_Visited_Parts_And_Prefers_Earlier_Boundaries()
    {
        var parts = new[]
        {
            new MemoryStream(new byte[] { 1, 2 }),
            new MemoryStream(),
            new MemoryStream(new byte[] { 3, 4 }),
            new MemoryStream(new byte[] { 5 }),
        };
        var loads = 0;
        using var source = new SourceStream(
            parts[0],
            i =>
            {
                loads++;
                return i < parts.Length ? parts[i] : null;
            },
            new ReaderOptions()
        );
        Assert.Equal(3, source.Seek(3, SeekOrigin.Begin));
        Assert.Equal(2, loads);
        Assert.Equal(4, source.Length);
        Assert.Equal(4, source.ReadByte());
        Assert.Equal(5, source.Seek(1, SeekOrigin.Current));
        Assert.Equal(3, loads);
        Assert.Equal(2, source.Seek(-3, SeekOrigin.End));
        Assert.Same(parts[0], ((IStreamStack)source).BaseStream());
        Assert.Equal(3, source.ReadByte());
        Assert.Equal(4, source.Seek(4, SeekOrigin.Begin));
        Assert.Same(parts[2], ((IStreamStack)source).BaseStream());
        source.IsVolumes = true;
        source.SetStream(3);
        Assert.Equal(0, source.Seek(0, SeekOrigin.Begin));
        Assert.Equal(1, source.Length);
        Assert.Equal(5, source.ReadByte());
        source.IsVolumes = false;
        Assert.Equal(3, source.Seek(3, SeekOrigin.Begin));
        Assert.Equal(4, source.ReadByte());
        Assert.Throws<ArchiveOperationException>(() => source.Seek(6, SeekOrigin.Begin));
        Assert.Equal(1, source.Seek(1, SeekOrigin.Begin));
        Assert.Equal(2, source.ReadByte());
    }

    [Fact]
    public void Seek_Does_Not_Index_Past_Consecutive_Empty_Parts()
    {
        using var source = new SourceStream(
            new MemoryStream(),
            i => i == 1 ? new MemoryStream() : null,
            new ReaderOptions()
        );
        Assert.Throws<ArchiveOperationException>(() => source.Seek(1, SeekOrigin.Begin));
        Assert.Throws<ArchiveOperationException>(() => source.Seek(1, SeekOrigin.Begin));
        Assert.Equal(0, source.Seek(0, SeekOrigin.Begin));
    }

    [Fact]
    public void ReadByte_Crosses_Empty_Parts_And_Stops_At_Eof()
    {
        using var first = new MemoryStream(new byte[] { 255 });
        using var empty = new MemoryStream();
        using var last = new MemoryStream(new byte[] { 0 });
        using var source = new SourceStream(
            first,
            i =>
                i switch
                {
                    1 => empty,
                    2 => last,
                    _ => null,
                },
            ReaderOptions.ForExternalStream
        );
        Assert.Equal(255, source.ReadByte());
        Assert.Equal(0, source.ReadByte());
        Assert.Equal(-1, source.ReadByte());
        Assert.Equal(2, source.Position);
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void ReadByte_Warmed_Loop_Does_Not_Allocate()
    {
        using var part = new MemoryStream(Data);
        using var source = new SourceStream(part, _ => null, ReaderOptions.ForExternalStream);
        source.ReadByte();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var sum = 0;
        for (var i = 1; i < Data.Length; i++)
        {
            sum += source.ReadByte();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(Data.Sum(b => (int)b), sum);
        Assert.Equal(0, allocated);
    }
#endif

    [Fact]
    public void Read_SinglePart_ReadsLengthOnce()
    {
        var part = new LengthCountingStream(Data);
        using var source = new SourceStream(part, _ => null, ReaderOptions.ForExternalStream);

        var read = ReadAll(source);

        read.Should().Equal(Data);
        part.LengthReads.Should().Be(1);
    }

    [Fact]
    public async Task ReadAsync_SinglePart_ReadsLengthOnce()
    {
        var part = new LengthCountingStream(Data);
        using var source = new SourceStream(part, _ => null, ReaderOptions.ForExternalStream);

        var read = await ReadAllAsync(source, useMemory: false);

        read.Should().Equal(Data);
        part.LengthReads.Should().Be(1);
    }

#if !LEGACY_DOTNET
    private sealed class ShortSpanPart(byte[] data) : MemoryStream(data, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Expected direct span access.");

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || Position == Length)
            {
                return 0;
            }
            buffer[0] = (byte)ReadByte();
            return 1;
        }
    }

    [Fact]
    public void ReadSpan_Crosses_Empty_Parts_And_Preserves_Slices()
    {
        using var first = new ShortSpanPart([1, 2]);
        using var empty = new ShortSpanPart([]);
        using var last = new ShortSpanPart([3, 4]) { Position = 1 };
        using var source = new SourceStream(
            first,
            i =>
                i switch
                {
                    1 => empty,
                    2 => last,
                    _ => null,
                },
            ReaderOptions.ForExternalStream
        );
        Span<byte> output = stackalloc byte[6];
        output.Fill(99);
        Assert.Equal(2, source.Read(output.Slice(1, 2)));
        Assert.Equal(0, source.Read(Span<byte>.Empty));
        Assert.Single(source.Streams);
        Assert.Equal(2, source.Read(output.Slice(3)));
        Assert.Equal(new byte[] { 99, 1, 2, 3, 4, 99 }, output.ToArray());
        Assert.Equal(4, source.Position);
        Assert.Equal(0, source.Read(output));
        source.Position = 1;
        Assert.Equal(3, source.Read(output));
        Assert.Equal(new byte[] { 2, 3, 4 }, output.Slice(0, 3).ToArray());
    }

    [Fact]
    public void ReadSpan_Volume_Mode_Stops_At_Current_Part()
    {
        using var part = new ShortSpanPart([1, 2]);
        using (
            var source = new SourceStream(
                part,
                _ => throw new InvalidOperationException("Unexpected volume load."),
                ReaderOptions.ForExternalStream
            )
            {
                IsVolumes = true,
            }
        )
        {
            Span<byte> output = stackalloc byte[4];
            Assert.Equal(2, source.Read(output));
            Assert.Equal(2, source.Position);
            Assert.Equal(0, source.Read(output));
        }
        Assert.True(part.CanRead);
    }

    private sealed class DerivedSource()
        : SourceStream(Stream.Null, _ => null, ReaderOptions.ForExternalStream)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer[offset] = 42;
            return 1;
        }
    }

    [Fact]
    public void ReadSpan_Respects_Derived_Array_Override()
    {
        using var source = new DerivedSource();
        Span<byte> buffer = stackalloc byte[1];
        Assert.Equal(1, source.Read(buffer));
        Assert.Equal(42, buffer[0]);
    }

    [Fact]
    public async Task ReadAsyncMemory_SinglePart_ReadsLengthOnce()
    {
        var part = new LengthCountingStream(Data);
        using var source = new SourceStream(part, _ => null, ReaderOptions.ForExternalStream);

        var read = await ReadAllAsync(source, useMemory: true);

        read.Should().Equal(Data);
        part.LengthReads.Should().Be(1);
    }

    [Fact]
    public async Task ReadAsyncMemory_ResumesAcrossPartsAndStopsAtSubstreamBoundary()
    {
        using var first = new SuspendedReadStream(Data.Take(400).ToArray());
        using var second = new SuspendedReadStream(Data.Skip(400).ToArray());
        using var source = new SourceStream(
            first,
            i => i == 1 ? second : null,
            ReaderOptions.ForExternalStream
        );
        using var limited = new ReadOnlySubStream(source, 450);

        var read = await ReadAllAsync(limited, useMemory: true);

        read.Should().Equal(Data.Take(450));
        limited.Position.Should().Be(450);
        source.ReadByte().Should().Be(Data[450]);
    }

    private sealed class SuspendedReadStream(byte[] data) : MemoryStream(data, writable: false)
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
    }
#endif

    [Fact]
    public void Read_MultipleParts_ReadsEachLengthOnce()
    {
        var first = new LengthCountingStream(Data.Take(400).ToArray());
        var second = new LengthCountingStream(Data.Skip(400).ToArray());
        using var source = new SourceStream(
            first,
            i => i == 1 ? second : null,
            ReaderOptions.ForExternalStream
        );

        var read = ReadAll(source);

        read.Should().Equal(Data);
        first.LengthReads.Should().Be(1);
        second.LengthReads.Should().Be(1);
    }

    [Fact]
    public void LengthAndSeek_MultipleParts_ReadEachLengthOnce()
    {
        var first = new LengthCountingStream(Data.Take(400).ToArray());
        var second = new LengthCountingStream(Data.Skip(400).ToArray());
        using var source = new SourceStream(
            first,
            i => i == 1 ? second : null,
            ReaderOptions.ForExternalStream
        );
        source.LoadAllParts();

        var length = source.Length;
        source.Seek(600, SeekOrigin.Begin);
        var afterBoundary = source.ReadByte();
        source.Seek(-10, SeekOrigin.End);
        var nearEnd = source.ReadByte();
        source.Seek(100, SeekOrigin.Begin);
        var beforeBoundary = source.ReadByte();

        length.Should().Be(Data.Length);
        source.Length.Should().Be(Data.Length);
        afterBoundary.Should().Be(Data[600]);
        nearEnd.Should().Be(Data[Data.Length - 10]);
        beforeBoundary.Should().Be(Data[100]);
        first.LengthReads.Should().Be(1);
        second.LengthReads.Should().Be(1);
    }

    private static byte[] ReadAll(Stream source)
    {
        using var result = new MemoryStream();
        var buffer = new byte[ChunkSize];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    private static async Task<byte[]> ReadAllAsync(Stream source, bool useMemory)
    {
        using var result = new MemoryStream();
        var buffer = new byte[ChunkSize];
        while (true)
        {
#if !LEGACY_DOTNET
            var read = useMemory
                ? await source.ReadAsync(buffer.AsMemory())
                : await source.ReadAsync(buffer, 0, buffer.Length);
#else
            var read = await source.ReadAsync(buffer, 0, buffer.Length);
#endif
            if (read == 0)
            {
                return result.ToArray();
            }
            result.Write(buffer, 0, read);
        }
    }

    private sealed class LengthCountingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public int LengthReads { get; private set; }

        public override long Length
        {
            get
            {
                LengthReads++;
                return base.Length;
            }
        }
    }
}
