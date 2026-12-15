using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using SharpCompress.Archives.Zip;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;
using SharpCompress.Readers.Zip;
using Xunit;
using static SharpCompress.Test.Zip.ZipExtraFieldFixture;

namespace SharpCompress.Test.Zip;

public class UnicodePathExtraFieldTests
{
    [Fact]
    public void First_Path_Wins_Even_When_Invalid_And_Unknown_Fields_Are_Skipped()
    {
        var extras = ExtraField(0x4321, new byte[1024])
            .Concat(UnicodePath(1, "old.txt", "wrong.txt"))
            .Concat(UnicodePath(1, "file.txt", "duplicate.txt"))
            .ToArray();
        AssertKeys(CreateZip("file.txt", extras), "file.txt");
    }

    [Fact]
    public void Malformed_Tail_Preserves_Earlier_Unicode_Path()
    {
        var extras = UnicodePath(1, "file.txt", "café.txt")
            .Concat(new byte[] { 1, 0, 10, 0, 1 })
            .ToArray();
        AssertKeys(CreateZip("file.txt", extras), "café.txt");
    }

    [Fact]
    public void Uses_The_Unicode_Path_When_Its_Crc_Matches_The_Header_Name()
    {
        var zip = CreateZip("cafe.txt", UnicodePath(1, "cafe.txt", "café.txt"));

        AssertKeys(zip, "café.txt");
    }

    [Fact]
    public void Ignores_The_Unicode_Path_When_The_Header_Name_Was_Changed()
    {
        // The field was written for "old.txt"; the header name was changed
        // afterwards without updating it.
        var zip = CreateZip("renamed.txt", UnicodePath(1, "old.txt", "old.txt"));

        AssertKeys(zip, "renamed.txt");
    }

    [Fact]
    public void Ignores_A_Unicode_Path_With_An_Unknown_Version()
    {
        var zip = CreateZip("cafe.txt", UnicodePath(2, "cafe.txt", "café.txt"));

        AssertKeys(zip, "cafe.txt");
    }

    [Fact]
    public void Ignores_A_Unicode_Path_Field_Shorter_Than_Its_Header()
    {
        var zip = CreateZip("cafe.txt", ExtraField(0x7075, [1, 0, 0]));

        AssertKeys(zip, "cafe.txt");
    }

    [Fact]
    public void Ignores_An_Empty_Unicode_Path_Even_When_Its_Crc_Matches()
    {
        var zip = CreateZip("cafe.txt", UnicodePath(1, "cafe.txt", string.Empty));

        AssertKeys(zip, "cafe.txt");
    }

    private static void AssertKeys(byte[] zip, string expected)
    {
        using (var archive = ZipArchive.OpenArchive(new MemoryStream(zip)))
        {
            Assert.Equal(expected, archive.Entries.Single().Key);
        }

        using var reader = ZipReader.OpenReader(
            new MemoryStream(zip),
            ReaderOptions.ForExternalStream
        );
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(expected, reader.Entry.Key);
    }

    private static byte[] UnicodePath(byte version, string crcName, string unicodeName)
    {
        var name = Encoding.UTF8.GetBytes(unicodeName);
        var data = new byte[5 + name.Length];
        data[0] = version;
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(1),
            Crc32.Compute(Encoding.ASCII.GetBytes(crcName))
        );
        name.CopyTo(data, 5);
        return ExtraField(0x7075, data);
    }
}

internal static class ZipExtraFieldFixture
{
    internal static byte[] ExtraField(ushort id, byte[] data)
    {
        var field = new byte[4 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(field.AsSpan(0), id);
        BinaryPrimitives.WriteUInt16LittleEndian(field.AsSpan(2), (ushort)data.Length);
        data.CopyTo(field, 4);
        return field;
    }

    // A single stored entry with the same name and extra field in the local
    // header and the central directory.
    internal static byte[] CreateZip(string headerName, byte[] extra)
    {
        var name = Encoding.ASCII.GetBytes(headerName);
        var content = Encoding.ASCII.GetBytes("hi");
        var crc = Crc32.Compute(content);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write(0x04034B50u);
        writer.Write((ushort)10); // version needed
        writer.Write((ushort)0); // flags
        writer.Write((ushort)0); // stored
        writer.Write((ushort)0); // time
        writer.Write((ushort)0x5B85); // date 2025-12-05
        writer.Write(crc);
        writer.Write((uint)content.Length);
        writer.Write((uint)content.Length);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)extra.Length);
        writer.Write(name);
        writer.Write(extra);
        writer.Write(content);

        var centralOffset = (uint)stream.Position;
        writer.Write(0x02014B50u);
        writer.Write((ushort)0x031E); // version made by
        writer.Write((ushort)10);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0x5B85);
        writer.Write(crc);
        writer.Write((uint)content.Length);
        writer.Write((uint)content.Length);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)extra.Length);
        writer.Write((ushort)0); // comment length
        writer.Write((ushort)0); // disk number
        writer.Write((ushort)0); // internal attributes
        writer.Write(0u); // external attributes
        writer.Write(0u); // local header offset
        writer.Write(name);
        writer.Write(extra);
        var centralSize = (uint)stream.Position - centralOffset;

        writer.Write(0x06054B50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write(centralSize);
        writer.Write(centralOffset);
        writer.Write((ushort)0);

        writer.Flush();
        return stream.ToArray();
    }
}
