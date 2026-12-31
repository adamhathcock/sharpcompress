using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using Xunit;

namespace SharpCompress.Test;

public class DamagedArchiveListingTests : TestBase
{
    [Theory]
    [InlineData("Tar.tar")]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    [InlineData("Zip.deflate.zip")]
    [InlineData("7Zip.LZMA.7z")]
    public async Task Listing_A_Truncated_Archive_Again_Repeats_The_Error(string file)
    {
        var token = TestContext.Current.CancellationToken;
        var data = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, file));
        Array.Resize(ref data, data.Length / 2);

        using (var archive = ArchiveFactory.OpenArchive(new MemoryStream(data)))
        {
            var error = Assert.ThrowsAny<Exception>(() => archive.Entries.ToList());
            Assert.Throws(error.GetType(), () => archive.Entries.ToList());
        }

        await using (
            var archive = await ArchiveFactory.OpenAsyncArchive(
                new MemoryStream(data),
                cancellationToken: token
            )
        )
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
                await archive.EntriesAsync.ToListAsync()
            );
            await Assert.ThrowsAsync(error.GetType(), async () =>
                await archive.EntriesAsync.ToListAsync()
            );
        }
    }
}
