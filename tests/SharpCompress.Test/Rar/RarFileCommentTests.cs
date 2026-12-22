using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR 2.x stores the comment of a single file inside that file's header. The header's size includes the comment, its CRC does not.
/// Rar2.file_comment.rar was written by RAR 2.50 for DOS (commands a and cf): two files, the first one with a comment.
/// </summary>
public class RarFileCommentTests : TestBase
{
    // The hashes of the files before packing
    private static readonly (string, string)[] _files =
    [
        ("FIRST.TXT", "41bfb3b887ebe8aad8b2cb4589a4b72dc6efc2a1210d0e19c53b96ee1e14d0e3"),
        ("SECOND.TXT", "cf5bc71aac54d49178433d30a15035448987f298b6975b5e53e720e7939aabb8"),
    ];

    private byte[] Archive { get; } =
        File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Rar2.file_comment.rar"));

    [Fact]
    public void Archive_Reads_Files_With_Comments()
    {
        using var archive = RarArchive.OpenArchive(new MemoryStream(Archive));
        var files = new List<(string, string)>();
        foreach (var entry in archive.Entries)
        {
            using var content = new MemoryStream();
            using var stream = entry.OpenEntryStream();
            stream.CopyTo(content);
            files.Add((entry.Key!, Hash(content)));
        }
        Assert.Equal(_files, files);
    }

    [Fact]
    public async Task Archive_Reads_Files_With_Comments_Async()
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            new AsyncOnlyStream(new MemoryStream(Archive))
        );
        var files = new List<(string, string)>();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var content = new MemoryStream();
            using var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await stream.CopyToAsync(content, 4096, CancellationToken.None);
            files.Add((entry.Key!, Hash(content)));
        }
        Assert.Equal(_files, files);
    }

    [Fact]
    public void Reader_Reads_Files_With_Comments()
    {
        using var reader = RarReader.OpenReader(new MemoryStream(Archive));
        var files = new List<(string, string)>();
        while (reader.MoveToNextEntry())
        {
            using var content = new MemoryStream();
            reader.WriteEntryTo(content);
            files.Add((reader.Entry.Key!, Hash(content)));
        }
        Assert.Equal(_files, files);
    }

    [Fact]
    public async Task Reader_Reads_Files_With_Comments_Async()
    {
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(new MemoryStream(Archive))
        );
        var files = new List<(string, string)>();
        while (await reader.MoveToNextEntryAsync())
        {
            using var content = new MemoryStream();
            await reader.WriteEntryToAsync(content);
            files.Add((reader.Entry.Key!, Hash(content)));
        }
        Assert.Equal(_files, files);
    }

    // The fields before the comment are still checked: 0x14 is the start of the header, 41 the size without the comment
    public static TheoryData<int> CheckedBytes() => [.. Enumerable.Range(0x14 + 11, 41 - 11)];

    [Theory]
    [MemberData(nameof(CheckedBytes))]
    public void Damaged_Header_Is_Refused(int offset)
    {
        var archive = Archive;
        archive[offset] ^= 1;
        using var rar = RarArchive.OpenArchive(new MemoryStream(archive));
        Assert.Throws<InvalidFormatException>(() => rar.Entries.Count());
    }

    [Theory]
    [MemberData(nameof(CheckedBytes))]
    public async Task Damaged_Header_Is_Refused_Async(int offset)
    {
        var archive = Archive;
        archive[offset] ^= 1;
        await using var rar = await RarArchive.OpenAsyncArchive(new MemoryStream(archive));
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
        {
            await foreach (var _ in rar.EntriesAsync) { }
        });
    }

    private static string Hash(MemoryStream content)
    {
#if LEGACY_DOTNET
        using var sha256 = SHA256.Create();
        return BitConverter
            .ToString(sha256.ComputeHash(content.ToArray()))
            .Replace("-", "")
            .ToLowerInvariant();
#else
        return Convert.ToHexStringLower(SHA256.HashData(content.ToArray()));
#endif
    }
}
