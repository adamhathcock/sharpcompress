using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipStreamsCompressorTests
{
    [Theory]
    [InlineData(CompressionType.LZMA, false)]
    [InlineData(CompressionType.LZMA, true)]
    [InlineData(CompressionType.LZMA2, false)]
    [InlineData(CompressionType.LZMA2, true)]
    public async Task Reused_Compressor_Matches_Fresh_Compressor(
        CompressionType compressionType,
        bool useAsync
    )
    {
        using var output = new MemoryStream();
        using var reused = new SevenZipStreamsCompressor(output);

        foreach (var dictionarySize in new[] { 4096, 4096, 1 << 16, 4096 })
        {
            foreach (var payload in CreatePayloads())
            {
                output.SetLength(0);
                await Compress(reused, payload, compressionType, dictionarySize, useAsync);

                using var expected = new MemoryStream();
                using var fresh = new SevenZipStreamsCompressor(expected);
                await Compress(fresh, payload, compressionType, dictionarySize, useAsync);

                Assert.Equal(expected.ToArray(), output.ToArray());
            }
        }
    }

    [Theory]
    [InlineData(CompressionType.LZMA, false)]
    [InlineData(CompressionType.LZMA, true)]
    [InlineData(CompressionType.LZMA2, false)]
    [InlineData(CompressionType.LZMA2, true)]
    public async Task Compressor_Is_Reusable_After_Source_Failure(
        CompressionType compressionType,
        bool useAsync
    )
    {
        var payload = CreatePayloads()[1];
        using var expected = new MemoryStream();
        using var fresh = new SevenZipStreamsCompressor(expected);
        await Compress(fresh, payload, compressionType, 4096, useAsync);

        using var output = new MemoryStream();
        using var reused = new SevenZipStreamsCompressor(output);
        var properties = new LzmaEncoderProperties(true, 4096);
        using var failing = new FailingSource(payload);
        if (useAsync)
        {
            await Assert.ThrowsAsync<IOException>(async () =>
                await reused.CompressAsync(
                    failing,
                    compressionType,
                    properties,
                    cancellationToken: CancellationToken.None
                )
            );
        }
        else
        {
            Assert.Throws<IOException>(() => reused.Compress(failing, compressionType, properties));
        }

        output.SetLength(0);
        await Compress(reused, payload, compressionType, 4096, useAsync);

        Assert.Equal(expected.ToArray(), output.ToArray());
    }

    private static async Task Compress(
        SevenZipStreamsCompressor compressor,
        byte[] payload,
        CompressionType compressionType,
        int dictionarySize,
        bool useAsync
    )
    {
        using var source = new MemoryStream(payload, writable: false);
        var properties = new LzmaEncoderProperties(true, dictionarySize);
        if (useAsync)
        {
            await compressor.CompressAsync(
                source,
                compressionType,
                properties,
                cancellationToken: CancellationToken.None
            );
        }
        else
        {
            compressor.Compress(source, compressionType, properties);
        }
    }

    private static byte[][] CreatePayloads()
    {
        var random = new byte[20000];
        new Random(1476).NextBytes(random);
        var text = new StringBuilder();
        for (var i = 0; i < 4000; i++)
        {
            text.Append("line ").Append(i * 7919 % 1009).Append('\n');
        }
        return [random, Encoding.ASCII.GetBytes(text.ToString()), [1], new byte[70000]];
    }

    // Delivers the payload, then fails instead of reporting the end of the stream.
    private sealed class FailingSource(byte[] payload) : MemoryStream(payload, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            return read > 0 ? read : throw new IOException("source failed");
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        ) => Task.FromResult(Read(buffer, offset, count));

#if !LEGACY_DOTNET
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            var read = base.Read(buffer.Span);
            return read > 0 ? new ValueTask<int>(read) : throw new IOException("source failed");
        }
#endif
    }
}
