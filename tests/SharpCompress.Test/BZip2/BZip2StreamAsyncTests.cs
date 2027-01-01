using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.BZip2;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.BZip2;

public class BZip2StreamAsyncTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(255)]
    public async Task BZip2_Async_Reads_Cross_Final_Run_Without_Synchronous_Refill(int repeat)
    {
        using var compressed = new MemoryStream();
        var bytes = new byte[repeat + 3];
        bytes[0] = 1;
        bytes[1] = 2;
        bytes[2] = 3;
        for (var member = 0; member < 2; member++)
        {
            using var writer = new CBZip2OutputStream(compressed, 1, leaveOpen: true);
            writer.Write(bytes, 0, bytes.Length);
        }
        compressed.Position = 0;
        using var input = new AsyncOnlyStream(compressed, disposeStream: false);
        using var reader = await CBZip2InputStream.CreateAsync(input, decompressConcatenated: true);
        var buffer = new byte[9];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadAsync(buffer, 1, 7, new CancellationToken(true))
        );
        using var output = new MemoryStream();
        int read;
        while (
            (read = await reader.ReadAsync(buffer, 1, 7, TestContext.Current.CancellationToken))
            != 0
        )
        {
            output.Write(buffer, 1, read);
        }
        Assert.Equal<byte>([.. bytes, .. bytes], output.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(256)]
    public async Task BZip2_MoveToFront_RoundTrips_Active_Alphabet(int alphabetSize)
    {
        var payload = new byte[120_000];
        new Random(19).NextBytes(payload);
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(payload[i] % alphabetSize);
        }

        using var compressed = new MemoryStream();
        using (var encoder = new CBZip2OutputStream(compressed, 1, leaveOpen: true))
        {
            encoder.Write(payload, 0, payload.Length);
        }
        var bytes = compressed.ToArray();
        using var sync = CBZip2InputStream.Create(new MemoryStream(bytes), false, leaveOpen: false);
        using var syncOutput = new MemoryStream();
        sync.CopyTo(syncOutput);
        Assert.Equal(payload, syncOutput.ToArray());

        using var decoder = await CBZip2InputStream.CreateAsync(
            new MemoryStream(bytes),
            decompressConcatenated: false,
            cancellationToken: CancellationToken.None
        );
        using var output = new MemoryStream();
        await decoder.CopyToAsync(output, 81920, CancellationToken.None);
        Assert.Equal(payload, output.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BZip2_Decodes_Concatenated_Members_With_Different_Block_Sizes(bool useAsync)
    {
        var payload = new byte[220_000];
        new Random(42).NextBytes(payload);
        using var compressed = new MemoryStream();
        using (var encoder = new CBZip2OutputStream(compressed, 9, leaveOpen: true)) { }
        using (var encoder = new CBZip2OutputStream(compressed, 9, leaveOpen: true))
        {
            encoder.Write(payload, 0, 1024);
        }
        using (var encoder = new CBZip2OutputStream(compressed, 1, leaveOpen: true))
        {
            encoder.Write(payload, 1024, payload.Length - 1024);
        }
        compressed.Position = 0;

        var pool = new TrackingBlockIndexPool();
        using var decoded = new MemoryStream();
        using var decoder = useAsync
            ? await CBZip2InputStream.CreateAsync(
                compressed,
                decompressConcatenated: true,
                blockIndexPool: pool
            )
            : CBZip2InputStream.Create(
                compressed,
                decompressConcatenated: true,
                leaveOpen: false,
                blockIndexPool: pool
            );
        if (useAsync)
        {
            await decoder.CopyToAsync(decoded, 81920, CancellationToken.None);
        }
        else
        {
            decoder.CopyTo(decoded);
        }

        Assert.Equal(payload, decoded.ToArray());
        Assert.Equal(2, pool.Rented);
        Assert.Equal(pool.Rented, pool.Returned);
    }

    [Theory]
    [InlineData("\0\0\0", false)]
    [InlineData("\0\0\0", true)]
    [InlineData("BZ2 trailer", false)]
    [InlineData("BZ2 trailer", true)]
    public async Task BZip2_Ignores_Data_After_Concatenated_Members(string trailer, bool useAsync)
    {
        var payload = Encoding.ASCII.GetBytes("BZip2 trailing data test");
        using var compressed = new MemoryStream();
        for (var i = 0; i < 2; i++)
        {
            using var encoder = new CBZip2OutputStream(compressed, leaveOpen: true);
            encoder.Write(payload, 0, payload.Length);
        }
        compressed.Write(Encoding.ASCII.GetBytes(trailer), 0, trailer.Length);
        compressed.Position = 0;

        using var decoded = new MemoryStream();
        using var decoder = useAsync
            ? await CBZip2InputStream.CreateAsync(compressed, decompressConcatenated: true)
            : CBZip2InputStream.Create(compressed, decompressConcatenated: true, leaveOpen: false);
        if (useAsync)
        {
            await decoder.CopyToAsync(decoded, 1024, CancellationToken.None);
        }
        else
        {
            decoder.CopyTo(decoded);
        }

        byte[] expected = [.. payload, .. payload];
        Assert.Equal(expected, decoded.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BZip2_Returns_Block_Index_On_Early_Dispose(bool useAsync, bool leaveOpen)
    {
        using var compressed = new MemoryStream();
        var payload = Encoding.ASCII.GetBytes("BZip2 early disposal test");
        using (var encoder = new CBZip2OutputStream(compressed, leaveOpen: true))
        {
            encoder.Write(payload, 0, payload.Length);
        }
        compressed.Position = 0;

        var pool = new TrackingBlockIndexPool();
        using var decoder = useAsync
            ? await CBZip2InputStream.CreateAsync(
                compressed,
                decompressConcatenated: false,
                leaveOpen: leaveOpen,
                blockIndexPool: pool
            )
            : CBZip2InputStream.Create(compressed, false, leaveOpen, blockIndexPool: pool);
        Assert.Equal(1, pool.Rented);
        Assert.Equal(0, pool.Returned);

#if STREAM_DISPOSEASYNC
        if (useAsync)
        {
            await decoder.DisposeAsync();
        }
        else
#endif
        {
            decoder.Dispose();
        }
        decoder.Dispose();

        Assert.Equal(1, pool.Returned);
        Assert.Equal(leaveOpen, compressed.CanRead);
        Assert.Throws<ObjectDisposedException>(() => decoder.ReadByte());
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await decoder.ReadByteAsync(CancellationToken.None)
        );
    }

    private sealed class TrackingBlockIndexPool : ArrayPool<int>
    {
        public int Rented { get; private set; }
        public int Returned { get; private set; }

        public override int[] Rent(int minimumLength)
        {
            Rented++;
            var buffer = new int[minimumLength + 16];
            buffer.AsSpan().Fill(-1);
            return buffer;
        }

        public override void Return(int[] array, bool clearArray = false)
        {
            Returned++;
            array.AsSpan().Fill(-1);
        }
    }

    [Fact]
    public async Task BZip2_Async_Bit_Output_Batches_Writes_Without_Changing_Bytes()
    {
        var payload = new byte[220_000];
        new Random(42).NextBytes(payload);
        using var expected = new MemoryStream();
        using (var encoder = new CBZip2OutputStream(expected, 1, leaveOpen: true))
        {
            encoder.Write(payload, 0, payload.Length);
        }

        using var actual = new WriteCountingStream();
        await using (var encoder = new CBZip2OutputStream(actual, 1, leaveOpen: true))
        {
            await encoder.WriteAsync(payload, 0, 110_000, CancellationToken.None);
            encoder.Write(payload, 110_000, 110_000);
        }

        Assert.Equal(expected.ToArray(), actual.ToArray());
        Assert.InRange(actual.AsyncWrites, 2, 24);
        Assert.True(actual.LargestAsyncWrite > 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BZip2_Encodes_Run_Across_Block_Buffer_Growth(bool useAsync)
    {
        var payload = new byte[17_000];
        new Random(42).NextBytes(payload);
        for (var i = 0; i < 4095; i++)
        {
            payload[i] = (byte)(i % 2);
        }
        // The encoded run needs five bytes when there is only one byte of room.
        payload.AsSpan(4095, 255).Fill(byte.MaxValue);
        payload[4350] = 0;

        using var compressed = new MemoryStream();
        var encoder = new CBZip2OutputStream(compressed, leaveOpen: true);
        if (useAsync)
        {
            await using (encoder)
            {
                await encoder.WriteAsync(payload, 0, payload.Length, CancellationToken.None);
            }
        }
        else
        {
            using (encoder)
            {
                encoder.Write(payload, 0, payload.Length);
            }
        }

        compressed.Position = 0;
        using var decoder = CBZip2InputStream.Create(
            compressed,
            decompressConcatenated: false,
            leaveOpen: true
        );
        using var decoded = new MemoryStream();
        decoder.CopyTo(decoded);
        Assert.Equal(payload, decoded.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BZip2_Encodes_Repetitive_Data_As_Small_As_Bzip2(bool useAsync)
    {
        // The pixels of a flat 100x100 RGB image. The encoder used to change some bytes of such
        // a block and sort it again without a limit, which takes many seconds for a full block.
        var payload = new byte[30_000];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(16 * (i % 3 + 1));
        }

        using var compressed = new MemoryStream();
        var encoder = new CBZip2OutputStream(compressed, leaveOpen: true);
        if (useAsync)
        {
            await using (encoder)
            {
                await encoder.WriteAsync(payload, 0, payload.Length, CancellationToken.None);
            }
        }
        else
        {
            using (encoder)
            {
                encoder.Write(payload, 0, payload.Length);
            }
        }

        // The output size of bzip2 1.0.8 for this input.
        Assert.Equal(50, compressed.Length);

        compressed.Position = 0;
        using var decoder = CBZip2InputStream.Create(
            compressed,
            decompressConcatenated: false,
            leaveOpen: true
        );
        using var decoded = new MemoryStream();
        decoder.CopyTo(decoded);
        Assert.Equal(payload, decoded.ToArray());
    }

    private sealed class WriteCountingStream : MemoryStream
    {
        public int AsyncWrites { get; private set; }
        public int LargestAsyncWrite { get; private set; }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            AsyncWrites++;
            LargestAsyncWrite = Math.Max(LargestAsyncWrite, count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }
    }

    [Fact]
    public async Task BZip2Provider_BuffersBoundedInputAndLeavesFollowingBytesUnread()
    {
        var payload = CreateTestData(10000);
        using var packed = new MemoryStream();
        using (
            var encoder = BZip2Stream.Create(
                packed,
                SharpCompress.Compressors.CompressionMode.Compress,
                false,
                leaveOpen: true
            )
        )
        {
            encoder.Write(payload, 0, payload.Length);
        }
        var compressedLength = packed.Length;
        packed.WriteByte(0xAB);
        packed.Position = 0;
        using var fragmented = new BZip2RefillInput(packed);
        using var entry = new ReadOnlySubStream(fragmented, compressedLength);
        var provider = new BZip2CompressionProvider();
        using var decoder = await provider.CreateDecompressStreamAsync(
            entry,
            new CompressionContext { InputSize = compressedLength },
            CancellationToken.None
        );
        using var actual = new MemoryStream();
        await decoder.CopyToAsync(actual, 1024, CancellationToken.None);

        Assert.Equal(payload, actual.ToArray());
        Assert.True(fragmented.RequestedMultipleBytes);
        Assert.Equal(0xAB, packed.ReadByte());
    }

    private sealed class BZip2RefillInput(Stream stream)
        : TestStream(stream, read: true, write: false, seek: false)
    {
        public bool RequestedMultipleBytes { get; private set; }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            RequestedMultipleBytes |= count > 1;
            return base.ReadAsync(buffer, offset, Math.Min(count, 7), cancellationToken);
        }

#if !LEGACY_DOTNET
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            RequestedMultipleBytes |= buffer.Length > 1;
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, 7)], cancellationToken);
        }
#endif
    }

    [Fact]
    public async Task BZip2Stream_Throws_On_Read_After_Corrupt_Checksum_Async()
    {
        using var compressed = new MemoryStream();
        await using (
            var writer = await BZip2Stream.CreateAsync(
                new AsyncOnlyStream(compressed),
                SharpCompress.Compressors.CompressionMode.Compress,
                false,
                leaveOpen: true,
                cancellationToken: CancellationToken.None
            )
        )
        {
            var data = Encoding.ASCII.GetBytes("BZip2 checksum validation test data.");
            await writer.WriteAsync(data, 0, data.Length, CancellationToken.None);
        }

        var bytes = compressed.ToArray();
        bytes[^5] ^= 1;
        await using var stream = await BZip2Stream.CreateAsync(
            new AsyncOnlyStream(new MemoryStream(bytes)),
            SharpCompress.Compressors.CompressionMode.Decompress,
            false,
            cancellationToken: CancellationToken.None
        );

        await Assert.ThrowsAsync<ArchiveOperationException>(() =>
            stream.CopyToAsync(Stream.Null, 81920, CancellationToken.None)
        );
        await Assert.ThrowsAsync<InvalidFormatException>(() =>
            stream.ReadAsync(new byte[1], 0, 1, CancellationToken.None)
        );
    }

    private byte[] CreateTestData(int size)
    {
        var data = new byte[size];
        // Create compressible data with repetitive pattern
        for (int i = 0; i < size; i++)
        {
            data[i] = (byte)('A' + (i % 26));
        }
        return data;
    }

    [Fact]
    public async ValueTask BZip2CompressDecompressAsyncTest()
    {
        var testData = CreateTestData(10000);
        byte[] compressed;

        // Compress
        using (var memoryStream = new MemoryStream())
        {
            await using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Compress,
                    false
                )
            )
            {
                await bzip2Stream.WriteAsync(testData, 0, testData.Length);
            }
            compressed = memoryStream.ToArray();
        }

        // Verify compression occurred
        Assert.True(compressed.Length > 0);
        Assert.True(compressed.Length < testData.Length);

        // Decompress
        byte[] decompressed;
        using (var memoryStream = new MemoryStream(compressed))
        {
            using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Decompress,
                    false
                )
            )
            {
                decompressed = new byte[testData.Length];
                var totalRead = 0;
                int bytesRead;
                while (
                    (
                        bytesRead = await bzip2Stream.ReadAsync(
                            decompressed,
                            totalRead,
                            testData.Length - totalRead
                        )
                    ) > 0
                )
                {
                    totalRead += bytesRead;
                }
            }
        }

        // Verify decompression
        Assert.Equal(testData, decompressed);
    }

    [Fact]
    public async ValueTask BZip2ReadAsyncWithCancellationTest()
    {
        var testData = Encoding.ASCII.GetBytes(new string('A', 5000)); // Repetitive data compresses well
        byte[] compressed;

        // Compress
        using (var memoryStream = new MemoryStream())
        {
            await using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Compress,
                    false
                )
            )
            {
                await bzip2Stream.WriteAsync(testData, 0, testData.Length);
            }
            compressed = memoryStream.ToArray();
        }

        // Decompress with cancellation support
        using (var memoryStream = new MemoryStream(compressed))
        {
            using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Decompress,
                    false
                )
            )
            {
                var buffer = new byte[1024];
                using var cts = new System.Threading.CancellationTokenSource();

                // Read should complete without cancellation
                var bytesRead = await bzip2Stream.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                Assert.True(bytesRead > 0);
            }
        }
    }

    [Fact]
    public async ValueTask BZip2MultipleAsyncWritesTest()
    {
        using (var memoryStream = new MemoryStream())
        {
            await using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Compress,
                    false
                )
            )
            {
                var data1 = Encoding.ASCII.GetBytes("Hello ");
                var data2 = Encoding.ASCII.GetBytes("World");
                var data3 = Encoding.ASCII.GetBytes("!");

                await bzip2Stream.WriteAsync(data1, 0, data1.Length);
                await bzip2Stream.WriteAsync(data2, 0, data2.Length);
                await bzip2Stream.WriteAsync(data3, 0, data3.Length);
            }

            var compressed = memoryStream.ToArray();
            Assert.True(compressed.Length > 0);

            // Decompress and verify
            // MemoryStream has nothing to dispose asynchronously
            using (var readStream = new MemoryStream(compressed))
            {
                await using (
                    var bzip2Stream = await BZip2Stream.CreateAsync(
                        new AsyncOnlyStream(readStream),
                        SharpCompress.Compressors.CompressionMode.Decompress,
                        false
                    )
                )
                {
                    var result = new StringBuilder();
                    var buffer = new byte[256];
                    int bytesRead;
                    while ((bytesRead = await bzip2Stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        result.Append(Encoding.ASCII.GetString(buffer, 0, bytesRead));
                    }

                    Assert.Equal("Hello World!", result.ToString());
                }
            }
        }
    }

    [Fact]
    public async ValueTask BZip2LargeDataAsyncTest()
    {
        var largeData = CreateTestData(100000);

        // Compress
        byte[] compressed;
        using (var memoryStream = new MemoryStream())
        {
            await using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Compress,
                    false
                )
            )
            {
                await bzip2Stream.WriteAsync(largeData, 0, largeData.Length);
            }
            compressed = memoryStream.ToArray();
        }

        // Decompress
        byte[] decompressed;
        using (var memoryStream = new MemoryStream(compressed))
        {
            using (
                var bzip2Stream = await BZip2Stream.CreateAsync(
                    new AsyncOnlyStream(memoryStream),
                    SharpCompress.Compressors.CompressionMode.Decompress,
                    false
                )
            )
            {
                decompressed = new byte[largeData.Length];
                var totalRead = 0;
                int bytesRead;
                var buffer = new byte[4096];
                while ((bytesRead = await bzip2Stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    Array.Copy(buffer, 0, decompressed, totalRead, bytesRead);
                    totalRead += bytesRead;
                }
            }
        }

        // Verify
        Assert.Equal(largeData, decompressed);
    }
}
