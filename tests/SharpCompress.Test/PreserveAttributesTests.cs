using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test;

public class PreserveAttributesTests : TestBase
{
    [Theory]
    [InlineData("Tar.tar")]
    [InlineData("Tar.tar.gz")]
    [InlineData("Arj.store.arj")]
    [InlineData("Arc.uncompressed.arc")]
    [InlineData("Ace.store.ace")]
    [InlineData("large_test.txt.Z")]
    public void PreserveMetadata_Extracts_Formats_Without_Attributes(string archive)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archive));
        using var reader = ReaderFactory.OpenReader(stream);
        reader.WriteAllToDirectory(SCRATCH_FILES_PATH, ExtractionOptions.PreserveMetadata);
        Assert.NotEmpty(Directory.GetFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task PreserveMetadata_Extracts_Tar_Async()
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        await using var reader = await ReaderFactory.OpenAsyncReader(stream);
        await reader.WriteAllToDirectoryAsync(
            SCRATCH_FILES_PATH,
            ExtractionOptions.PreserveMetadata
        );
        Assert.True(
            Directory.GetFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories).Length > 1
        );
    }
}
