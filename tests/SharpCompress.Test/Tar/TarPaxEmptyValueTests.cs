using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Tar;

// POSIX pax: a record with an empty value deletes the field, so the value from
// the header block (or no value) is used instead.
public class TarPaxEmptyValueTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Path_Uses_Header_Name(bool useAsync)
    {
        using var stream = new MemoryStream();
        WriteEntry(stream, "first.txt", "1");
        WritePax(stream, 'x', ("path", ""));
        WriteEntry(stream, "header-name.txt", "abc");
        WriteEntry(stream, "last.txt", "zz");
        WriteEnd(stream);

        var entries = await ReadEntries(stream, useAsync);

        Assert.Equal(["first.txt", "header-name.txt", "last.txt"], entries.ConvertAll(e => e.Key));
        Assert.Equal(3, entries[1].Size);
        Assert.Equal(["first.txt", "header-name.txt", "last.txt"], ReadArchiveKeys(stream));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Path_Deletes_Global_Path(bool useAsync)
    {
        using var stream = new MemoryStream();
        WritePax(stream, 'g', ("path", "global.txt"));
        WriteEntry(stream, "one.txt", "1");
        WritePax(stream, 'x', ("path", ""));
        WriteEntry(stream, "two.txt", "2");
        WritePax(stream, 'g', ("path", ""));
        WriteEntry(stream, "three.txt", "3");
        WriteEnd(stream);

        var entries = await ReadEntries(stream, useAsync);

        Assert.Equal(["global.txt", "two.txt", "three.txt"], entries.ConvertAll(e => e.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Empty_Linkpath_Uses_Header_Link_Name(bool useAsync)
    {
        using var stream = new MemoryStream();
        WritePax(stream, 'g', ("linkpath", "global-target"));
        WritePax(stream, 'x', ("linkpath", ""));
        WriteLink(stream, "link", "header-target");
        WriteEnd(stream);

        var entries = await ReadEntries(stream, useAsync);

        var entry = Assert.Single(entries);
        Assert.Equal("link", entry.Key);
        Assert.Equal("header-target", entry.LinkTarget);
    }

    [Theory]
    [InlineData(false, 'x')]
    [InlineData(true, 'x')]
    [InlineData(false, 'g')]
    [InlineData(true, 'g')]
    public async Task Empty_Pax_Names_Preserve_Gnu_Long_Name_And_Link(
        bool useAsync,
        char headerType
    )
    {
        using var stream = new MemoryStream();
        var longName = new string('n', 120);
        var longLink = new string('l', 120);
        WriteBlock(stream, "././@LongLink", (byte)'L', Encoding.ASCII.GetBytes(longName + '\0'));
        WritePax(stream, headerType, ("path", "pax-name"), ("path", ""));
        WriteEntry(stream, "header-name", "abc");
        WriteBlock(stream, "././@LongLink", (byte)'K', Encoding.ASCII.GetBytes(longLink + '\0'));
        WritePax(stream, headerType, ("linkpath", "pax-target"), ("linkpath", ""));
        WriteLink(stream, "link", "header-target");
        WriteEnd(stream);

        var entries = await ReadEntries(stream, useAsync);

        Assert.Equal([(longName, 3L, null), ("link", 0L, longLink)], entries);
    }

    private static async Task<List<(string? Key, long Size, string? LinkTarget)>> ReadEntries(
        MemoryStream stream,
        bool useAsync
    )
    {
        stream.Position = 0;
        var entries = new List<(string?, long, string?)>();
        if (useAsync)
        {
            await using var reader = await TarReader.OpenAsyncReader(
                new AsyncOnlyStream(stream, false),
                ReaderOptions.ForExternalStream,
                CancellationToken.None
            );
            while (await reader.MoveToNextEntryAsync(CancellationToken.None))
            {
                entries.Add((reader.Entry.Key, reader.Entry.Size, reader.Entry.LinkTarget));
            }
        }
        else
        {
            using var reader = TarReader.OpenReader(stream, ReaderOptions.ForExternalStream);
            while (reader.MoveToNextEntry())
            {
                entries.Add((reader.Entry.Key, reader.Entry.Size, reader.Entry.LinkTarget));
            }
        }
        return entries;
    }

    private static List<string?> ReadArchiveKeys(MemoryStream stream)
    {
        stream.Position = 0;
        using var archive = TarArchive.OpenArchive(stream, ReaderOptions.ForExternalStream);
        var keys = new List<string?>();
        foreach (var entry in archive.Entries)
        {
            keys.Add(entry.Key);
        }
        return keys;
    }

    private static void WritePax(
        Stream stream,
        char type,
        params (string Key, string Value)[] records
    )
    {
        var payload = new StringBuilder();
        foreach (var (key, value) in records)
        {
            var record = $" {key}={value}\n";
            var length = record.Length + 1;
            while (length != record.Length + length.ToString(CultureInfo.InvariantCulture).Length)
            {
                length = record.Length + length.ToString(CultureInfo.InvariantCulture).Length;
            }
            payload.Append(length.ToString(CultureInfo.InvariantCulture)).Append(record);
        }
        WriteBlock(
            stream,
            "PaxHeaders/entry",
            (byte)type,
            Encoding.ASCII.GetBytes(payload.ToString())
        );
    }

    private static void WriteEntry(Stream stream, string name, string content) =>
        WriteBlock(stream, name, (byte)'0', Encoding.ASCII.GetBytes(content));

    private static void WriteLink(Stream stream, string name, string target)
    {
        var header = CreateHeader(name, (byte)'2', 0);
        Encoding.ASCII.GetBytes(target).CopyTo(header, 157);
        WriteChecksum(header);
        stream.Write(header, 0, header.Length);
    }

    private static void WriteBlock(Stream stream, string name, byte type, byte[] data)
    {
        var header = CreateHeader(name, type, data.Length);
        WriteChecksum(header);
        stream.Write(header, 0, header.Length);
        stream.Write(data, 0, data.Length);
        stream.Write(new byte[(512 - data.Length % 512) % 512], 0, (512 - data.Length % 512) % 512);
    }

    private static void WriteEnd(Stream stream) => stream.Write(new byte[1024], 0, 1024);

    private static byte[] CreateHeader(string name, byte type, long size)
    {
        var header = new byte[512];
        Encoding.ASCII.GetBytes(name).CopyTo(header, 0);
        Encoding.ASCII.GetBytes("0000644\0").CopyTo(header, 100);
        Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 108);
        Encoding.ASCII.GetBytes("0000000\0").CopyTo(header, 116);
        Encoding
            .ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0') + "\0")
            .CopyTo(header, 124);
        Encoding.ASCII.GetBytes("00000000000\0").CopyTo(header, 136);
        header[156] = type;
        Encoding.ASCII.GetBytes("ustar\0" + "00").CopyTo(header, 257);
        return header;
    }

    private static void WriteChecksum(byte[] header)
    {
        var checksum = TarHeader.RecalculateChecksum(header);
        Encoding
            .ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0') + "\0 ")
            .CopyTo(header, 148);
    }
}
