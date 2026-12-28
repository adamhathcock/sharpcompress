using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.ZStandard;
using Xunit;

namespace SharpCompress.Test.Streams;

public class ZStandardMalformedTableTests
{
    // Frames from zstd's tests/golden-decompression-errors, which libzstd rejects since
    // commits da39a838e2 and 8c24c160a9 (after v1.6.0). They used to decode without error.
    [Theory]
    // huf_weights_symbol20.zst: the Huffman weights FSE table names symbol 20, above the
    // largest valid weight.
    [InlineData("28B52FFD00006D00004240020610F0FB5F4204001000")]
    // truncated_fse_huffman_weights.zst: the weights table description runs past its input.
    [InlineData("28B52FFD00007D000012C00209113004380127F002D60300")]
    // truncated_fse_sequence_table.zst: the Literals_Length table description needs 12 bytes,
    // but only 11 remain in the block.
    [InlineData("28B52FFD000020000061626364750000000194804444444444444400152A")]
    public async Task ZStandard_Rejects_Invalid_Fse_Table_Description(string hex)
    {
        var input = FromHex(hex);
        var buffer = new byte[256];

        using (var decoder = new DecompressionStream(new MemoryStream(input)))
        {
            Assert.Throws<ZstdException>(() =>
            {
                while (decoder.Read(buffer, 0, buffer.Length) > 0) { }
            });
        }

        using (var decoder = new DecompressionStream(new MemoryStream(input)))
        {
            await Assert.ThrowsAsync<ZstdException>(async () =>
            {
                while (
                    await decoder.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None) > 0
                ) { }
            });
        }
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
