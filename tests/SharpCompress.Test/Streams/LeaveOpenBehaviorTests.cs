using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

public class LeaveOpenBehaviorTests
{
    private static byte[] CreateTestData() =>
        Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");

    [Fact]
    public void BZip2Stream_Compress_LeaveOpen_False()
    {
        using var innerStream = new TestStream(new MemoryStream());
        using (var bzip2 = BZip2Stream.Create(innerStream, CompressionMode.Compress, false, false))
        {
            bzip2.Write(CreateTestData(), 0, CreateTestData().Length);
            bzip2.Finish();
        }

        Assert.True(innerStream.IsDisposed, "Inner stream should be disposed when leaveOpen=false");
    }

    [Fact]
    public void BZip2Stream_Compress_LeaveOpen_True()
    {
        using var innerStream = new TestStream(new MemoryStream());
        byte[] compressed;
        using (
            var bzip2 = BZip2Stream.Create(
                innerStream,
                CompressionMode.Compress,
                false,
                leaveOpen: true
            )
        )
        {
            bzip2.Write(CreateTestData(), 0, CreateTestData().Length);
            bzip2.Finish();
        }

        Assert.False(
            innerStream.IsDisposed,
            "Inner stream should NOT be disposed when leaveOpen=true"
        );

        // Should be able to read the compressed data
        innerStream.Position = 0;
        compressed = new byte[innerStream.Length];
        innerStream.Read(compressed, 0, compressed.Length);
        Assert.True(compressed.Length > 0);
    }

    [Fact]
    public void BZip2Stream_Decompress_LeaveOpen_False()
    {
        // First compress some data
        var memStream = new MemoryStream();
        using (var bzip2 = BZip2Stream.Create(memStream, CompressionMode.Compress, false, true))
        {
            bzip2.Write(CreateTestData(), 0, CreateTestData().Length);
            bzip2.Finish();
        }

        memStream.Position = 0;
        using var innerStream = new TestStream(memStream);
        var decompressed = new byte[CreateTestData().Length];

        using (
            var bzip2 = BZip2Stream.Create(
                innerStream,
                CompressionMode.Decompress,
                false,
                leaveOpen: false
            )
        )
        {
            bzip2.Read(decompressed, 0, decompressed.Length);
        }

        Assert.True(innerStream.IsDisposed, "Inner stream should be disposed when leaveOpen=false");
        Assert.Equal(CreateTestData(), decompressed);
    }

    [Fact]
    public void BZip2Stream_Decompress_LeaveOpen_True()
    {
        // First compress some data
        var memStream = new MemoryStream();
        using (var bzip2 = BZip2Stream.Create(memStream, CompressionMode.Compress, false, true))
        {
            bzip2.Write(CreateTestData(), 0, CreateTestData().Length);
            bzip2.Finish();
        }

        memStream.Position = 0;
        using var innerStream = new TestStream(memStream);
        var decompressed = new byte[CreateTestData().Length];

        using (
            var bzip2 = BZip2Stream.Create(
                innerStream,
                CompressionMode.Decompress,
                false,
                leaveOpen: true
            )
        )
        {
            bzip2.Read(decompressed, 0, decompressed.Length);
        }

        Assert.False(
            innerStream.IsDisposed,
            "Inner stream should NOT be disposed when leaveOpen=true"
        );
        Assert.Equal(CreateTestData(), decompressed);

        // Should still be able to use the stream
        innerStream.Position = 0;
        Assert.True(innerStream.CanRead);
    }

    [Fact]
    public void LZipStream_Compress_LeaveOpen_False()
    {
        using var innerStream = new TestStream(new MemoryStream());
        using (
            var lzip = LZipStream.Create(innerStream, CompressionMode.Compress, leaveOpen: false)
        )
        {
            lzip.Write(CreateTestData(), 0, CreateTestData().Length);
            lzip.Finish();
        }

        Assert.True(innerStream.IsDisposed, "Inner stream should be disposed when leaveOpen=false");
    }

    [Fact]
    public void LZipStream_Compress_LeaveOpen_True()
    {
        using var innerStream = new TestStream(new MemoryStream());
        byte[] compressed;
        using (var lzip = LZipStream.Create(innerStream, CompressionMode.Compress, leaveOpen: true))
        {
            lzip.Write(CreateTestData(), 0, CreateTestData().Length);
            lzip.Finish();
        }

        Assert.False(
            innerStream.IsDisposed,
            "Inner stream should NOT be disposed when leaveOpen=true"
        );

        // Should be able to read the compressed data
        innerStream.Position = 0;
        compressed = new byte[innerStream.Length];
        innerStream.Read(compressed, 0, compressed.Length);
        Assert.True(compressed.Length > 0);
    }

