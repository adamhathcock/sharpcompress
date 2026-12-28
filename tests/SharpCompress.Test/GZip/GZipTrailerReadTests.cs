using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.GZip;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Crypto;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.GZip;

public class GZipTrailerReadTests
{
    [Theory]
    [InlineData(8)]
    [InlineData(7)]
    public async Task GZip_Async_Validation_Reads_Fragmented_Trailer(int length)
    {
        byte[] payload = [1, 2, 3];
        var trailer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, Crc32Stream.Compute(payload));
        BinaryPrimitives.WriteUInt32LittleEndian(trailer.AsSpan(4), 3);
        using var input = new MemoryStream(payload);
        using var fragmented = new ShortReadStream(
            new MemoryStream(trailer.AsSpan(0, length).ToArray()),
            seekable: false
        );
        using var raw = new AsyncOnlyStream(fragmented, disposeStream: false);
        using var stream = new GZipChecksumValidationStream(input, raw, "test", null, null);
        using var output = new MemoryStream();
        if (length == 8)
        {
            await stream.CopyToAsync(output, 81920, CancellationToken.None);
            Assert.Equal(payload, output.ToArray());
        }
        else
        {
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await stream.CopyToAsync(output, 81920, CancellationToken.None)
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipStream_Dispose_After_Partial_Read_Does_Not_Validate_Trailer(bool useAsync)
    {
        var compressed = CreateGZip(CreatePayload());
        var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        var buffer = new byte[16];
        if (useAsync)
        {
            Assert.True(await gzip.ReadAsync(buffer, 0, buffer.Length) > 0);
            await gzip.DisposeAsync();
        }
        else
        {
            Assert.True(gzip.Read(buffer, 0, buffer.Length) > 0);
            gzip.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipStream_Truncated_Input_Still_Fails(bool useAsync)
    {
        var compressed = CreateGZip(CreatePayload());
        var truncated = new byte[compressed.Length / 2];
        Array.Copy(compressed, truncated, truncated.Length);
        var gzip = new GZipStream(new MemoryStream(truncated), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var exception = useAsync
            ? await Record.ExceptionAsync(async () =>
            {
                await gzip.CopyToAsync(output);
                await gzip.DisposeAsync();
            })
            : Record.Exception(() =>
            {
                gzip.CopyTo(output);
                gzip.Dispose();
            });
        Assert.IsType<ZlibException>(exception);
    }

    private static byte[] CreatePayload()
    {
        var payload = new byte[64 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i * 31 % 251);
        }
        return payload;
    }

    private static byte[] CreateGZip(byte[] payload)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress))
        {
            gzip.Write(payload, 0, payload.Length);
        }
        return output.ToArray();
    }
}
