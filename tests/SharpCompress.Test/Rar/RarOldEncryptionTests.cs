using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// Encrypted RAR 1.5 - 2.x entries (no salt) cannot be decrypted. Opening one, with or without
/// a password, must throw instead of returning the encrypted bytes as the file's content.
/// </summary>
public class RarOldEncryptionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("password")]
    public void Archive_Throws(string? password)
    {
        using var archive = RarArchive.OpenArchive(
            new MemoryStream(_rar20EncryptedStored),
            new ReaderOptions { Password = password }
        );
        var entry = archive.Entries.Single();
        Assert.True(entry.IsEncrypted);
        Assert.Throws<CryptographicException>(() => entry.OpenEntryStream());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("password")]
    public async Task Archive_Throws_Async(string? password)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            new MemoryStream(_rar20EncryptedStored),
            new ReaderOptions { Password = password }
        );
        await foreach (var entry in archive.EntriesAsync)
        {
            await Assert.ThrowsAsync<CryptographicException>(async () =>
                await entry.OpenEntryStreamAsync()
            );
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("password")]
    public void Reader_Throws(string? password)
    {
        using var reader = RarReader.OpenReader(
            new MemoryStream(_rar20EncryptedStored),
            new ReaderOptions { Password = password }
        );
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<CryptographicException>(() => reader.WriteEntryTo(Stream.Null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("password")]
    public async Task Reader_Throws_Async(string? password)
    {
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(new MemoryStream(_rar20EncryptedStored)),
            new ReaderOptions { Password = password }
        );
        Assert.True(await reader.MoveToNextEntryAsync());
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await reader.WriteEntryToAsync(Stream.Null)
        );
    }

    // RAR 2.0 stored entry "a.txt" (5 bytes) with the "encrypted" flag and no salt; its 16
    // packed bytes are random. 7-Zip lists it as encrypted, method m0, version 20.
    // csharpier-ignore
    private static readonly byte[] _rar20EncryptedStored =
    [
        0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00, 0xcf, 0x90, 0x73, 0x00, 0x00,
        0x0d, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x35, 0x11, 0x74, 0x04,
        0x80, 0x25, 0x00, 0x10, 0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00, 0x02,
        0x86, 0xa6, 0x10, 0x36, 0x00, 0x31, 0x8e, 0x5a, 0x14, 0x30, 0x05, 0x00,
        0x20, 0x00, 0x00, 0x00, 0x61, 0x2e, 0x74, 0x78, 0x74, 0x5f, 0x1e, 0x8a,
        0x2c, 0x47, 0xd0, 0x9b, 0x31, 0x6e, 0x04, 0xa9, 0xf2, 0xc8, 0x57, 0x3b,
        0x6d, 0xc4, 0x3d, 0x7b, 0x00, 0x40, 0x07, 0x00,
    ];
}
