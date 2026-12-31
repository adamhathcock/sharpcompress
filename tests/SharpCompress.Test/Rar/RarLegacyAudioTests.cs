using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// No archive in TestArchives has RAR 2.0 audio blocks, so these are built by hand. The audio table gives
/// every sample delta an 8-bit code, so any bytes are valid packed data and an entry can be split anywhere.
/// </summary>
public class RarLegacyAudioTests
{
    private const int EntrySize = 150_000;

    [Theory]
    [InlineData(1000)]
    [InlineData(65_536)]
    [InlineData(EntrySize)]
    public async Task Audio_State_Continues_Across_Reads_And_Solid_Entries(int pieceSize)
    {
        var deltas = new byte[2 * EntrySize];
        new Random(1).NextBytes(deltas);
        var single = CreateArchive(solid: false, deltas);
        var solid = CreateArchive(
            solid: true,
            deltas.Take(EntrySize).ToArray(),
            deltas.Skip(EntrySize).ToArray()
        );

        var expected = ReadWithReader(single, 2 * EntrySize);
        Assert.Equal(2 * EntrySize, expected.Length);
        Assert.Equal(expected, ReadWithReader(single, pieceSize));
        Assert.Equal(expected, ReadWithReader(solid, pieceSize));
        Assert.Equal(expected, await ReadWithReaderAsync(solid, pieceSize));
        Assert.Equal(expected, ReadWithArchive(solid, pieceSize));
        Assert.Equal(expected, await ReadWithArchiveAsync(solid, pieceSize));
    }

    private static readonly ReaderOptions _options = new() { CheckCrc = false };

    private static byte[] ReadWithReader(byte[] archive, int pieceSize)
    {
        using var output = new MemoryStream();
        using var reader = ReaderFactory.OpenReader(new MemoryStream(archive), _options);
        while (reader.MoveToNextEntry())
        {
            using var stream = reader.OpenEntryStream();
            stream.CopyTo(output, pieceSize);
        }
        return output.ToArray();
    }

    private static async Task<byte[]> ReadWithReaderAsync(byte[] archive, int pieceSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var output = new MemoryStream();
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(archive),
            _options,
            token
        );
        while (await reader.MoveToNextEntryAsync(token))
        {
            await using var stream = await reader.OpenEntryStreamAsync(token);
            await stream.CopyToAsync(output, pieceSize, token);
        }
        return output.ToArray();
    }

    private static byte[] ReadWithArchive(byte[] archive, int pieceSize)
    {
        using var output = new MemoryStream();
        using var rar = RarArchive.OpenArchive(new MemoryStream(archive), _options);
        foreach (var entry in rar.Entries)
        {
            using var stream = entry.OpenEntryStream();
            stream.CopyTo(output, pieceSize);
        }
        return output.ToArray();
    }

    private static async Task<byte[]> ReadWithArchiveAsync(byte[] archive, int pieceSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var output = new MemoryStream();
        await using var rar = await RarArchive.OpenAsyncArchive(
            new MemoryStream(archive),
            _options,
            token
        );
        await foreach (var entry in rar.EntriesAsync)
        {
            using var stream = await entry.OpenEntryStreamAsync(token);
            await stream.CopyToAsync(output, pieceSize, token);
        }
        return output.ToArray();
    }

    private static byte[] CreateArchive(bool solid, params byte[][] entries)
    {
        // One audio channel. The code lengths are 8 for the 256 deltas and 0 for the end of the block.
        byte[] table = [0x80, 0, 0, 0, 0x01, 0, 0, 0, 0, 0x01, .. new byte[32], 0x80];

        using var output = new MemoryStream();
        byte[] marker = [0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00];
        output.Write(marker, 0, marker.Length);
        WriteHeader(output, 0x73, solid ? 0x0008 : 0, new byte[6]);
        for (var i = 0; i < entries.Length; i++)
        {
            byte[] packed = i == 0 ? [.. table, .. entries[i]] : entries[i];
            byte[] name = Encoding.ASCII.GetBytes($"{i}.wav");
            byte[] fields =
            [
                .. BitConverter.GetBytes(packed.Length),
                .. BitConverter.GetBytes(entries[i].Length),
                2, // Windows
                .. new byte[8], // CRC and time
                20, // RAR 2.0
                0x33, // normal compression
                .. BitConverter.GetBytes((short)name.Length),
                .. new byte[4], // attributes
                .. name,
            ];
            WriteHeader(output, 0x74, i == 0 ? 0x8000 : 0x8010, fields);
            output.Write(packed, 0, packed.Length);
        }
        WriteHeader(output, 0x7b, 0x4000, []);
        return output.ToArray();
    }

    private static void WriteHeader(Stream output, byte type, int flags, byte[] fields)
    {
        byte[] header =
        [
            type,
            .. BitConverter.GetBytes((ushort)flags),
            .. BitConverter.GetBytes((ushort)(fields.Length + 7)),
            .. fields,
        ];
        var crc = ~RarCRC.CheckCrc(0xffffffff, header, 0, header.Length);
        output.Write(BitConverter.GetBytes((ushort)crc), 0, 2);
        output.Write(header, 0, header.Length);
    }
}
