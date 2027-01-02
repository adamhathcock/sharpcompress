using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Streams;
using Xunit;

namespace SharpCompress.Test.Rar;

[Collection(DictionarySizeLimitCollection.Name)]
public class Rar7WriterInteropTests : TestBase
{
    private const long DictionarySize = 6L << 30;
    public static bool Is64Bit => Environment.Is64BitProcess;

    private string Fixture(string name) =>
        Path.Combine(TEST_ARCHIVES_PATH, $"Rar7.writer.{name}.rar");

    // RAR 7.22 preserves -md6g with stdin (-si), even for these tiny inputs.
    private static byte[] Original(int index)
    {
        var text = new StringBuilder();
        for (var i = index * 800; i < index * 800 + 1200; i++)
        {
            text.AppendFormat(
                CultureInfo.InvariantCulture,
                "record {0:0000}: value {1:000}\n",
                i,
                i * i % 997
            );
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static void Verify(string name, int index, IEntry entry, MemoryStream output)
    {
        var header = ((RarEntry)entry).FileHeader;
        Assert.Equal(1, header.CompressionVersion);
        Assert.Equal(51, header.CompressionAlgorithm);
        Assert.Equal(DictionarySize, header.WindowSize);
        Assert.Equal(index != 0, header.IsSolid);
        Assert.Equal(name != "meta", entry.IsEncrypted);
        Assert.Equal(index == 0 ? "first.txt" : "second.txt", entry.Key);
        Assert.Equal(Original(index), output.ToArray());
        Assert.Equal(output.Length, entry.Size);
    }

    public static bool LargeMemoryEnabled => Rar7CompressionTests.LargeMemoryEnabled;

    [Fact(
        SkipUnless = nameof(LargeMemoryEnabled),
        Skip = "Set SHARPCOMPRESS_RAR_LARGE=1 with at least 6 GiB available."
    )]
    public void Native_Writer_Expands_Five_GiB()
    {
        using var limits = new DictionarySizeLimitScope();
        DictionarySizeLimits.Rar5 = DictionarySize;
        using var archive = RarArchive.OpenArchive(Fixture("large"));
        var entry = archive.Entries.Single();
        Assert.Equal(5L << 30, entry.Size);
        Assert.Equal(DictionarySize, ((RarEntry)entry).FileHeader.WindowSize);
        using var stream = entry.OpenEntryStream();
        using var sha = SHA256.Create();
        Assert.Equal(
            "WmN5RQzfSCnmap8qMTmIuaBysgklwODMEJvaTDyTd+E=",
            Convert.ToBase64String(sha.ComputeHash(stream))
        );
    }

    [Fact]
    public void Default_Limit_Rejects_Native_Extraction_After_Listing()
    {
        using var archive = RarArchive.OpenArchive(Fixture("meta"));
        var entry = archive.Entries.Single();
        Assert.Equal("first.txt", entry.Key);
        var error = Assert.Throws<InvalidFormatException>(() => entry.OpenEntryStream());
        Assert.Contains("RAR5 dictionary size", error.Message);
    }

    [Theory(SkipUnless = nameof(Is64Bit), Skip = "A 6 GiB dictionary requires a 64-bit process.")]
    [InlineData("meta")]
    [InlineData("solid")]
    [InlineData("split.part1")]
    public async Task Archive_Extracts_Native_Files(string name)
    {
        using var limits = new DictionarySizeLimitScope();
        DictionarySizeLimits.Rar5 = DictionarySize;
        var token = TestContext.Current.CancellationToken;
        var options = new ReaderOptions { Password = "fixture" };
        var count = name == "solid" ? 2 : 1;
        using var archive = RarArchive.OpenArchive(Fixture(name), options);
        var index = 0;
        foreach (var entry in archive.Entries)
        {
            Assert.Equal(27600, entry.Size);
            using var output = new MemoryStream();
            entry.WriteTo(output);
            Verify(name, index++, entry, output);
        }
        Assert.Equal(count, index);
        if (name == "meta")
        {
            Assert.Equal("RAR 7.22 – native", archive.Volumes.OfType<RarVolume>().Single().Comment);
        }

        await using var asyncArchive = await RarArchive.OpenAsyncArchive(
            Fixture(name),
            options,
            token
        );
        index = 0;
        await foreach (var entry in asyncArchive.EntriesAsync.WithCancellation(token))
        {
            Assert.Equal(27600, entry.Size);
            using var output = new MemoryStream();
            await entry.WriteToAsync(output, cancellationToken: token);
            Verify(name, index++, entry, output);
        }
        Assert.Equal(count, index);
    }

    [Theory(SkipUnless = nameof(Is64Bit), Skip = "A 6 GiB dictionary requires a 64-bit process.")]
    [InlineData("meta")]
    [InlineData("solid")]
    [InlineData("split.part1")]
    public async Task Forward_Only_Reader_Extracts_Native_Files(string name)
    {
        using var limits = new DictionarySizeLimitScope();
        DictionarySizeLimits.Rar5 = DictionarySize;
        var token = TestContext.Current.CancellationToken;
        var options = ReaderOptions.ForExternalStream.WithPassword("fixture");
        foreach (var useAsync in new[] { false, true })
        {
            using var first = new NonSeekableStream(File.OpenRead(Fixture(name)));
            using var second =
                name == "split.part1"
                    ? new NonSeekableStream(File.OpenRead(Fixture("split.part2")))
                    : null;
            Stream[] volumes = second is null ? [first] : [first, second];
            var index = 0;
            if (useAsync)
            {
                await using var reader = (IAsyncReader)RarReader.OpenReader(volumes, options);
                while (await reader.MoveToNextEntryAsync(token))
                {
                    var entry = reader.Entry;
                    using var output = new MemoryStream();
                    await reader.WriteEntryToAsync(output, token);
                    Verify(name, index++, entry, output);
                }
            }
            else
            {
                using var reader = RarReader.OpenReader(volumes, options);
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry;
                    using var output = new MemoryStream();
                    reader.WriteEntryTo(output);
                    Verify(name, index++, entry, output);
                }
            }
            Assert.Equal(name == "solid" ? 2 : 1, index);
            Assert.True(first.CanRead);
            Assert.True(second is null || second.CanRead);
        }
    }
}
