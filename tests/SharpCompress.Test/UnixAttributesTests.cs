using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test;

public class UnixAttributesTests : TestBase
{
    // Attributes that the Unix modes of these archives set by mistake
    private const FileAttributes UNEXPECTED =
        FileAttributes.ReadOnly
        | FileAttributes.Hidden
        | FileAttributes.System
        | FileAttributes.Temporary
        | (FileAttributes)0x180000; // pinned and unpinned

    [Theory]
    [InlineData("Rar4.mixed.normal.rar")]
    [InlineData("Rar5.comment.plain.rar")]
    [InlineData("Zip.none.issue86.zip")]
    public void PreserveAttributes_Ignores_Unix_Mode(string archiveName)
    {
        using var archive = ArchiveFactory.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName)
        );
        archive.WriteToDirectory(SCRATCH_FILES_PATH, ExtractionOptions.PreserveMetadata);
        AssertAttributes();
    }

    [Theory]
    [InlineData("Rar4.mixed.normal.rar")]
    [InlineData("Rar5.comment.plain.rar")]
    public async Task PreserveAttributes_Ignores_Unix_Mode_Async(string archiveName)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        await using var reader = await ReaderFactory.OpenAsyncReader(stream);
        await reader.WriteAllToDirectoryAsync(
            SCRATCH_FILES_PATH,
            ExtractionOptions.PreserveMetadata
        );
        AssertAttributes();
    }

    private void AssertAttributes()
    {
        var files = Directory.GetFiles(SCRATCH_FILES_PATH, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.All(files, file => Assert.Equal(0, (int)(File.GetAttributes(file) & UNEXPECTED)));
    }
}
