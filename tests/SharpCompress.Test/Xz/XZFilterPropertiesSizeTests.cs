using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;
using Xunit;

namespace SharpCompress.Test.Xz;

public class XzFilterPropertiesSizeTests
{
    // 24-byte streams whose only Block Header declares an LZMA2 filter with a Size of
    // Properties of 256 MiB and of int.MaxValue. A Block Header is at most 1024 bytes.
    [Theory]
    [InlineData("/Td6WFoAAAFpIt42AgAhgICAgAFzu/ka")]
    [InlineData("/Td6WFoAAAFpIt42AgAh/////wfGk05M")]
    public void Oversized_Filter_Properties_Throw_Before_Allocation(string base64)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));

        var ex = Assert.Throws<InvalidFormatException>(() => xz.CopyTo(Stream.Null));
        Assert.Equal("Block filter information too large", ex.Message);
    }

    [Theory]
    [InlineData("/Td6WFoAAAFpIt42AgAhgICAgAFzu/ka")]
    [InlineData("/Td6WFoAAAFpIt42AgAh/////wfGk05M")]
    public async ValueTask Oversized_Filter_Properties_Throw_Before_Allocation_Async(string base64)
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(base64)));

        var ex = await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await xz.CopyToAsync(Stream.Null).ConfigureAwait(false);
        });
        Assert.Equal("Block filter information too large", ex.Message);
    }
}
