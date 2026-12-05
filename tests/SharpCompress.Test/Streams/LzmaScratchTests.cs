using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.Compressors.LZMA.Utilities;
using Xunit;

namespace SharpCompress.Test.Streams;

public class LzmaScratchTests
{
    [Fact]
    public void Encoder_Price_Tables_Track_Active_Position_States()
    {
        using var encoder = new SharpCompress.Compressors.LZMA.Encoder();
        var table = encoder
            .GetType()
            .GetField("_lenEncoder", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(encoder)!;
        var prices = table
            .GetType()
            .GetField("_prices", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Empty((uint[])prices.GetValue(table)!);

        foreach (var positionBits in new[] { 2, 4, 2 })
        {
            encoder.SetCoderProperties(
                new[] { CoderPropId.DictionarySize, CoderPropId.PosStateBits },
                new object[] { 4096, positionBits }
            );
            encoder.SetStreams(null!, Stream.Null, -1, -1);
            var logicalLength = 272 << positionBits;
            var buffer = (uint[])prices.GetValue(table)!;
            Assert.InRange(buffer.Length, logicalLength, (2 * logicalLength) - 1);

            encoder.SetStreams(null!, Stream.Null, -1, -1);
            Assert.Same(buffer, prices.GetValue(table));
        }

        encoder.Dispose();
        Assert.Empty((uint[])prices.GetValue(table)!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Raw_Decode_Failure_Releases_The_Dictionary(bool useAsync)
    {
        using var decoder = new SharpCompress.Compressors.LZMA.Decoder();
        decoder.SetDecoderProperties(new byte[] { 0x5D, 0, 0, 1, 0 });
        using var input = new FailingInput();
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
        Assert.Null(
            decoder
                .GetType()
                .GetField("_outWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(decoder)
        );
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
#if !LEGACY_DOTNET
    [InlineData(true)]
#endif
    public void Smaller_Literal_Properties_Release_Oversized_Banks(bool fast)
    {
        using var decoder = new SharpCompress.Compressors.LZMA.Decoder();
        object target = decoder;
        var methodName = "CreateFastModel";
        var fieldName = "_fLiteral";
        if (!fast)
        {
            target = decoder
                .GetType()
                .GetField("_literalDecoder", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(decoder)!;
            methodName = "Create";
            fieldName = "_models";
        }
        var method = target
            .GetType()
            .GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            )!;
        var field = target
            .GetType()
            .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!;
        method.Invoke(target, new object[] { 0, 8 });
        var large = (Array)field.GetValue(target)!;
        method.Invoke(target, new object[] { 0, 0 });
        var small = (Array)field.GetValue(target)!;
        Assert.True(small.Length < large.Length);
        Assert.InRange(small.Length, 768, 4096);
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
        var decoder = stream
            .GetType()
            .GetField("_decoder", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(stream)!;
        if (useAsync)
        {
            await stream.DisposeAsync();
        }
        else
        {
            stream.Dispose();
        }
        stream.Dispose();
        var literal = decoder
            .GetType()
            .GetField("_literalDecoder", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(decoder)!;
        Assert.Null(
            literal
                .GetType()
                .GetField("_models", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(literal)
        );
#if !LEGACY_DOTNET
        Assert.Null(
            decoder
                .GetType()
                .GetField("_fLiteral", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(decoder)
        );
#endif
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
        using var encoder = new Lzma2EncoderStream(packed, 1 << 16, 32);
        var properties = encoder.Properties;
        var outputField = typeof(Lzma2EncoderStream).GetField(
            "_compressedOutput",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var trialField = typeof(Lzma2EncoderStream).GetField(
            "_trialDecoder",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var rangeField = typeof(Lzma2EncoderStream).GetField(
            "_trialRangeDecoder",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        var windowField = typeof(SharpCompress.Compressors.LZMA.Decoder).GetField(
            "_outWindow",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;

        await WriteAsync(0, chunkSize);
        var scratch = Assert.IsAssignableFrom<MemoryStream>(outputField.GetValue(encoder));
        Assert.Equal(0, scratch.Length);
        Assert.Equal(0, scratch.Position);
        Assert.InRange(scratch.Capacity, 1, 65536);
        var firstTrial = trialField.GetValue(encoder);
        var firstRange = rangeField.GetValue(encoder);
        var firstWindow = firstTrial is null ? null : windowField.GetValue(firstTrial);

        await WriteAsync(chunkSize, expected.Length - chunkSize);
        Assert.Same(scratch, outputField.GetValue(encoder));
        var trial = trialField.GetValue(encoder)!;
        var range = rangeField.GetValue(encoder);
        Assert.NotNull(range);
        var window = Assert.IsType<OutWindow>(windowField.GetValue(trial));
        Assert.True(window.BufferCapacity > 0);
        if (!random)
        {
            Assert.Same(firstRange, range);
            Assert.Same(firstWindow, window);
        }

        if (useAsync)
        {
            await encoder.DisposeAsync();
        }
        else
        {
            encoder.Dispose();
        }
        Assert.False(scratch.CanWrite);
        Assert.Null(rangeField.GetValue(encoder));
        Assert.Equal(0, window.BufferCapacity);
        var literals = trial
            .GetType()
            .GetField("_literalDecoder", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(trial)!;
        Assert.Null(
            literals
                .GetType()
                .GetField("_models", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(literals)
        );
#if !LEGACY_DOTNET
        Assert.Null(
            trial
                .GetType()
                .GetField("_fLiteral", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(trial)
        );
#endif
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
        var encoder = LzmaStream.Create(new LzmaEncoderProperties(true, 1 << 16), false, packed);
        var properties = encoder.Properties;
        await using (encoder)
        {
            encoder.Write(bytes, 7, 4096);
            var coreEncoder = typeof(LzmaStream)
                .GetField("_encoder", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(encoder)!;
            var inputField = coreEncoder
                .GetType()
                .GetField("_inputAdapter", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var input = Assert.IsAssignableFrom<Stream>(inputField.GetValue(coreEncoder));
            Assert.Equal(0, input.Length);

            await encoder.WriteAsync(memory.Memory.Slice(7, 4096), CancellationToken.None);
            await encoder.WriteAsync(bytes, 7, 4096, CancellationToken.None);
            await encoder.WriteAsync(memory.Memory.Slice(7, 4096), CancellationToken.None);
            Assert.Same(input, inputField.GetValue(coreEncoder));
            Assert.Equal(0, input.Length);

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
        using var encoder = new SharpCompress.Compressors.LZMA.Encoder();
        var field = encoder
            .GetType()
            .GetField("_optimum", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(field.GetValue(encoder));
        using var input = new MemoryStream(new byte[4096]);
        encoder.Code(input, Stream.Null, input.Length, -1, null!);
        Assert.NotNull(field.GetValue(encoder));
        encoder.Dispose();
        encoder.Dispose();
        Assert.Null(field.GetValue(encoder));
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
