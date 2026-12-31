using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.Compressors.LZMA.RangeCoder;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class LzmaScratchTests
{
    [Fact]
    public void Encoder_Price_Tables_Track_Active_Position_States()
    {
        using var pool = new SharedArrayPoolRecorder();
        using var encoder = new SharpCompress.Compressors.LZMA.Encoder();
        Assert.Equal(0, pool.RentCount);

        foreach (var positionBits in new[] { 2, 4, 2 })
        {
            encoder.SetCoderProperties(
                new[] { CoderPropId.DictionarySize, CoderPropId.PosStateBits },
                new object[] { 4096, positionBits }
            );
            encoder.SetStreams(null!, Stream.Null, -1, -1);
            var logicalLength = 272 << positionBits;
            // The match and repeated match encoders each own one table. The other uint
            // rentals belong to the match finder and are larger than any price table.
            var tables = pool.ActiveLengths<uint>().Where(length => length <= 8192).ToArray();
            Assert.Equal(2, tables.Length);
            Assert.All(tables, length =>
                Assert.InRange(length, logicalLength, (2 * logicalLength) - 1)
            );

            var rentCount = pool.RentCountOf<uint>();
            encoder.SetStreams(null!, Stream.Null, -1, -1);
            Assert.Equal(rentCount, pool.RentCountOf<uint>());
        }

        encoder.Dispose();
        pool.AssertAllReturned();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Raw_Decode_Failure_Releases_The_Dictionary(bool useAsync)
    {
        using var decoder = new SharpCompress.Compressors.LZMA.Decoder();
        decoder.SetDecoderProperties(new byte[] { 0x5D, 0, 0, 1, 0 });
        using var input = new FailingInput();
        using var pool = new SharedArrayPoolRecorder();
        if (useAsync)
        {
            await Assert.ThrowsAsync<IOException>(async () =>
                await decoder.CodeAsync(input, Stream.Null, 32, 4096, null!, CancellationToken.None)
            );
        }
        else
        {
            Assert.Throws<IOException>(() => decoder.Code(input, Stream.Null, 32, 4096, null!));
        }
        pool.AssertAllReturned();
    }

    private sealed class FailingInput : MemoryStream
    {
        public override int ReadByte() => throw new IOException("Read failure");

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => throw new IOException("Read failure");

#if !LEGACY_DOTNET
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        ) => throw new IOException("Read failure");
#endif
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Smaller_Literal_Properties_Release_Oversized_Banks(bool useAsync)
    {
        using var decoder = new SharpCompress.Compressors.LZMA.Decoder();
        using var pool = new SharedArrayPoolRecorder();
        var large = await DecodeAsync(8);
        var small = await DecodeAsync(0);
        Assert.True(small < large);
        Assert.InRange(small, 768, 4096);

        async Task<int> DecodeAsync(byte literalContextBits)
        {
            using var packed = new MemoryStream();
            using (var encoder = new SharpCompress.Compressors.LZMA.Encoder())
            {
                encoder.SetCoderProperties(
                    new[]
                    {
                        CoderPropId.DictionarySize,
                        CoderPropId.LitContextBits,
                        CoderPropId.PosStateBits,
                    },
                    new object[] { 4096, (int)literalContextBits, 0 }
                );
                using var source = new MemoryStream(new byte[64]);
                encoder.Code(source, packed, source.Length, -1, null!);
            }
            packed.Position = 0;
            decoder.SetDecoderProperties(new byte[] { literalContextBits, 0, 0x10, 0, 0 });
            if (useAsync)
            {
                await decoder.CodeAsync(
                    packed,
                    Stream.Null,
                    packed.Length,
                    64,
                    null!,
                    CancellationToken.None
                );
            }
            else
            {
                decoder.Code(packed, Stream.Null, packed.Length, 64, null!);
            }
#if !LEGACY_DOTNET
            if (!useAsync)
            {
                return Assert.Single(pool.ActiveLengths<ushort>());
            }
#endif
            return Assert.Single(pool.ActiveLengths<BitDecoder>());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(17)]
    public void Digests_Keep_Partial_Vector_And_Little_Endian_Encoding(int count)
    {
        var crcs = Enumerable
            .Range(0, count)
            .Select(i => i % 3 == 0 ? (uint?)(0x12345678u + (uint)i) : null)
            .ToArray();
        using var expected = new MemoryStream();
        expected.WriteOptionalBoolVector(crcs.Select(c => c.HasValue).ToArray());
        foreach (var crc in crcs)
        {
            if (crc is { } value)
            {
                var bytes = new byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
                expected.Write(bytes, 0, bytes.Length);
            }
        }
        using var actual = new MemoryStream();
        new SevenZipDigestsWriter(crcs).Write(actual);
        Assert.Equal(expected.ToArray(), actual.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Partial_Decode_Disposal_Releases_Literal_Models(bool useAsync)
    {
        using var packed = new MemoryStream();
        var encoder = new Lzma2EncoderStream(packed, 1 << 16, 32);
        var properties = encoder.Properties;
        using (encoder)
        {
            encoder.Write(new byte[8192], 0, 8192);
        }
        packed.Position = 0;
        using var pool = new SharedArrayPoolRecorder();
        using var stream = LzmaStream.Create(
            properties,
            packed,
            packed.Length,
            8192,
            leaveOpen: true
        );
        var bytes = new byte[1];
        if (useAsync)
        {
            await stream.ReadAsync(bytes, 0, 1, CancellationToken.None);
        }
        else
        {
            stream.Read(bytes, 0, 1);
        }
        Assert.True(pool.RentCountOf<ushort>() + pool.RentCountOf<BitDecoder>() > 0);
        if (useAsync)
        {
            await stream.DisposeAsync();
        }
        else
        {
            stream.Dispose();
        }
        stream.Dispose();
        pool.AssertAllReturned();
        Assert.True(packed.CanRead);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Lzma2_Multiple_Blocks_RoundTrip(bool useAsync, bool random)
    {
        const int chunkSize = 2 * 1024 * 1024;
        var expected = new byte[2 * chunkSize + 17];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i % 17);
        }
        if (random)
        {
            var noise = new byte[chunkSize];
            new Random(987).NextBytes(noise);
            noise.CopyTo(expected, 0);
        }

        using var packed = new MemoryStream();
        using var pool = new SharedArrayPoolRecorder();
        using var encoder = new Lzma2EncoderStream(packed, 1 << 16, 32);
        var properties = encoder.Properties;

        await WriteAsync(0, chunkSize);
        // The output buffer, the trial decoder's input buffer and its window are 64 KiB each.
        // Rejected noise fills many more output blocks, which must not be kept.
        Assert.InRange(pool.ActiveLengths<byte>().Count(length => length == 65536), 1, 3);
        var rentCount = pool.RentCount;

        await WriteAsync(chunkSize, expected.Length - chunkSize);
        Assert.True(pool.RentCountOf<ushort>() + pool.RentCountOf<BitDecoder>() > 0);
        if (!random)
        {
            // The async writer rents each chunk header.
            Assert.Equal(rentCount + (useAsync ? 1 : 0), pool.RentCount);
        }

        if (useAsync)
        {
            await encoder.DisposeAsync();
        }
        else
        {
            encoder.Dispose();
        }
        pool.AssertAllReturned();
        packed.Position = 0;
        using var decoder = LzmaStream.Create(
            properties,
            packed,
            packed.Length,
            expected.Length,
            leaveOpen: true
        );
        using var actual = new MemoryStream();
        if (useAsync)
        {
            await decoder.CopyToAsync(actual, 65536, CancellationToken.None);
        }
        else
        {
            decoder.CopyTo(actual);
        }
        Assert.Equal(expected, actual.ToArray());
        Assert.True(packed.CanRead);

        async Task WriteAsync(int offset, int count)
        {
            if (useAsync)
            {
                await encoder.WriteAsync(expected, offset, count, CancellationToken.None);
            }
            else
            {
                encoder.Write(expected, offset, count);
            }
        }
    }

#if !LEGACY_DOTNET
    [Fact]
    public async Task Lzma_Memory_Write_Borrows_Only_The_Requested_Slice()
    {
        var bytes = new byte[8192];
        new Random(654).NextBytes(bytes);
        var expected = Enumerable.Range(0, 4).SelectMany(_ => bytes.Skip(7).Take(4096)).ToArray();
        using var memory = new NonArrayMemory(bytes);
        using var packed = new MemoryStream();
        var coreEncoder = new SharpCompress.Compressors.LZMA.Encoder();
        var encoder = LzmaStream.Create(
            new LzmaEncoderProperties(true, 1 << 16),
            false,
            null,
            packed,
            coreEncoder
        );
        Stream input;
        using (var borrowed = coreEncoder.BorrowInput(bytes, 0, 1))
        {
            input = borrowed.Stream;
        }
        var properties = encoder.Properties;
        await using (encoder)
        {
            encoder.Write(bytes, 7, 4096);
            Assert.Equal(0, input.Length);

            await encoder.WriteAsync(memory.Memory.Slice(7, 4096), CancellationToken.None);
            await encoder.WriteAsync(bytes, 7, 4096, CancellationToken.None);
            await encoder.WriteAsync(memory.Memory.Slice(7, 4096), CancellationToken.None);
            Assert.Equal(0, input.Length);
            using (var borrowed = coreEncoder.BorrowInput(bytes, 0, 1))
            {
                Assert.Same(input, borrowed.Stream);
            }

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await encoder.WriteAsync(bytes.AsMemory(), cancelled.Token)
            );
            // Caller memory may be reused as soon as the awaited write completes,
            // even though encoder finalization still has pending output.
            Array.Clear(bytes, 0, bytes.Length);
        }
        packed.Position = 0;
        using var decoder = LzmaStream.Create(
            properties,
            packed,
            packed.Length,
            16384,
            leaveOpen: true
        );
        using var actual = new MemoryStream();
        await decoder.CopyToAsync(actual, 65536, CancellationToken.None);
        Assert.Equal(expected, actual.ToArray());
    }
#endif

    private sealed class NonArrayMemory(byte[] bytes) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => bytes;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() { }

        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public void Encoder_Workspace_Is_Lazy_And_Returned_On_Dispose()
    {
        using var input = new MemoryStream(new byte[4096]);
        using var pool = new SharedArrayPoolRecorder();
        using var encoder = new SharpCompress.Compressors.LZMA.Encoder();
        Assert.Equal(0, pool.RentCount);
        encoder.Code(input, Stream.Null, input.Length, -1, null!);
        encoder.Dispose();
        encoder.Dispose();
        pool.AssertAllReturned();
    }

    [Fact]
    public void FilesInfo_Streams_Names_And_Partial_Metadata()
    {
        var entries = Enumerable
            .Range(0, 17)
            .Select(i => new SevenZipWriteEntry
            {
                Name = i + "-\ud83d\ude00-\ud800-" + new string('x', i % 2 == 0 ? 300 : 5),
                IsEmpty = true,
                IsDirectory = i % 3 == 0,
                ModificationTime =
                    i % 2 == 0 ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
                Attributes = i % 2 == 0 ? 32u : null,
            })
            .ToArray();
        using var stream = new MemoryStream();
        new SevenZipFilesInfoWriter { Entries = entries }.Write(stream);
        var bytes = stream.ToArray();
        var reader = new DataReader(bytes, 0, bytes.Length);
        Assert.Equal(17, reader.ReadNum());
        while (true)
        {
            var property = (BlockType)reader.ReadByte();
            if (property == BlockType.End)
            {
                break;
            }
            var payload = new byte[reader.ReadNum()];
            reader.ReadBytes(payload, 0, payload.Length);
            if (property == BlockType.Name)
            {
                Assert.Equal(0, payload[0]);
                Assert.Equal(
                    Encoding.Unicode.GetBytes(string.Concat(entries.Select(e => e.Name + "\0"))),
                    payload.Skip(1)
                );
            }
            else if (property == BlockType.MTime || property == BlockType.WinAttributes)
            {
                Assert.Equal(new byte[] { 0, 0xAA, 0xAA, 0x80, 0 }, payload.Take(5));
                Assert.Equal(5 + 9 * (property == BlockType.MTime ? 8 : 4), payload.Length);
            }
        }
        Assert.Equal(bytes.Length, reader.Offset);
    }
}
