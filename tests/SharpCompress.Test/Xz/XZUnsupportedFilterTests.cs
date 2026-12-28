using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Compressors.Xz;
using Xunit;

namespace SharpCompress.Test.Xz;

public class XzUnsupportedFilterTests
{
    // xz-utils tests/files/unsupported-filter_flags-1.xz (0BSD): Filter ID 0x7F.
    private const string UnknownFilterId =
        "/Td6WFoAAAFpIt42AgB/AAAAAAAAZ3PdAQAFSGVsbG8KAgAGV29ybGQhCgBDo6IVAAEkDTAo36+QQpkNAQAAAAABWVo=";

    [Fact]
    public void Unknown_Filter_Throws_NotSupportedException()
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(UnknownFilterId)));

        var ex = Assert.Throws<NotSupportedException>(() => xz.CopyTo(Stream.Null));
        Assert.Equal("XZ filter 0x7F is not supported", ex.Message);
    }

    [Fact]
    public async ValueTask Unknown_Filter_Throws_NotSupportedException_Async()
    {
        using var xz = new XZStream(new MemoryStream(Convert.FromBase64String(UnknownFilterId)));

        var ex = await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await xz.CopyToAsync(Stream.Null).ConfigureAwait(false);
        });
        Assert.Equal("XZ filter 0x7F is not supported", ex.Message);
    }
}
