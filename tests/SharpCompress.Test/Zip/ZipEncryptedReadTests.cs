using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Zip;

/// <summary>
/// Encrypted entries with compression methods that SharpCompress reads but does not write.
/// </summary>
public class ZipEncryptedReadTests : ArchiveTests
{
    private static readonly ReaderOptions Options = new() { Password = "test" };

    public ZipEncryptedReadTests()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
    }

    public static TheoryData<string> Archives =>
        new() { "Zip.implode.pkware.zip", "Zip.xz.pkware.zip", "Zip.xz.WinzipAES.zip" };

    [Theory]
    [MemberData(nameof(Archives))]
    public void Archive_Reads_Encrypted_Entries(string archiveName)
    {
        using (var archive = ZipArchive.OpenArchive(GetPath(archiveName), Options))
        {
            foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
            {
                Assert.True(entry.IsEncrypted);
                entry.WriteToDirectory(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async ValueTask Archive_Reads_Encrypted_Entries_Async(string archiveName)
    {
        using (Stream stream = File.OpenRead(GetPath(archiveName)))
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new AsyncOnlyStream(stream),
                Options
            );
            await foreach (var entry in archive.EntriesAsync.Where(entry => !entry.IsDirectory))
            {
                Assert.True(entry.IsEncrypted);
                await entry.WriteToDirectoryAsync(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public void Reader_Reads_Encrypted_Entries(string archiveName)
    {
        using (var stream = new ForwardOnlyStream(File.OpenRead(GetPath(archiveName))))
        using (var reader = ReaderFactory.OpenReader(stream, Options))
        {
            while (reader.MoveToNextEntry())
            {
                if (!reader.Entry.IsDirectory)
                {
                    reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
                }
            }
        }
        VerifyFiles();
    }

    [Theory]
    [MemberData(nameof(Archives))]
    public async ValueTask Reader_Reads_Encrypted_Entries_Async(string archiveName)
    {
        using (Stream stream = new AsyncOnlyStream(File.OpenRead(GetPath(archiveName))))
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(stream, Options);
            while (await reader.MoveToNextEntryAsync())
            {
                if (!reader.Entry.IsDirectory)
                {
                    await reader.WriteEntryToDirectoryAsync(SCRATCH_FILES_PATH);
                }
            }
        }
        VerifyFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async ValueTask Xz_Entry_With_Damaged_Aes_Tag_Is_Rejected(bool async)
    {
        var data = File.ReadAllBytes(GetPath("Zip.xz.WinzipAES.zip"));

        // jpg/ is the next entry, so the authentication tag of exe/test.exe ends at its header.
        var nextHeader = data.AsSpan().IndexOf(Encoding.ASCII.GetBytes("jpg/")) - 30;
        data[nextHeader - 1] ^= 1;

        // Opening and closing the entry without reading it must already check the tag.
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new AsyncOnlyStream(new MemoryStream(data)),
                Options
            );
            var entry = await archive.EntriesAsync.SingleAsync(e => e.Key == "exe/test.exe");
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            {
                var stream = await entry.OpenEntryStreamAsync();
                await using var scope = stream.DisposeAsyncScope();
            });
        }
        else
        {
            using var archive = ZipArchive.OpenArchive(new MemoryStream(data), Options);
            var entry = archive.Entries.Single(e => e.Key == "exe/test.exe");
            Assert.Throws<InvalidFormatException>(() => entry.OpenEntryStream().Dispose());
        }
    }

    private static string GetPath(string archiveName) =>
        Path.Combine(TEST_ARCHIVES_PATH, archiveName);
}
