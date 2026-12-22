using System;
using System.IO;
using SharpCompress.Compressors;
using SharpCompress.Compressors.ArcLzw;
using SharpCompress.Compressors.Explode;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Reduce;
using SharpCompress.Compressors.Shrink;
using SharpCompress.IO;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Streams;

/// <summary>
/// Callers probe a stream by catching NotSupportedException, so an operation that a stream
/// does not support must not throw NotImplementedException.
/// </summary>
public class UnsupportedStreamOperationTests
{
    [Fact]
    public void LZipStream_Compress_Throws_NotSupported()
    {
        using var stream = LZipStream.Create(new MemoryStream(), CompressionMode.Compress);
        AssertLZipOperationsNotSupported(stream);
    }

    [Fact]
    public void LZipStream_Decompress_Throws_NotSupported()
    {
        var compressed = new MemoryStream();
        using (var writer = LZipStream.Create(compressed, CompressionMode.Compress, true))
        {
            writer.Write(new byte[] { 1, 2, 3 }, 0, 3);
        }
        compressed.Position = 0;

        using var stream = LZipStream.Create(compressed, CompressionMode.Decompress);
        AssertLZipOperationsNotSupported(stream);
        Assert.Equal(1, stream.ReadByte());
    }

    [Fact]
    public void ArcLzwStream_Throws_NotSupported()
    {
        using var stream = new ArcLzwStream(new MemoryStream(), 0);
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        AssertReadOnlyOperationsNotSupported(stream);
    }

    [Fact]
    public void ShrinkStream_Throws_NotSupported()
    {
        using var stream = new ShrinkStream(new MemoryStream(), 0);
        Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        AssertReadOnlyOperationsNotSupported(stream);
    }

    [Fact]
    public void ExplodeStream_Throws_NotSupported()
    {
        // Two complete tables of 64 six-bit codes each.
        using var input = new MemoryStream(
            new byte[] { 0x03, 0xF5, 0xF5, 0xF5, 0xF5, 0x03, 0xF5, 0xF5, 0xF5, 0xF5 }
        );
        using var stream = ExplodeStream.Create(input, input.Length, 1, 0);
        AssertReadOnlyOperationsNotSupported(stream);
    }

    [Fact]
    public void ReduceStream_Throws_NotSupported()
    {
        using var stream = ReduceStream.Create(new MemoryStream(), 0, 0, 1);
        AssertReadOnlyOperationsNotSupported(stream);
    }

    [Fact]
    public void SourceStream_Throws_NotSupported()
    {
        using var stream = new SourceStream(new MemoryStream(), _ => null, new ReaderOptions());
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
    }

    private static void AssertLZipOperationsNotSupported(LZipStream stream)
    {
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
    }

    private static void AssertReadOnlyOperationsNotSupported(Stream stream)
    {
        Assert.Throws<NotSupportedException>(() => stream.Flush());
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
        Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
    }
}