    [Fact]
    public void LZipStream_Decompress_LeaveOpen_False()
    {
        // First compress some data
        var memStream = new MemoryStream();
        using (var lzip = LZipStream.Create(memStream, CompressionMode.Compress, true))
        {
            lzip.Write(CreateTestData(), 0, CreateTestData().Length);
            lzip.Finish();
        }

        memStream.Position = 0;
        using var innerStream = new TestStream(memStream);
        var decompressed = new byte[CreateTestData().Length];

        using (
            var lzip = LZipStream.Create(innerStream, CompressionMode.Decompress, leaveOpen: false)
        )
        {
            lzip.Read(decompressed, 0, decompressed.Length);
        }

        Assert.True(innerStream.IsDisposed, "Inner stream should be disposed when leaveOpen=false");
        Assert.Equal(CreateTestData(), decompressed);
    }

    [Fact]
    public void LZipStream_Decompress_LeaveOpen_True()
    {
        // First compress some data
        var memStream = new MemoryStream();
        using (var lzip = LZipStream.Create(memStream, CompressionMode.Compress, true))
        {
            lzip.Write(CreateTestData(), 0, CreateTestData().Length);
            lzip.Finish();
        }

        memStream.Position = 0;
        using var innerStream = new TestStream(memStream);
        var decompressed = new byte[CreateTestData().Length];

        using (
            var lzip = LZipStream.Create(innerStream, CompressionMode.Decompress, leaveOpen: true)
        )
        {
            lzip.Read(decompressed, 0, decompressed.Length);
        }

        Assert.False(
            innerStream.IsDisposed,
            "Inner stream should NOT be disposed when leaveOpen=true"
        );
        Assert.Equal(CreateTestData(), decompressed);

        // Should still be able to use the stream
        innerStream.Position = 0;
        Assert.True(innerStream.CanRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeflateStream_Compress_LeaveOpen_True_Writes_Final_Block(bool async)
    {
        using var innerStream = new TestStream(new MemoryStream());
        var deflate = new DeflateStream(
            innerStream,
            CompressionMode.Compress,
            CompressionLevel.Default,
            leaveOpen: true
        );
        var data = CreateTestData();
        if (async)
        {
            await deflate.WriteAsync(data, 0, data.Length);
            await deflate.DisposeAsync();
        }
        else
        {
            deflate.Write(data, 0, data.Length);
            deflate.Dispose();
        }

        Assert.False(
            innerStream.IsDisposed,
            "Inner stream should NOT be disposed when leaveOpen=true"
        );
        Assert.True(innerStream.Length > 0);

        innerStream.Position = 0;
        using var decompressor = new System.IO.Compression.DeflateStream(
            innerStream,
            System.IO.Compression.CompressionMode.Decompress,
            leaveOpen: true
        );
        using var decompressed = new MemoryStream();
        decompressor.CopyTo(decompressed);
        Assert.Equal(data, decompressed.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ZlibStream_Compress_Honors_LeaveOpen(bool leaveOpen, bool async)
    {
        var data = CreateTestData();
        var output = new MemoryStream();
        using var innerStream = new TestStream(output);
        var zlib = new ZlibStream(
            innerStream,
            CompressionMode.Compress,
            CompressionLevel.Default,
            leaveOpen
        );
        zlib.Write(data, 0, data.Length);
        if (async)
        {
            await zlib.DisposeAsync();
        }
        else
        {
            zlib.Dispose();
        }

        Assert.Equal(!leaveOpen, innerStream.IsDisposed);

        // ToArray works on a closed MemoryStream. Decompressing checks the final block and Adler32.
        using var zlibReader = new ZlibStream(
            new MemoryStream(output.ToArray()),
            CompressionMode.Decompress
        );
        using var decompressed = new MemoryStream();
        zlibReader.CopyTo(decompressed);
        Assert.Equal(data, decompressed.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ZlibStream_Decompress_Honors_LeaveOpen(bool leaveOpen, bool async)
    {
        var data = CreateTestData();
        var compressed = new MemoryStream();
        using (var writer = new ZlibStream(compressed, CompressionMode.Compress))
        {
            writer.Write(data, 0, data.Length);
        }

        using var innerStream = new TestStream(new MemoryStream(compressed.ToArray()));
        var zlib = new ZlibStream(
            innerStream,
            CompressionMode.Decompress,
            CompressionLevel.Default,
            leaveOpen
        );
        using var decompressed = new MemoryStream();
        zlib.CopyTo(decompressed);
        if (async)
        {
            await zlib.DisposeAsync();
        }
        else
        {
            zlib.Dispose();
        }

        Assert.Equal(!leaveOpen, innerStream.IsDisposed);
        Assert.Equal(data, decompressed.ToArray());
    }
}
