using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarArchiveDirectoryTests : TestBase
{
    [Fact]
    public void TarArchive_AddDirectoryEntry_CreatesDirectoryEntry()
    {
        using var archive = TarArchive.CreateArchive();

        archive.AddDirectoryEntry("test-dir", TestTime.Local);

        var entries = archive.Entries.ToList();
        Assert.Single(entries);
        Assert.Equal("test-dir", entries[0].Key);
        Assert.True(entries[0].IsDirectory);
    }

    [Fact]
    public void TarArchive_AddDirectoryEntry_MultipleDirectories()
    {
        using var archive = TarArchive.CreateArchive();

        archive.AddDirectoryEntry("dir1", TestTime.Local);
        archive.AddDirectoryEntry("dir2", TestTime.Local);
        archive.AddDirectoryEntry("dir1/subdir", TestTime.Local);

        var entries = archive.Entries.OrderBy(e => e.Key).ToList();
        Assert.Equal(3, entries.Count);
        Assert.True(entries.All(e => e.IsDirectory));
    }

    [Fact]
    public void TarArchive_AddDirectoryEntry_MixedWithFiles()
    {
        using var archive = TarArchive.CreateArchive();

        archive.AddDirectoryEntry("dir1", TestTime.Local);

        using var contentStream = new MemoryStream(
            System.Text.Encoding.UTF8.GetBytes("test content")
        );
        archive.AddEntry(
            "dir1/file.txt",
            contentStream,
            false,
            contentStream.Length,
            TestTime.Local
        );

        archive.AddDirectoryEntry("dir2", TestTime.Local);

        var entries = archive.Entries.OrderBy(e => e.Key).ToList();
        Assert.Equal(3, entries.Count);
        Assert.True(entries[0].IsDirectory);
        Assert.False(entries[1].IsDirectory);
        Assert.True(entries[2].IsDirectory);
    }

    [Fact]
    public void TarArchive_AddDirectoryEntry_SaveAndReload()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "tar-directory-test.tar");

        using (var archive = TarArchive.CreateArchive())
        {
            archive.AddDirectoryEntry("dir1", TestTime.Local);
            archive.AddDirectoryEntry("dir2", TestTime.Local);

            using var contentStream = new MemoryStream(
                System.Text.Encoding.UTF8.GetBytes("test content")
            );
            archive.AddEntry(
                "dir1/file.txt",
                contentStream,
                false,
                contentStream.Length,
                TestTime.Local
            );

            using (var fileStream = File.Create(scratchPath))
            {
                archive.SaveTo(fileStream, new TarWriterOptions(CompressionType.None, true));
            }
        }

        using (var archive = TarArchive.OpenArchive(scratchPath))
        {
            var entries = archive.Entries.OrderBy(e => e.Key).ToList();
            Assert.Equal(3, entries.Count);

            Assert.Equal("dir1/", entries[0].Key);
            Assert.True(entries[0].IsDirectory);

            Assert.Equal("dir1/file.txt", entries[1].Key);
            Assert.False(entries[1].IsDirectory);

            Assert.Equal("dir2/", entries[2].Key);
            Assert.True(entries[2].IsDirectory);
        }
    }

    [Fact]
    public void TarArchive_AddDirectoryEntry_DuplicateKey_ThrowsException()
    {
        using var archive = TarArchive.CreateArchive();

        archive.AddDirectoryEntry("test-dir", TestTime.Local);

        Assert.Throws<ArchiveException>(() =>
            archive.AddDirectoryEntry("test-dir", TestTime.Local)
        );
    }
}
