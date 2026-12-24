using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR pads encrypted data to a whole AES block. A stored entry must not return the padding.
/// The archive has a file of 5 bytes and one of 65541 bytes, more than the unpacker reads at once.
/// </summary>
public class RarStoredEncryptedTests : TestBase
{
    private const string ARCHIVE_NAME = "Rar5.none.encrypted.rar";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_Stored_Encrypted_Archive_Excludes_Padding(bool useAsync)
    {
        using var archive = RarArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, ARCHIVE_NAME),
            ReaderOptions.ForEncryptedArchive("test")
        );

        foreach (var entry in archive.Entries)
        {
            using var output = new MemoryStream();
            using var stream = useAsync
                ? await entry.OpenEntryStreamAsync(CancellationToken.None)
                : entry.OpenEntryStream();
            if (useAsync)
            {
                await stream.CopyToAsync(output, 81920, CancellationToken.None);
            }
            else
            {
                stream.CopyTo(output);
            }
            AssertContent(entry, output.ToArray());
        }
        Assert.Equal([5, 65541], archive.Entries.Select(entry => entry.Size));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_Stored_Encrypted_Reader_Excludes_Padding(bool useAsync)
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, ARCHIVE_NAME));
        using var reader = RarReader.OpenReader(input, ReaderOptions.ForEncryptedArchive("test"));
        var asyncReader = (IAsyncReader)reader;

        while (
            useAsync
                ? await asyncReader.MoveToNextEntryAsync(CancellationToken.None)
                : reader.MoveToNextEntry()
        )
        {
            using var output = new MemoryStream();
            if (useAsync)
            {
                await asyncReader.WriteEntryToAsync(output, CancellationToken.None);
            }
            else
            {
                reader.WriteEntryTo(output);
            }
            AssertContent(reader.Entry, output.ToArray());
        }
    }

    private static void AssertContent(IEntry entry, byte[] actual)
    {
        Assert.Equal(entry.Size, actual.Length);
        Assert.Equal(Enumerable.Range(0, actual.Length).Select(i => (byte)i), actual);
    }
}
