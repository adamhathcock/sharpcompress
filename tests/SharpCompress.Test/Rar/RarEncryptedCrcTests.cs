using System.IO;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR 2.9 - 4.x has no password check value, so the file CRC is the only way to find a wrong
/// password. The CRC is stored unchanged for encrypted entries and must be checked.
/// The wrong password tests use stored entries: wrongly decrypted compressed data usually
/// already fails in the unpacker, while stored data is returned as it is.
/// </summary>
public class RarEncryptedCrcTests : TestBase
{
    private const string WRONG_PASSWORD = "wrong";

    [Theory]
    [InlineData("Rar.encrypted_japanese_password.rar")]
    [InlineData("Rar.encrypted_long_password.rar")]
    public void Rar4_Wrong_Password_Throws_Archive(string testArchive)
    {
        using var archive = RarArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, testArchive),
            new ReaderOptions { Password = WRONG_PASSWORD }
        );
        foreach (var entry in archive.Entries)
        {
            if (!entry.IsDirectory)
            {
                Assert.Throws<InvalidFormatException>(() => entry.WriteTo(Stream.Null));
            }
        }
    }

    [Theory]
    [InlineData("Rar.encrypted_japanese_password.rar")]
    [InlineData("Rar.encrypted_long_password.rar")]
    public async Task Rar4_Wrong_Password_Throws_Archive_Async(string testArchive)
    {
        await using var archive = await RarArchive.OpenAsyncArchive(
            Path.Combine(TEST_ARCHIVES_PATH, testArchive),
            new ReaderOptions { Password = WRONG_PASSWORD }
        );
        await foreach (var entry in archive.EntriesAsync)
        {
            if (!entry.IsDirectory)
            {
                await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                    await entry.WriteToAsync(Stream.Null)
                );
            }
        }
    }

    [Theory]
    [InlineData("Rar.encrypted_japanese_password.rar")]
    [InlineData("Rar.encrypted_long_password.rar")]
    public void Rar4_Wrong_Password_Throws_Reader(string testArchive)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, testArchive));
        using var reader = RarReader.OpenReader(
            stream,
            new ReaderOptions { Password = WRONG_PASSWORD }
        );
        while (reader.MoveToNextEntry() && reader.Entry.IsDirectory) { }
        Assert.Throws<InvalidFormatException>(() => reader.WriteEntryTo(Stream.Null));
    }

    [Theory]
    [InlineData("Rar.encrypted_japanese_password.rar")]
    [InlineData("Rar.encrypted_long_password.rar")]
    public async Task Rar4_Wrong_Password_Throws_Reader_Async(string testArchive)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, testArchive));
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(stream),
            new ReaderOptions { Password = WRONG_PASSWORD }
        );
        while (await reader.MoveToNextEntryAsync() && reader.Entry.IsDirectory) { }
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await reader.WriteEntryToAsync(Stream.Null)
        );
    }

    // The right password must still pass the now enabled CRC check, also when the input
    // stream returns one byte per read.
    [Fact]
    public void Rar4_Right_Password_Passes_Crc_Reader_ShortReads()
    {
        using var stream = new ShortReadStream(
            File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Rar.encrypted_filesOnly.rar"))
        );
        using var reader = RarReader.OpenReader(stream, new ReaderOptions { Password = "test" });
        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                reader.WriteEntryTo(Stream.Null);
            }
        }
    }

    [Fact]
    public async Task Rar4_Right_Password_Passes_Crc_Reader_Async()
    {
        using var stream = File.OpenRead(
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.encrypted_filesOnly.rar")
        );
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(new ShortReadStream(stream, seekable: false)),
            new ReaderOptions { Password = "test" }
        );
        while (await reader.MoveToNextEntryAsync())
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToAsync(Stream.Null);
            }
        }
    }
}
