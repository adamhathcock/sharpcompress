using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.GZip;

public class GZipEntryNameTests : TestBase
{
    private const string Content = "gzip content";

    [Theory]
    [InlineData("Archive")]
    [InlineData("AsyncArchive")]
    [InlineData("Reader")]
    [InlineData("AsyncReader")]
    public async Task GZip_Without_Name_Extracts_With_Source_File_Name(string api)
    {
        var path = CreateGZipFile("sample.txt.gz", null);
        Assert.Equal("sample.txt", await ExtractAsync(api, path, null));

        using var stream = File.OpenRead(path);
        Assert.Equal("sample.txt", await ExtractAsync(api, null, stream));
    }

    [Theory]
    [InlineData("Archive")]
    [InlineData("AsyncArchive")]
    [InlineData("Reader")]
    [InlineData("AsyncReader")]
    public async Task GZip_Without_Name_Extracts_With_Default_Name_From_Stream(string api)
    {
        using var stream = new MemoryStream(CreateGZip(null));
        Assert.Equal("data", await ExtractAsync(api, null, stream));
    }

    [Theory]
    [InlineData("Archive")]
    [InlineData("AsyncArchive")]
    [InlineData("Reader")]
    [InlineData("AsyncReader")]
    public async Task GZip_With_Name_Extracts_With_Header_Name(string api)
    {
        var path = CreateGZipFile("sample.txt.gz", "inner.txt");
        Assert.Equal("inner.txt", await ExtractAsync(api, path, null));

        using var stream = new MemoryStream(CreateGZip("inner.txt"));
        Assert.Equal("inner.txt", await ExtractAsync(api, null, stream));
    }

    [Theory]
    [InlineData("Archive")]
    [InlineData("AsyncArchive")]
    [InlineData("Reader")]
    [InlineData("AsyncReader")]
    public async Task GZip_Empty_Name_Uses_Fallback(string api)
    {
        var path = CreateGZipFile("sample.txt.gz", string.Empty);
        Assert.Equal("sample.txt", await ExtractAsync(api, path, null));

        using var stream = new MemoryStream(CreateGZip(string.Empty));
        Assert.Equal("data", await ExtractAsync(api, null, stream));

        Assert.Equal("data", await ExtractAsync(api, CreateGZipFile(".gz", null), null));
    }

    [Theory]
    [InlineData("sample.txt.GZ", "sample.txt")]
    [InlineData("sample.tgz", "sample.tar")]
    [InlineData("sample", "sample.out")]
    [InlineData("sample.bin", "sample.bin.out")]
    public void GZip_Without_Name_Extracts_Beside_Source(string source, string expected)
    {
        var path = CreateGZipFile(source, null);
        var original = File.ReadAllBytes(path);
        var directory = Path.GetDirectoryName(path).NotNull();
        using (var archive = ArchiveFactory.OpenArchive(path))
        {
            archive.WriteToDirectory(directory);
        }
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(Content, File.ReadAllText(Path.Combine(directory, expected)));
    }

    [Fact]
    public async Task GZipStream_Header_Name_With_Control_Characters_Is_Trimmed_Not_Rejected()
    {
        // Found by OSS-Fuzz: on .NET Framework, Path.GetFileName threw ArgumentException for
        // the control characters in this FNAME field while the data was being read.
        var plain = CreateGZip(null);
        var name = new byte[] { (byte)'d', 0x07, (byte)'\\', (byte)'a', 0x03, (byte)'b' };
        var gzip = new byte[plain.Length + name.Length + 1];
        Array.Copy(plain, gzip, 10);
        gzip[3] |= 0x08; // FNAME
        Array.Copy(name, 0, gzip, 10, name.Length);
        Array.Copy(plain, 10, gzip, 10 + name.Length + 1, plain.Length - 10);

        using (
            var decompressor = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress)
        )
        {
            using var output = new MemoryStream();
            decompressor.CopyTo(output);
            Assert.Equal(Content, Encoding.ASCII.GetString(output.ToArray()));
            Assert.Equal("a\u0003b", decompressor.FileName);
        }

        using (
            var decompressor = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress)
        )
        {
            using var output = new MemoryStream();
            await decompressor.CopyToAsync(output);
            Assert.Equal(Content, Encoding.ASCII.GetString(output.ToArray()));
            Assert.Equal("a\u0003b", decompressor.FileName);
        }
    }

    private string CreateGZipFile(string fileName, string? entryName)
    {
        var path = GetScratch2Path(fileName);
        File.WriteAllBytes(path, CreateGZip(entryName));
        return path;
    }

    private static byte[] CreateGZip(string? entryName)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress))
        {
            gzip.FileName = entryName;
            var content = Encoding.ASCII.GetBytes(Content);
            gzip.Write(content, 0, content.Length);
        }
        return output.ToArray();
    }

    private async Task<string> ExtractAsync(string api, string? path, Stream? stream)
    {
        CleanDestination();
        switch (api)
        {
            case "Archive":
            {
                using var archive = path is null
                    ? ArchiveFactory.OpenArchive(stream.NotNull())
                    : ArchiveFactory.OpenArchive(path);
                archive.WriteToDirectory(SCRATCH_FILES_PATH);
                break;
            }
            case "AsyncArchive":
            {
                await using var archive = path is null
                    ? await ArchiveFactory.OpenAsyncArchive(stream.NotNull())
                    : await ArchiveFactory.OpenAsyncArchive(path);
                await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
                break;
            }
            case "Reader":
            {
                using var reader = path is null
                    ? ReaderFactory.OpenReader(stream.NotNull())
                    : ReaderFactory.OpenReader(path);
                reader.WriteAllToDirectory(SCRATCH_FILES_PATH);
                break;
            }
            case "AsyncReader":
            {
                await using var reader = path is null
                    ? await ReaderFactory.OpenAsyncReader(stream.NotNull())
                    : await ReaderFactory.OpenAsyncReader(path);
                await reader.WriteAllToDirectoryAsync(SCRATCH_FILES_PATH);
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(api));
        }

        var file = Assert.Single(Directory.GetFiles(SCRATCH_FILES_PATH));
        Assert.Equal(Content, File.ReadAllText(file));
        return Path.GetFileName(file);
    }

    private void CleanDestination()
    {
        foreach (var file in Directory.GetFiles(SCRATCH_FILES_PATH))
        {
            File.Delete(file);
        }
    }
}
