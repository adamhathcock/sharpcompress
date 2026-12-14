using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Ace;
using SharpCompress.Common.Ace.Headers;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Ace;

public class AceHeaderReadTests
{
    [Theory]
    [InlineData(0x58779997u)]
    [InlineData(0u)]
    [InlineData(uint.MaxValue)]
    public void Ace_Entry_Uses_Local_Dos_Time_Or_Null(uint raw)
    {
        using var scope = TestTime.Freeze(-480);
        var bytes = new byte[4 + 31];
        var body = bytes.AsSpan(4);
        body[0] = (byte)AceHeaderType.FILE;
        BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(11), raw);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, AceCrc.AceCrc16(body));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)body.Length);
        using var input = new MemoryStream(bytes);
        var header = new AceFileHeader(new ArchiveEncoding());
        Assert.Same(header, header.Read(input));
        var entry = new AceEntry(new AceFilePart(header, input), new ReaderOptions());
        if (raw == 0x58779997)
        {
            Assert.Equal(new DateTime(2024, 3, 23, 19, 12, 46), entry.LastModifiedTime);
            Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
        }
        else
        {
            Assert.Equal(DateTime.MinValue, header.DateTime);
            Assert.Null(entry.LastModifiedTime);
        }
    }

    [Fact]
    public async Task Ace_Signature_Allows_Partial_Reads()
    {
        byte[] header = [0, 0, 0, 0, 0, 0, 0, 42, 42, 65, 67, 69, 42, 42];
        using var sync = new ShortReadStream(new MemoryStream(header));
        using var asyncInput = new ShortReadStream(new MemoryStream(header));
        Assert.True(AceHeader.IsArchive(sync));
        Assert.True(await AceHeader.IsArchiveAsync(asyncInput, CancellationToken.None));
    }
}
