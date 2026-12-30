using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Readers;
using SharpCompress.Services;
using SharpCompress.Writers;
using SharpCompress.Writers.GZip;
using SharpCompress.Writers.Tar;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test;

public class EmptyDirectoryTests : TestBase
{
    [Theory]
    [InlineData("*")]
    [InlineData("*.*")]
    public void Recursive_Search_Preserves_Relative_Paths_And_Empty_Leaves(string pattern)
    {
        var source = CreateSourceTree();
        Directory.CreateDirectory(Path.Combine(source, "parent", "leaf"));
        File.WriteAllText(Path.Combine(source, "parent", ".hidden"), "data");
        var root = Path.Combine(source, ".") + Path.DirectorySeparatorChar;
        var tree = new SourceTree(ArchiveType.Zip, root, pattern, SearchOption.AllDirectories);
        Assert.Equal(
            Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories),
            tree.Files()
        );
        var expected = Directory
            .EnumerateDirectories(root, pattern, SearchOption.AllDirectories)
            .Where(path => !Directory.EnumerateFileSystemEntries(path).Any());
        Assert.Equal(expected, tree.EmptyDirectories());
    }

    [Fact]
    public void Recursive_Search_Does_Not_Include_Empty_Root()
    {
        var root = CreateScratchDirectory("root") + Path.DirectorySeparatorChar;
        var tree = new SourceTree(ArchiveType.Zip, root, "*", SearchOption.AllDirectories);
        Assert.Empty(tree.Files());
        Assert.Empty(tree.EmptyDirectories());
    }

    [Theory]
    [InlineData(ArchiveType.Zip, false)]
    [InlineData(ArchiveType.Zip, true)]
    [InlineData(ArchiveType.Tar, false)]
    [InlineData(ArchiveType.Tar, true)]
    public async Task AddAllFromDirectory_Keeps_Empty_Directories(ArchiveType type, bool useAsync)
    {
        var source = CreateSourceTree();

        using var output = await CreateWithArchive(type, useAsync, source);

        AssertKeepsEmptyDirectories(output);
    }

    [Theory]
    [InlineData(ArchiveType.Zip, false)]
    [InlineData(ArchiveType.Zip, true)]
    [InlineData(ArchiveType.Tar, false)]
    [InlineData(ArchiveType.Tar, true)]
    public async Task AddAllFromDirectory_Skips_Empty_Directories_Already_In_Archive(
        ArchiveType type,
        bool useAsync
    )
    {
        using var existing = await CreateWithArchive(type, useAsync, CreateSourceTree());
        var source = CreateScratchDirectory("other");
        File.WriteAllText(Path.Combine(source, "other.txt"), "other");
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(Path.Combine(source, "manual"));
        Directory.CreateDirectory(Path.Combine(source, "new"));

        List<IArchiveEntry> entries;
        if (useAsync)
        {
            await using var opened = await ArchiveFactory.OpenAsyncArchive(existing);
            var archive = Assert.IsAssignableFrom<IWritableAsyncArchive>(opened);
            await archive.AddDirectoryEntryAsync("manual");
            await archive.AddAllFromDirectoryAsync(source);
            entries = await archive.EntriesAsync.ToListAsync();
        }
        else
        {
            using var opened = ArchiveFactory.OpenArchive(existing);
            var archive = Assert.IsAssignableFrom<IWritableArchive>(opened);
            archive.AddDirectoryEntry("manual");
            archive.AddAllFromDirectory(source);
            entries = archive.Entries.ToList();
        }

        Assert.Equal(
            ["empty", "full/file.txt", "full/nested", "manual", "new", "other.txt", "root.txt"],
            entries
                .Select(entry => entry.Key.NotNull().TrimEnd('/'))
                .OrderBy(key => key, StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData(ArchiveType.Zip, false)]
    [InlineData(ArchiveType.Zip, true)]
    [InlineData(ArchiveType.Tar, false)]
    [InlineData(ArchiveType.Tar, true)]
    [InlineData(ArchiveType.SevenZip, false)]
    [InlineData(ArchiveType.SevenZip, true)]
    public async Task WriteAll_Keeps_Empty_Directories(ArchiveType type, bool useAsync)
    {
        var source = CreateSourceTree();

        using var output = await CreateWithWriter(type, useAsync, source);

        AssertKeepsEmptyDirectories(output);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Search_Applies_To_Empty_Directories(bool useWriter, bool useAsync)
    {
        var source = CreateSourceTree();

        using var matching = await Create("e*", SearchOption.AllDirectories);
        using var filesOnly = await Create("*.txt", SearchOption.AllDirectories);
        using var topLevel = await Create("*", SearchOption.TopDirectoryOnly);

        Assert.Equal(["empty/"], ReadKeys(matching));
        Assert.Equal(["full/file.txt", "root.txt"], ReadKeys(filesOnly));
        Assert.Equal(["empty/", "root.txt"], ReadKeys(topLevel));

        Task<MemoryStream> Create(string pattern, SearchOption option) =>
            useWriter
                ? CreateWithWriter(ArchiveType.Zip, useAsync, source, pattern, option)
                : CreateWithArchive(ArchiveType.Zip, useAsync, source, pattern, option);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAll_Filter_Receives_Files_And_Empty_Directories(bool useAsync)
    {
        var source = CreateSourceTree();
        var filtered = new List<string>();

        using var output = await CreateWithWriter(ArchiveType.Zip, useAsync, source, filter: path =>
        {
            var name = Path.GetFileName(path);
            filtered.Add(name);
            return name is "nested" or "root.txt";
        });

        Assert.Equal(["full/nested/", "root.txt"], ReadKeys(output));
        Assert.Equal(
            ["empty", "file.txt", "nested", "root.txt"],
            filtered.OrderBy(name => name, StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GZip_Skips_Empty_Directories(bool useWriter, bool useAsync)
    {
        var source = CreateScratchDirectory("source");
        File.WriteAllText(Path.Combine(source, "root.txt"), "root");
        Directory.CreateDirectory(Path.Combine(source, "empty"));

        using var output = useWriter
            ? await CreateWithWriter(ArchiveType.GZip, useAsync, source)
            : await CreateWithArchive(ArchiveType.GZip, useAsync, source);

        using var archive = GZipArchive.OpenArchive(output);
        using var reader = new StreamReader(Assert.Single(archive.Entries).OpenEntryStream());
        Assert.Equal("root", reader.ReadToEnd());
    }

#if NET8_0_OR_GREATER
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteAll_Top_Directory_Only_Ignores_Unreadable_Subdirectory(bool useAsync)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var source = CreateSourceTree();
        var unreadable = Path.Combine(source, "full");
        var mode = File.GetUnixFileMode(unreadable);
        File.SetUnixFileMode(unreadable, UnixFileMode.None);
        try
        {
            using var output = await CreateWithWriter(
                ArchiveType.Zip,
                useAsync,
                source,
                option: SearchOption.TopDirectoryOnly
            );

            Assert.Equal(["empty/", "root.txt"], ReadKeys(output));
        }
        finally
        {
            File.SetUnixFileMode(unreadable, mode);
        }
    }
#endif

    private string CreateSourceTree()
    {
        var source = CreateScratchDirectory("source");
        File.WriteAllText(Path.Combine(source, "root.txt"), "root");
        Directory.CreateDirectory(Path.Combine(source, "full", "nested"));
        File.WriteAllText(Path.Combine(source, "full", "file.txt"), "file");
        var empty = Path.Combine(source, "empty");
        Directory.CreateDirectory(empty);
        Directory.SetLastWriteTimeUtc(empty, TestTime.Utc);
        return source;
    }

    private void AssertKeepsEmptyDirectories(MemoryStream output)
    {
        // 7z stores directory names without a trailing separator.
        Assert.Equal(
            ["empty", "full/file.txt", "full/nested", "root.txt"],
            ReadKeys(output).Select(key => key.TrimEnd('/'))
        );

        output.Position = 0;
        using var archive = ArchiveFactory.OpenArchive(output, ReaderOptions.ForExternalStream);
        var empty = archive.Entries.Single(entry => entry.Key.NotNull().TrimEnd('/') == "empty");
        Assert.True(empty.IsDirectory);
        Assert.Equal(
            TestTime.Utc,
            empty.LastModifiedTime.NotNull().ToUniversalTime(),
            TimeSpan.FromSeconds(2)
        );

        var destination = CreateScratch2Directory("extracted");
        archive.WriteToDirectory(destination);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(destination, "empty")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(destination, "full", "nested")));
        Assert.Equal("file", File.ReadAllText(Path.Combine(destination, "full", "file.txt")));
        Assert.Equal("root", File.ReadAllText(Path.Combine(destination, "root.txt")));
    }

    private static string[] ReadKeys(MemoryStream output)
    {
        output.Position = 0;
        using var archive = ArchiveFactory.OpenArchive(output, ReaderOptions.ForExternalStream);
        return archive
            .Entries.Select(entry => entry.Key.NotNull())
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
    }

    private static Task<MemoryStream> CreateWithArchive(
        ArchiveType type,
        bool useAsync,
        string source,
        string pattern = "*.*",
        SearchOption option = SearchOption.AllDirectories
    )
    {
        return type switch
        {
            ArchiveType.Zip => Save(
                ZipArchive.CreateArchive,
                ZipArchive.CreateAsyncArchive,
                new ZipWriterOptions(CompressionType.Deflate)
            ),
            ArchiveType.Tar => Save(
                TarArchive.CreateArchive,
                TarArchive.CreateAsyncArchive,
                new TarWriterOptions(CompressionType.None, true)
            ),
            ArchiveType.GZip => Save(
                GZipArchive.CreateArchive,
                GZipArchive.CreateAsyncArchive,
                new GZipWriterOptions()
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };

        async Task<MemoryStream> Save<TOptions>(
            Func<IWritableArchive<TOptions>> create,
            Func<ValueTask<IWritableAsyncArchive<TOptions>>> createAsync,
            TOptions options
        )
            where TOptions : IWriterOptions
        {
            var output = new MemoryStream();
            if (useAsync)
            {
                await using var archive = await createAsync();
                await archive.AddAllFromDirectoryAsync(source, pattern, option);
                await archive.SaveToAsync(output, options, CancellationToken.None);
            }
            else
            {
                using var archive = create();
                archive.AddAllFromDirectory(source, pattern, option);
                archive.SaveTo(output, options);
            }
            output.Position = 0;
            return output;
        }
    }

    private static async Task<MemoryStream> CreateWithWriter(
        ArchiveType type,
        bool useAsync,
        string source,
        string pattern = "*",
        SearchOption option = SearchOption.AllDirectories,
        Func<string, bool>? filter = null
    )
    {
        var compression = type switch
        {
            ArchiveType.Tar => CompressionType.None,
            ArchiveType.SevenZip => CompressionType.LZMA2,
            ArchiveType.GZip => CompressionType.GZip,
            _ => CompressionType.Deflate,
        };
        var options = new WriterOptions(compression) { LeaveStreamOpen = true };
        var output = new MemoryStream();
        if (useAsync)
        {
            await using var writer = await WriterFactory.OpenAsyncWriter(output, type, options);
            await writer.WriteAllAsync(source, pattern, filter, option);
        }
        else
        {
            using var writer = WriterFactory.OpenWriter(output, type, options);
            writer.WriteAll(source, pattern, filter, option);
        }
        output.Position = 0;
        return output;
    }
}
