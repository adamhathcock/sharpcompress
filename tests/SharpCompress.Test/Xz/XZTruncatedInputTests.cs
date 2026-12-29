using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;
using Xunit;

namespace SharpCompress.Test.Xz;

public class XzTruncatedInputTests : XzTestsBase
{
    // xz-utils tests/files/bad-1-block_header-2.xz: the Block Header declares both sizes but
    // ends before the List of Filter Flags.
    private const string BlockHeaderWithoutFilterFlags =
        "/Td6WFoAAAFpIt42AcAEDYCXihIBAAVIZWxsbwoCAAZXb3JsZCEKAEOjohUAASQNMCjfr5BCmQ0BAAAAAAFZWg==";

    // CompressedEmpty is Stream Header (12 bytes), Index (8 bytes) and Stream Footer (12 bytes).
    // The lengths cut it inside the magic bytes, the stream header CRC32, the index and the
    // footer magic bytes.
    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(13)]
    [InlineData(31)]
    public void Truncated_Stream_Throws_IncompleteArchiveException(int length)
    {
        using var xz = new XZStream(new MemoryStream(CompressedEmpty.Take(length).ToArray()));

        Assert.Throws<IncompleteArchiveException>(() => xz.CopyTo(Stream.Null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(13)]
    [InlineData(31)]
    public async ValueTask Truncated_Stream_Throws_IncompleteArchiveException_Async(int length)
    {
        using var xz = new XZStream(new MemoryStream(CompressedEmpty.Take(length).ToArray()));

        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
        {
            await xz.CopyToAsync(Stream.Null).ConfigureAwait(false);
        });
    }

    [Fact]
    public void Block_Header_Overrun_Throws_InvalidFormatException()
    {
        using var xz = new XZStream(
            new MemoryStream(Convert.FromBase64String(BlockHeaderWithoutFilterFlags))
        );

        var ex = Assert.Throws<InvalidFormatException>(() => xz.CopyTo(Stream.Null));
        Assert.Equal("Block header corrupt", ex.Message);
    }

    [Fact]
    public async ValueTask Block_Header_Overrun_Throws_InvalidFormatException_Async()
    {
        using var xz = new XZStream(
            new MemoryStream(Convert.FromBase64String(BlockHeaderWithoutFilterFlags))
        );

        var ex = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await xz.CopyToAsync(Stream.Null).ConfigureAwait(false);
        });
        Assert.Equal("Block header corrupt", ex.Message);
    }
}
