using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Arj;
using SharpCompress.Common.Arj.Headers;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Arj;

public class ArjHeaderReadTests
{
    [Theory]
    [InlineData("", "", "")]
    [InlineData("\0\0", "", "")]
    [InlineData("\0comment", "", "comment")]
    [InlineData("name", "name", "")]
    [InlineData("name\0", "name", "")]
    [InlineData("name\0comment", "name", "comment")]
    [InlineData("\u0080ÿ\0é\0ignored", "\u0080ÿ", "é")]
    public void Arj_Main_Header_Preserves_Byte_Values_And_Field_Boundaries(
        string fields,
        string name,
        string comment
    )
    {
        var body = new byte[30 + fields.Length];
        body[0] = 30;
        for (var i = 0; i < fields.Length; i++)
        {
            body[30 + i] = (byte)fields[i];
        }
        var header = new ArjMainHeader(new ArchiveEncoding()).LoadFrom(body);
        Assert.Equal(name, header.Name);
        Assert.Equal(comment, header.Comment);
    }

    [Theory]
    [InlineData(HostOS.Unix, 330)]
    [InlineData(HostOS.NeXT, -480)]
    public void Arj_Unix_Headers_Use_Unsigned_Seconds(HostOS host, int offset)
    {
        using var scope = TestTime.Freeze(offset);
        var body = new byte[48];
        body[0] = 46;
        body[3] = (byte)host;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), TestTime.UnixSeconds);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(34), 0x80000000);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(38), TestTime.UnixSeconds - 1);

        var main = new ArjMainHeader(new ArchiveEncoding()).LoadFrom(body);
        Assert.Equal(TestTime.LocalAt(offset), main.CreationDateTime.DateTime);
        var header = new ArjLocalHeader(new ArchiveEncoding()).LoadFrom(body);
        Assert.Equal(host, header.HostOS);
        var entry = new ArjEntry(new ArjFilePart(header, Stream.Null), new ReaderOptions());
        Assert.Equal(TestTime.LocalAt(offset), entry.LastModifiedTime);
        Assert.Equal(TestTime.LocalAt(offset, 0x80000000), entry.LastAccessedTime);
        Assert.Equal(TestTime.LocalAt(offset, TestTime.UnixSeconds - 1), entry.CreatedTime);
        Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
    }

    [Fact]
    public void Arj_Dos_Headers_Keep_Wall_Time_And_Omit_Invalid_Dates()
    {
        using var scope = TestTime.Freeze(330);
        var body = new byte[48];
        body[0] = 46;
        body[3] = (byte)HostOS.Win32;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), 0x58779997);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(38), uint.MaxValue);
        var header = new ArjLocalHeader(new ArchiveEncoding()).LoadFrom(body);
        var entry = new ArjEntry(new ArjFilePart(header, Stream.Null), new ReaderOptions());
        Assert.Equal(new DateTime(2024, 3, 23, 19, 12, 46), entry.LastModifiedTime);
        Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
        Assert.Null(entry.LastAccessedTime);
        Assert.Null(entry.CreatedTime);
        Assert.Equal(DateTime.MinValue, header.DateTimeCreated!.DateTime);
    }

    [Fact]
    public async Task Arj_Header_Allows_Partial_Reads()
    {
        byte[] header = [0x60, 0xEA, 1, 0, 42, 0, 0, 0, 0];
        BitConverter.GetBytes(Crc32Stream.Compute(new byte[] { 42 })).CopyTo(header, 5);
        var parser = new ArjMainHeader(new ArchiveEncoding());
        using var sync = new ShortReadStream(new MemoryStream(header));
        using var asyncInput = new ShortReadStream(new MemoryStream(header));
        Assert.Equal(new byte[] { 42 }, parser.ReadHeader(sync));
        Assert.Equal(
            new byte[] { 42 },
            await parser.ReadHeaderAsync(asyncInput, CancellationToken.None)
        );
    }

    [Fact]
    public async Task Arj_Extended_Header_Allows_Partial_Reads()
    {
        byte[] header = [1, 0, 42, 0, 0, 0, 0, 0, 0];
        BitConverter.GetBytes(Crc32Stream.Compute(new byte[] { 42 })).CopyTo(header, 3);
        using var sync = new ShortReadStream(new MemoryStream(header));
        using var asyncInput = new ShortReadStream(new MemoryStream(header));
        var parser = new ExtendedArjHeader();
        Assert.Equal(new byte[] { 42 }, Assert.Single(parser.ReadExtended(sync)));
        Assert.Equal(new byte[] { 42 }, Assert.Single(await parser.ReadExtendedAsync(asyncInput)));
    }

    private sealed class ExtendedArjHeader : ArjMainHeader
    {
        public ExtendedArjHeader()
            : base(new ArchiveEncoding()) { }

        public List<byte[]> ReadExtended(Stream input) => ReadExtendedHeaders(input);

        public ValueTask<List<byte[]>> ReadExtendedAsync(Stream input) =>
            ReadExtendedHeadersAsync(input, CancellationToken.None);
    }
}
