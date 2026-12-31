using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;
using SharpCompress.Readers.Zip;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Zip;

/// <summary>
/// Info-ZIP sets the data descriptor flag on ZipCrypto entries so the password verifier is the
/// high byte of the DOS time. It still writes the real CRC and sizes in the local header and a
/// descriptor after the data. Bandizip writes the same local header but no descriptor, so the next
/// local header follows the data directly (issue #584).
/// </summary>
public class ZipDataDescriptorFlagWithoutDescriptorTests
{
    private const string Password = "password";
    private const ushort DosDate = 0x5A21;

    private static readonly (string Name, byte[] Content, bool Deflate)[] Entries =
    [
        ("a.txt", Text("first"), true),
        ("b.bin", Binary(3000), false),
        ("c.txt", Text("third"), true),
    ];

    public static TheoryData<bool, bool, int> Layouts()
    {
        var data = new TheoryData<bool, bool, int>();
        foreach (var encrypted in new[] { true, false })
        {
            foreach (var descriptor in new[] { false, true })
            {
                // Seekable, seekable with one-byte reads and forward-only with one-byte reads.
                foreach (var source in new[] { 0, 1, 2 })
                {
                    data.Add(encrypted, descriptor, source);
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Reader_Reads_All_Entries(bool encrypted, bool descriptor, int source)
    {
        using var stream = Open(CreateArchive(encrypted, descriptor), source);
        using var reader = ReaderFactory.OpenReader(stream, Options());

        var contents = new List<(string, byte[])>();
        while (reader.MoveToNextEntry())
        {
            using var entryStream = reader.OpenEntryStream();
            using var output = new MemoryStream();
            entryStream.CopyTo(output);
            contents.Add((reader.Entry.Key!, output.ToArray()));
        }

        AssertExpected(contents);
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public async ValueTask Reader_Reads_All_Entries_Async(
        bool encrypted,
        bool descriptor,
        int source
    )
    {
        using Stream stream = new AsyncOnlyStream(
            Open(CreateArchive(encrypted, descriptor), source)
        );
        await using var reader = await ReaderFactory.OpenAsyncReader(stream, Options());

        var contents = new List<(string, byte[])>();
        while (await reader.MoveToNextEntryAsync())
        {
            var entryStream = await reader.OpenEntryStreamAsync();
            await using var scope = entryStream.DisposeAsyncScope().ConfigureAwait(false);
            using var output = new MemoryStream();
            await entryStream.CopyToAsync(output);
            contents.Add((reader.Entry.Key!, output.ToArray()));
        }

        AssertExpected(contents);
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public void ZipReader_Skips_Unopened_Entries(bool encrypted, bool descriptor, int source)
    {
        using var stream = Open(CreateArchive(encrypted, descriptor), source);
        using var reader = ZipReader.OpenReader(stream, Options());

        var keys = new List<string>();
        while (reader.MoveToNextEntry())
        {
            keys.Add(reader.Entry.Key!);
        }

        Assert.Equal(Entries.Select(e => e.Name), keys);
    }

    [Theory]
    [MemberData(nameof(Layouts))]
    public async ValueTask ZipReader_Skips_Unopened_Entries_Async(
        bool encrypted,
        bool descriptor,
        int source
    )
    {
        using Stream stream = new AsyncOnlyStream(
            Open(CreateArchive(encrypted, descriptor), source)
        );
        await using var reader = (IAsyncReader)ZipReader.OpenReader(stream, Options());

        var keys = new List<string>();
        while (await reader.MoveToNextEntryAsync())
        {
            keys.Add(reader.Entry.Key!);
        }

        Assert.Equal(Entries.Select(e => e.Name), keys);
    }

    private static Stream Open(byte[] archive, int source) =>
        source switch
        {
            0 => new MemoryStream(archive),
            1 => new ShortReadStream(new MemoryStream(archive)),
            _ => new ShortReadStream(new MemoryStream(archive), seekable: false),
        };

    private static ReaderOptions Options() => new() { Password = Password };

    private static void AssertExpected(List<(string Name, byte[] Content)> contents)
    {
        Assert.Equal(Entries.Select(e => e.Name), contents.Select(c => c.Name));
        for (var i = 0; i < Entries.Length; i++)
        {
            Assert.Equal(Entries[i].Content, contents[i].Content);
        }
    }

    private static byte[] Text(string seed) =>
        Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Range(0, 50).Select(i => $"{seed} line {i}\n"))
        );

    private static byte[] Binary(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }

    /// <summary>
    /// Writes every entry with the data descriptor flag and the real CRC and sizes in its local
    /// header, followed by a signed descriptor only when <paramref name="descriptor"/> is set.
    /// </summary>
    private static byte[] CreateArchive(bool encrypted, bool descriptor)
    {
        using var archive = new MemoryStream();
        using var writer = new BinaryWriter(archive, Encoding.UTF8, leaveOpen: true);
        var central = new MemoryStream();
        using var centralWriter = new BinaryWriter(central, Encoding.UTF8, leaveOpen: true);
        var flags = (ushort)(encrypted ? 0x0009 : 0x0008);

        foreach (var (name, content, deflate) in Entries)
        {
            var crc = Crc32.Compute(content);
            // 12:00 or 12:08: a verifier that differs from the CRC's high byte checks the DOS time rule.
            var dosTime = (ushort)((crc >> 24 == 0x60 ? 0x61 : 0x60) << 8);
            var data = deflate ? Deflate(content) : content;
            if (encrypted)
            {
                data = Encrypt(data, dosTime);
            }
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var method = (ushort)(deflate ? 8 : 0);
            var offset = (uint)archive.Position;

            writer.Write(0x04034b50u);
            writer.Write((ushort)20);
            writer.Write(flags);
            writer.Write(method);
            writer.Write(dosTime);
            writer.Write(DosDate);
            writer.Write(crc);
            writer.Write(data.Length);
            writer.Write(content.Length);
            writer.Write((ushort)nameBytes.Length);
            writer.Write((ushort)0);
            writer.Write(nameBytes);
            writer.Write(data);
            if (descriptor)
            {
                writer.Write(0x08074b50u);
                writer.Write(crc);
                writer.Write(data.Length);
                writer.Write(content.Length);
            }

            centralWriter.Write(0x02014b50u);
            centralWriter.Write((ushort)20);
            centralWriter.Write((ushort)20);
            centralWriter.Write(flags);
            centralWriter.Write(method);
            centralWriter.Write(dosTime);
            centralWriter.Write(DosDate);
            centralWriter.Write(crc);
            centralWriter.Write(data.Length);
            centralWriter.Write(content.Length);
            centralWriter.Write((ushort)nameBytes.Length);
            centralWriter.Write((ushort)0); // extra
            centralWriter.Write((ushort)0); // comment
            centralWriter.Write((ushort)0); // disk
            centralWriter.Write((ushort)0); // internal attributes
            centralWriter.Write(0u); // external attributes
            centralWriter.Write(offset);
            centralWriter.Write(nameBytes);
        }

        centralWriter.Flush();
        var centralOffset = (uint)archive.Position;
        writer.Write(central.ToArray());
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)Entries.Length);
        writer.Write((ushort)Entries.Length);
        writer.Write((uint)central.Length);
        writer.Write(centralOffset);
        writer.Write((ushort)0);
        writer.Flush();
        return archive.ToArray();
    }

    private static byte[] Deflate(byte[] content)
    {
        using var output = new MemoryStream();
        using (
            var deflate = new System.IO.Compression.DeflateStream(
                output,
                System.IO.Compression.CompressionLevel.Optimal,
                leaveOpen: true
            )
        )
        {
            deflate.Write(content, 0, content.Length);
        }
        return output.ToArray();
    }

    private static byte[] Encrypt(byte[] data, ushort dosTime)
    {
        var keys = PkwareTraditionalEncryptionData.ForWrite(
            Password,
            new ArchiveEncoding(),
            dosTime,
            out var header
        );
        using var output = new MemoryStream();
        output.Write(header, 0, header.Length);
        using (var crypto = new PkwareTraditionalCryptoStream(output, keys, CryptoMode.Encrypt))
        {
            crypto.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }
}
