using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipFixedHeaderReadTests
{
    [Theory]
    [InlineData(false, 26)]
    [InlineData(true, 42)]
    public async Task Truncated_Fixed_Header_Is_Rejected(bool centralDirectory, int fixedSize)
    {
        var bytes = new byte[fixedSize - 1];
        var encoding = new ArchiveEncoding();
        ZipFileEntry CreateHeader() =>
            centralDirectory ? new DirectoryEntryHeader(encoding) : new LocalEntryHeader(encoding);

        using var syncInput = new ShortReadStream(new MemoryStream(bytes));
        using var syncReader = new BinaryReader(syncInput);
        Assert.Throws<EndOfStreamException>(() => CreateHeader().Read(syncReader));

        using var asyncInput = new ShortReadStream(new MemoryStream(bytes));
        using var asyncReader = new AsyncBinaryReader(asyncInput);
        await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
            await CreateHeader().Read(asyncReader)
        );
    }
}
