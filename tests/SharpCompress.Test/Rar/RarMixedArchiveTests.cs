using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// The same seven generated files packed with different RAR settings and read back in pieces of different sizes. The decoders
/// hand out data in steps and continue where they stopped, so what goes wrong can depend on the piece size.
/// <para>
/// All archives were written by rar 6.24 (Rar4.*, with -ma4) and rar 7.12 (Rar5.*) and not changed afterwards: normal (-m3 -s-),
/// ppm_solid (-m5 -mct -s), dict64k_solid (-m3 -md64k -s), best_solid (-m5 -s), dict128k_solid (-m3 -md128k -s). The hashes below
/// are those of the files before packing; unrar 6.24 and 7.12 extract the same bytes from every archive.
/// </para>
/// </summary>
public class RarMixedArchiveTests : TestBase
{
    // In the order in which they are packed
    private static readonly (string Name, string Sha256)[] _files =
    [
        // exactly one 64 KiB step
        ("exact64k.txt", "e46d32b5c4fe05296d83699d3ec8c80c79265ed0119a95379cfdbdaf128bac7f"),
        ("text.txt", "d6d11b4a4a4a83176e1c8a4fc78affdb62811bfef84384e54957b4b50c372d28"),
        // 16-bit samples, stored with delta filters
        ("samples.raw", "24f27ce633f84daec80eeafc088a923d1bf6dff1beec5dc2eee38940b33f44e6"),
        // x86-like calls, stored with E8 filters
        ("code.bin", "ad0a95e6ea4a4cdddaf8f760dc394dd9125da0a392ecf4cb8c40b398a32a50dd"),
        ("empty.bin", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"),
        // random bytes
        ("noise.bin", "ba50ed6e08f9114966a11c9eb7d65e6d32207ec9bf73b888912d29b7aebe0113"),
        ("tiny.txt", "3887c2cd3bec16420dc71507a74cf7f0a5effdd361f6d9cbe27b77831de8f65f"),
    ];

    public static TheoryData<string, int> Archives()
    {
        var data = new TheoryData<string, int>();
        foreach (
            var archive in new[]
            {
                "Rar4.mixed.normal.rar",
                "Rar4.mixed.ppm_solid.rar",
                "Rar4.mixed.dict64k_solid.rar",
                "Rar5.mixed.normal.rar",
                "Rar5.mixed.best_solid.rar",
                "Rar5.mixed.dict128k_solid.rar",
            }
        )
        {
            foreach (var pieceSize in new[] { 1000, 4096, 64 * 1024, 100_000, 8 * 1024 * 1024 })
            {
                data.Add(archive, pieceSize);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Archive_Gives_The_Original_Files(string archiveName, int pieceSize)
    {
        using var archive = RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        var buffer = new byte[pieceSize];
        var actual = new List<(string, string)>();
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.OpenEntryStream();
            actual.Add((entry.Key!, HashInPieces(stream, buffer)));
        }
        Assert.Equal(_files, actual);
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Archive_Gives_The_Original_Files_Async(string archiveName, int pieceSize)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName)
        );
        var buffer = new byte[pieceSize];
        var actual = new List<(string, string)>();
        await foreach (var entry in archive.EntriesAsync)
        {
            using var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            actual.Add(
                (entry.Key!, await HashInPiecesAsync(stream, buffer, CancellationToken.None))
            );
        }
        Assert.Equal(_files, actual);
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Reader_Gives_The_Original_Files(string archiveName, int pieceSize)
    {
        using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        using var reader = RarReader.OpenReader(file);
        var buffer = new byte[pieceSize];
        var actual = new List<(string, string)>();
        while (reader.MoveToNextEntry())
        {
            using var stream = reader.OpenEntryStream();
            actual.Add((reader.Entry.Key!, HashInPieces(stream, buffer)));
        }
        Assert.Equal(_files, actual);
    }

    /// <summary>Every other file is left after its first piece; the ones after it must still be right.</summary>
    [Theory]
    [MemberData(nameof(Archives))]
    public void Reader_Gives_The_Files_After_Partly_Read_Ones(string archiveName, int pieceSize)
    {
        using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName));
        using var reader = RarReader.OpenReader(file);
        var buffer = new byte[pieceSize];
        var actual = new List<(string, string)>();
        for (var i = 0; reader.MoveToNextEntry(); i++)
        {
            using var stream = reader.OpenEntryStream();
            if (i % 2 == 0)
            {
                _ = stream.Read(buffer, 0, buffer.Length);
            }
            else
            {
                actual.Add((reader.Entry.Key!, HashInPieces(stream, buffer)));
            }
        }
        Assert.Equal(_files.Where((_, i) => i % 2 == 1), actual);
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async Task Reader_Gives_The_Files_After_Partly_Read_Ones_Async(
        string archiveName,
        int pieceSize
    )
    {
        await using var reader = await ReaderFactory.OpenAsyncReader(
            Path.Combine(TEST_ARCHIVES_PATH, archiveName)
        );
        var buffer = new byte[pieceSize];
        var actual = new List<(string, string)>();
        for (var i = 0; await reader.MoveToNextEntryAsync(CancellationToken.None); i++)
        {
            await using var stream = await reader.OpenEntryStreamAsync(CancellationToken.None);
            if (i % 2 == 0)
            {
                _ = await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None);
            }
            else
            {
                actual.Add(
                    (
                        reader.Entry.Key!,
                        await HashInPiecesAsync(stream, buffer, CancellationToken.None)
                    )
                );
            }
        }
        Assert.Equal(_files.Where((_, i) => i % 2 == 1), actual);
    }

    private static string HashInPieces(Stream stream, byte[] buffer)
    {
        using var content = new MemoryStream();
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            content.Write(buffer, 0, read);
        }
        return Hash(content);
    }

    private static async Task<string> HashInPiecesAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken
    )
    {
        using var content = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
        {
            content.Write(buffer, 0, read);
        }
        return Hash(content);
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
