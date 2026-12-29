using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using Xunit;

namespace SharpCompress.Test;

public class InvalidDirectoryNameTests : TestBase
{
    private const string Question = "what?";
    private const string Colon = "note: 1";

    [Theory]
    [InlineData(ArchiveType.Zip)]
    [InlineData(ArchiveType.Tar)]
    public void Reader_Replaces_Invalid_Characters_In_Directories(ArchiveType type)
    {
        using (var reader = ReaderFactory.OpenReader(CreateArchive(type)))
        {
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH);
        }
        AssertExtracted();
    }

    [Theory]
    [InlineData(ArchiveType.Zip)]
    [InlineData(ArchiveType.Tar)]
    public async Task Archive_Replaces_Invalid_Characters_In_Directories(ArchiveType type)
    {
        await using (var archive = await ArchiveFactory.OpenAsyncArchive(CreateArchive(type)))
        {
            await archive.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
        }
        AssertExtracted();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Directory_Name_Collisions_Respect_Overwrite(bool overwrite)
    {
        using var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.Tar, Options))
        {
            writer.Write("what_/a.txt", new MemoryStream(new byte[] { 1 }), DateTime.Now);
            writer.Write($"{Question}/a.txt", new MemoryStream(new byte[] { 2 }), DateTime.Now);
        }
        stream.Position = 0;

        using var reader = ReaderFactory.OpenReader(stream);
        var options = new ExtractionOptions { Overwrite = overwrite };
        var target = Path.Combine(SCRATCH_FILES_PATH, "what_", "a.txt");
        if (Environment.OSVersion.IsWindows() && !overwrite)
        {
            Assert.Throws<IOException>(() =>
                reader.WriteAllToDirectory(SCRATCH_FILES_PATH, options)
            );
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(target));
            return;
        }

        reader.WriteAllToDirectory(SCRATCH_FILES_PATH, options);
        if (!Environment.OSVersion.IsWindows())
        {
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(target));
            target = Path.Combine(SCRATCH_FILES_PATH, Question, "a.txt");
        }
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(target));
    }

    [Fact]
    public void Parent_Directory_Is_Still_Rejected()
    {
        using var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.Tar, Options))
        {
            writer.Write($"{Question}/../../a.txt", new MemoryStream(new byte[1]), DateTime.Now);
        }
        stream.Position = 0;

        using var reader = ReaderFactory.OpenReader(stream);
        Assert.Throws<ExtractionException>(() => reader.WriteAllToDirectory(SCRATCH_FILES_PATH));
    }

    [Fact]
    public void Drive_Is_Still_Rejected()
    {
        if (!Environment.OSVersion.IsWindows())
        {
            return;
        }

        using var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, ArchiveType.Tar, Options))
        {
            writer.Write("QQ/dir/a.txt", new MemoryStream(new byte[1]), DateTime.Now);
        }
        // The writer removes drives, so put one into the header and correct the checksum.
        var bytes = stream.ToArray();
        bytes[1] = (byte)':';
        var checksum = Convert.ToInt32(Encoding.ASCII.GetString(bytes, 148, 7).Trim('\0', ' '), 8);
        checksum += ':' - 'Q';
        Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(7)).CopyTo(bytes, 148);

        using var reader = ReaderFactory.OpenReader(new MemoryStream(bytes));
        var exception = Assert.Throws<ExtractionException>(() =>
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH)
        );
        Assert.Contains("outside of the destination directory", exception.Message);
    }

    private static WriterOptions Options => new(CompressionType.None) { LeaveStreamOpen = true };

    private static MemoryStream CreateArchive(ArchiveType type)
    {
        var stream = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(stream, type, Options))
        {
            writer.WriteDirectory($"{Question}/empty?", DateTime.Now);
            writer.Write($"{Question}/{Colon}/a?.txt", new MemoryStream(new byte[3]), DateTime.Now);
        }
        stream.Position = 0;
        return stream;
    }

    private void AssertExtracted()
    {
        // Only Windows restricts these characters.
        static string Name(string name) =>
            Path.DirectorySeparatorChar == '\\' ? name.Replace('?', '_').Replace(':', '_') : name;

        var directory = Path.Combine(SCRATCH_FILES_PATH, Name(Question));
        Assert.True(Directory.Exists(Path.Combine(directory, Name("empty?"))));
        var file = new FileInfo(Path.Combine(directory, Name(Colon), Name("a?.txt")));
        Assert.True(file.Exists);
        Assert.Equal(3, file.Length);
    }
}
