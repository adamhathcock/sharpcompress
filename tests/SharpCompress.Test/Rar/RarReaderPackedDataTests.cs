using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// A reader must find the next header even when an entry's packed data is longer than what
/// its decoder reads, e.g. a stored entry padded by encryption (Rar.encrypted_japanese_password.rar
/// stores 5 bytes in 16).
/// </summary>
public class RarReaderPackedDataTests
{
    private static readonly string[] _expected = ["first.txt=ABCDEFGH", "second.txt=second"];

    [Fact]
    public void Reader_Skips_Unread_Packed_Data()
    {
        var entries = new List<string>();
        using var reader = RarReader.OpenReader(new MemoryStream(_storedPackedLarger));
        while (reader.MoveToNextEntry())
        {
            using var output = new MemoryStream();
            reader.WriteEntryTo(output);
            entries.Add(reader.Entry.Key + "=" + Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.Equal(_expected, entries);
    }

    [Fact]
    public async Task Reader_Skips_Unread_Packed_Data_Async()
    {
        var entries = new List<string>();
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new AsyncOnlyStream(new MemoryStream(_storedPackedLarger))
        );
        while (await reader.MoveToNextEntryAsync())
        {
            using var output = new MemoryStream();
            await reader.WriteEntryToAsync(output);
            entries.Add(reader.Entry.Key + "=" + Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.Equal(_expected, entries);
    }

    // RAR 2.9 archive with two stored entries: "first.txt" (8 bytes "ABCDEFGH" followed by
    // 8 bytes of padding: packed size 16) and "second.txt" ("second"). 7-Zip tests it OK.
    // csharpier-ignore
    private static readonly byte[] _storedPackedLarger =
    [
        0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00, 0xcf, 0x90, 0x73, 0x00, 0x00,
        0x0d, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x79, 0xb2, 0x74, 0x00,
        0x80, 0x29, 0x00, 0x10, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x02,
        0x1c, 0xb6, 0xdc, 0x68, 0x00, 0x31, 0x8e, 0x5a, 0x1d, 0x30, 0x09, 0x00,
        0x20, 0x00, 0x00, 0x00, 0x66, 0x69, 0x72, 0x73, 0x74, 0x2e, 0x74, 0x78,
        0x74, 0x41, 0x42, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0xee, 0xee, 0xee,
        0xee, 0xee, 0xee, 0xee, 0xee, 0x99, 0xa9, 0x74, 0x00, 0x80, 0x2a, 0x00,
        0x06, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00, 0x02, 0x69, 0x11, 0x1f,
        0xb6, 0x00, 0x31, 0x8e, 0x5a, 0x1d, 0x30, 0x0a, 0x00, 0x20, 0x00, 0x00,
        0x00, 0x73, 0x65, 0x63, 0x6f, 0x6e, 0x64, 0x2e, 0x74, 0x78, 0x74, 0x73,
        0x65, 0x63, 0x6f, 0x6e, 0x64, 0xc4, 0x3d, 0x7b, 0x00, 0x40, 0x07, 0x00,
    ];
}
