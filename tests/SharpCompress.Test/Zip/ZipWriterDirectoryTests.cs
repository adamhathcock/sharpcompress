using System;
using System.IO;
using System.Linq;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipWriterDirectoryTests : TestBase
{
    [Theory]
    [InlineData(65534)]
    [InlineData(65535)]
    public void ZipWriter_EntryCountAtZip64Sentinel_CanBeReopened(int count)
    {
        using var memoryStream = new MemoryStream();
        var options = new ZipWriterOptions(CompressionType.None) { LeaveStreamOpen = true };
        using (var writer = new ZipWriter(memoryStream, options))
        {
            for (var i = 0; i < count; i++)
            {
                writer.WriteDirectory($"d{i}", TestTime.Local);
            }
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);

        Assert.Equal(count, archive.Entries.Count());
    }

    [Fact]
    public void ZipWriter_WriteDirectory_CreatesDirectoryEntry()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("test-dir", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
        var entries = archive.Entries.ToList();

        Assert.Single(entries);
        Assert.Equal("test-dir/", entries[0].Key);
        Assert.True(entries[0].IsDirectory);
    }

    [Fact]
    public void ZipWriter_WriteDirectory_WithTrailingSlash()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("test-dir/", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
        var entries = archive.Entries.ToList();

        Assert.Single(entries);
        Assert.Equal("test-dir/", entries[0].Key);
        Assert.True(entries[0].IsDirectory);
    }

    [Fact]
    public void ZipWriter_WriteDirectory_WithBackslash()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("test-dir\\subdir", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
        var entries = archive.Entries.ToList();

        Assert.Single(entries);
        Assert.Equal("test-dir/subdir/", entries[0].Key);
        Assert.True(entries[0].IsDirectory);
    }

    [Fact]
    public void ZipWriter_WriteDirectory_EmptyString_IsSkipped()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);

        Assert.Empty(archive.Entries);
    }

    [Fact]
    public void ZipWriter_WriteDirectory_MultipleDirectories()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("dir1", TestTime.Local);
            writer.WriteDirectory("dir2", TestTime.Local);
            writer.WriteDirectory("dir1/subdir", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
        var entries = archive.Entries.OrderBy(e => e.Key).ToList();

        Assert.Equal(3, entries.Count);
        Assert.Equal("dir1/", entries[0].Key);
        Assert.True(entries[0].IsDirectory);
        Assert.Equal("dir1/subdir/", entries[1].Key);
        Assert.True(entries[1].IsDirectory);
        Assert.Equal("dir2/", entries[2].Key);
        Assert.True(entries[2].IsDirectory);
    }

    [Fact]
    public void ZipWriter_WriteDirectory_MixedWithFiles()
    {
        using var memoryStream = new MemoryStream();
        using (
            var writer = new ZipWriter(memoryStream, new ZipWriterOptions(CompressionType.Deflate))
        )
        {
            writer.WriteDirectory("dir1", TestTime.Local);

            using var contentStream = new MemoryStream(
                System.Text.Encoding.UTF8.GetBytes("test content")
            );
            writer.Write("dir1/file.txt", contentStream, TestTime.Local);

            writer.WriteDirectory("dir2", TestTime.Local);
        }

        memoryStream.Position = 0;
        using var archive = ZipArchive.OpenArchive(memoryStream);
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
