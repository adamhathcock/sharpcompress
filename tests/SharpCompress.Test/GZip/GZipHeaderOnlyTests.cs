using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using Xunit;

namespace SharpCompress.Test.GZip;

/// <summary>
/// An empty input decodes to nothing (workitem 8501), but a GZIP header that is not followed
/// by compressed data and a trailer is truncated input, like any other truncated member.
/// </summary>
public class GZipHeaderOnlyTests
{
    [Theory]
    // Header only.
    [InlineData("1f8b0800000000000000", false)]
    [InlineData("1f8b0800000000000000", true)]
    // Header and an empty final block, without the trailer.
    [InlineData("1f8b08000000000000000300", false)]
    [InlineData("1f8b08000000000000000300", true)]
    public async Task GZipStream_Header_Without_Member_Data_Fails(string hex, bool useAsync)
    {
        var exception = await DecompressAsync(FromHex(hex), useAsync);

        Assert.IsType<ZlibException>(exception);
    }

    [Theory]
    // Empty input.
    [InlineData("", false)]
    [InlineData("", true)]
    // A complete member with an empty payload.
    [InlineData("1f8b080000000000020a03000000000000000000", false)]
    [InlineData("1f8b080000000000020a03000000000000000000", true)]
    public async Task GZipStream_Empty_Input_Or_Empty_Member_Decodes_To_Nothing(
        string hex,
        bool useAsync
    )
    {
        var exception = await DecompressAsync(FromHex(hex), useAsync);

        Assert.Null(exception);
    }

    private static async Task<Exception?> DecompressAsync(byte[] data, bool useAsync)
    {
        var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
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
        Assert.Equal(0, output.Length);
        return exception;
    }

    private static byte[] FromHex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }
        return bytes;
    }
}
