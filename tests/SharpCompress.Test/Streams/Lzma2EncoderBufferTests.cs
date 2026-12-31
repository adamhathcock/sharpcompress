using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.RangeCoder;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class Lzma2EncoderBufferTests
{
#if !LEGACY_DOTNET
    [Fact]
    public void Span_Writes_Across_Chunk_Boundary_Match_Array_Writes()
    {
        var data = new byte[(2 << 20) + 19];
        data[1] = 42;
        data[data.Length - 2] = 99;
        using var expected = new MemoryStream();
        using (var encoder = new Lzma2EncoderStream(expected, 65536, 32))
        {
            encoder.Write(data, 1, data.Length - 2);
        }
        using var actual = new MemoryStream();
        using (var encoder = new Lzma2EncoderStream(actual, 65536, 32))
        {
            encoder.Write(data.AsSpan(1, 16));
            encoder.Write(ReadOnlySpan<byte>.Empty);
            encoder.Write(data.AsSpan(17, data.Length - 18));
        }
        Assert.Equal(expected.ToArray(), actual.ToArray());
    }
#endif

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Decoder_Buffers_Are_Rented_Only_For_Compressed_Chunks(
        bool useAsync,
        bool appendCompressed
    )
    {
        using var packed = new MemoryStream();
        byte[] rawChunk = [0x01, 0x00, 0x00, 0x42];
        packed.Write(rawChunk, 0, rawChunk.Length);
        var expectedTail = new byte[appendCompressed ? 4096 : 0];
        if (appendCompressed)
        {
            using var encoder = new Lzma2EncoderStream(packed, 1 << 16, 32);
            encoder.Write(expectedTail, 0, expectedTail.Length);
        }
        else
        {
            packed.WriteByte(0);
        }

        packed.Position = 0;
        byte[] properties = [8];
        using var pool = new SharedArrayPoolRecorder();
        await using var decoder = useAsync
            ? await LzmaStream.CreateAsync(
                properties,
                packed,
                packed.Length,
                expectedTail.Length + 1
            )
            : LzmaStream.Create(properties, packed, packed.Length, expectedTail.Length + 1);
        AssertOnlyWindowRented();

        using var actualTail = new MemoryStream();
        if (useAsync)
        {
            var first = new byte[1];
            Assert.Equal(1, await decoder.ReadAsync(first, 0, 1, CancellationToken.None));
            Assert.Equal(0x42, first[0]);
            AssertOnlyWindowRented();
            await decoder.CopyToAsync(actualTail, 81920, CancellationToken.None);
        }
        else
        {
            Assert.Equal(0x42, decoder.ReadByte());
            AssertOnlyWindowRented();
            decoder.CopyTo(actualTail);
        }
        Assert.Equal(expectedTail, actualTail.ToArray());
        Assert.Equal(
            appendCompressed,
            pool.RentCountOf<ushort>() + pool.RentCountOf<BitDecoder>() > 0
        );

        void AssertOnlyWindowRented()
        {
            Assert.Equal(0, pool.RentCountOf<ushort>() + pool.RentCountOf<BitDecoder>());
            Assert.All(pool.ActiveLengths<byte>(), length => Assert.InRange(length, 1, 4096));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Block_Larger_Than_One_Compressed_Chunk_Is_Compressed(bool useAsync)
    {
        // Letters use four of eight bits. The noise between them does not compress, so
        // chunks also have to cross from one kind of data to the other.
        const int blockSize = 2 << 20;
        var random = new Random(1677);
        var data = new byte[blockSize + 300_000];
        random.NextBytes(data);
        for (var i = 0; i < data.Length; i++)
        {
            if (i / 50_000 % 4 != 3)
            {
                data[i] = (byte)('A' + data[i] % 16);
            }
        }

        using var packed = new MemoryStream();
        var encoder = new Lzma2EncoderStream(packed, 1 << 20, 32);
        var properties = encoder.Properties;
        if (useAsync)
        {
            await encoder.WriteAsync(data, 0, data.Length, CancellationToken.None);
            await encoder.DisposeAsync();
        }
        else
        {
            encoder.Write(data, 0, data.Length);
            encoder.Dispose();
        }
        Assert.InRange(packed.Length, 1, data.Length * 3 / 4);

        packed.Position = 0;
        using var decoded = new MemoryStream();
        if (useAsync)
        {
            await using var decoder = await LzmaStream.CreateAsync(
                properties,
                packed,
                packed.Length,
                data.Length
            );
            await decoder.CopyToAsync(decoded, 81920, CancellationToken.None);
        }
        else
        {
            using var decoder = LzmaStream.Create(properties, packed, packed.Length, data.Length);
            decoder.CopyTo(decoded);
        }
        Assert.Equal(data, decoded.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Pooled_Compressed_Output_RoundTrips(bool useAsync, bool incompressible)
    {
        var data = new byte[150000];
        if (incompressible)
        {
            new Random(42).NextBytes(data);
        }
        using var packed = new MemoryStream();
        using var pool = new SharedArrayPoolRecorder();
        using var encoder = new Lzma2EncoderStream(packed, 1 << 16, 32);
        if (useAsync)
        {
            await encoder.WriteAsync(data, 0, data.Length, CancellationToken.None);
            await encoder.DisposeAsync();
        }
        else
        {
            encoder.Write(data, 0, data.Length);
            encoder.Dispose();
        }
        pool.AssertAllReturned();
        packed.Position = 0;
        using var decoded = new MemoryStream();
        if (useAsync)
        {
            await using var decoder = await LzmaStream.CreateAsync(
                new byte[] { 8 },
                packed,
                packed.Length,
                data.Length
            );
            await decoder.CopyToAsync(decoded, 81920, CancellationToken.None);
        }
        else
        {
            using var decoder = LzmaStream.Create(
                new byte[] { 8 },
                packed,
                packed.Length,
                data.Length
            );
            decoder.CopyTo(decoded);
        }
        Assert.Equal(data, decoded.ToArray());
    }
}
