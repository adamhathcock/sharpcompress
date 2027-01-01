using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Rar;

public class Rar7Tests : TestBase
{
    // For first.txt and second.txt, use start = 0 and 100 respectively (Python 3):
    // ''.join(f'record {i:04d}: value {i*i%997:03d}\n' for i in range(start, start+500)).encode('ascii')
    // RAR 7.22: rar a -cfg- -s -ds -qo- Rar7.solid.rar first.txt second.txt
    // Hashes are of the inputs. Recheck header offsets if regenerating the fixture.
    private static readonly (string Name, string Sha256)[] Files =
    [
        ("first.txt", "2f9a540f7c35db865f6d88765c4f0d3d11fd28aa144f7543cb9d9f7deb7c1ae0"),
        ("second.txt", "71ea4ea121d65dde5eb40c2e10ce790415f09527c7ce8e109d7b8676d0136a31"),
    ];

    private string Fixture => Path.Combine(TEST_ARCHIVES_PATH, "Rar7.solid.rar");

    [Fact]
    public void Solid_File_Headers_Use_Version_Zero()
    {
        // Check the raw compression vints independently of FileHeader at the
        // two fixed offsets in this fixture (method 3, 1 MiB, solid on second).
        var bytes = File.ReadAllBytes(Fixture);
        Assert.Equal(new byte[] { 0x80, 0x1b }, bytes.AsSpan(38, 2).ToArray());
        Assert.Equal(new byte[] { 0xc0, 0x1b }, bytes.AsSpan(964, 2).ToArray());
    }

    private static void Verify(int index, IEntry entry, MemoryStream output)
    {
        Assert.Equal(Files[index].Name, entry.Key);
        Assert.Equal(11500, entry.Size);
        Assert.Equal(entry.Size, output.Length);
#if LEGACY_DOTNET
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(output.ToArray())).Replace("-", "");
#else
        var hash = Convert.ToHexString(SHA256.HashData(output.ToArray()));
#endif
        Assert.Equal(Files[index].Sha256, hash, ignoreCase: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Solid_Extraction(bool archiveApi)
    {
        using Stream input = archiveApi
            ? File.OpenRead(Fixture)
            : new NonSeekableStream(File.OpenRead(Fixture));
        var index = 0;
        if (archiveApi)
        {
            using var archive = ArchiveFactory.OpenArchive(input, ReaderOptions.ForExternalStream);
            foreach (var entry in archive.Entries)
            {
                using var output = new MemoryStream();
                entry.WriteTo(output);
                Verify(index++, entry, output);
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream);
            while (reader.MoveToNextEntry())
            {
                using var output = new MemoryStream();
                reader.WriteEntryTo(output);
                Verify(index++, reader.Entry, output);
            }
        }
        Assert.Equal(Files.Length, index);
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Solid_Extraction_Async(bool archiveApi)
    {
        var token = TestContext.Current.CancellationToken;
        using Stream input = archiveApi
            ? File.OpenRead(Fixture)
            : new NonSeekableStream(File.OpenRead(Fixture));
        var index = 0;
        if (archiveApi)
        {
            await using var archive = await ArchiveFactory.OpenAsyncArchive(
                input,
                ReaderOptions.ForExternalStream,
                token
            );
            await foreach (var entry in archive.EntriesAsync.WithCancellation(token))
            {
                using var output = new MemoryStream();
                await entry.WriteToAsync(output, cancellationToken: token);
                Verify(index++, entry, output);
            }
        }
        else
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                input,
                ReaderOptions.ForExternalStream,
                token
            );
            while (await reader.MoveToNextEntryAsync(token))
            {
                using var output = new MemoryStream();
                await reader.WriteEntryToAsync(output, token);
                Verify(index++, reader.Entry, output);
            }
        }
        Assert.Equal(Files.Length, index);
        Assert.True(input.CanRead);
    }

    [Fact]
    public async Task Reader_Honors_Cancellation()
    {
        using var input = new NonSeekableStream(File.OpenRead(Fixture));
        await using var reader = await ReaderFactory.OpenAsyncReader(
            input,
            ReaderOptions.ForExternalStream,
            TestContext.Current.CancellationToken
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await reader.MoveToNextEntryAsync(new CancellationToken(canceled: true))
        );
        Assert.True(await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Files[0].Name, reader.Entry.Key);
    }
}
