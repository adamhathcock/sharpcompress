using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;
using static SharpCompress.Test.Zip.ZipExtraFieldFixture;

namespace SharpCompress.Test.Zip;

public class NtfsExtraFieldTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ntfs_File_Times_Take_Precedence_In_Both_Headers(bool ntfsFirst)
    {
        using var scope = TestTime.Freeze(-480);
        var fileTime = TestTime.Utc.ToFileTimeUtc();
        var ntfs = Ntfs(fileTime + 1, fileTime + 2, fileTime + 3);
        var unix = ExtraField(0x5455, [1, 0, 0, 0, 0]);
        var zip = CreateZip("a", ntfsFirst ? [.. ntfs, .. unix] : [.. unix, .. ntfs]);
        var token = TestContext.Current.CancellationToken;
        await using var archive = await ZipArchive.OpenAsyncArchive(
            new MemoryStream(zip),
            cancellationToken: token
        );
        Check(await archive.EntriesAsync.SingleAsync());
        await using var reader = await ReaderFactory.OpenAsyncReader(
            new MemoryStream(zip),
            cancellationToken: token
        );
        Assert.True(await reader.MoveToNextEntryAsync(token));
        Check(reader.Entry);

        static void Check(IEntry entry)
        {
            var local = TestTime.LocalAt(-480);
            Assert.Equal(local.AddTicks(1), entry.LastModifiedTime);
            Assert.Equal(local.AddTicks(2), entry.LastAccessedTime);
            Assert.Equal(local.AddTicks(3), entry.CreatedTime);
            Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
            Assert.Equal(DateTimeKind.Local, entry.LastAccessedTime?.Kind);
            Assert.Equal(DateTimeKind.Local, entry.CreatedTime?.Kind);
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public void Unavailable_Ntfs_Times_Fall_Back_Individually(long invalid)
    {
        using var scope = TestTime.Freeze(330);
        var ntfs = Ntfs(invalid, TestTime.Utc.ToFileTimeUtc(), invalid);
        var zip = CreateZip("a", [.. ntfs, .. ExtraField(0x5455, [1, 0, 0, 0, 0])]);
        using var archive = ZipArchive.OpenArchive(new MemoryStream(zip));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(TestTime.LocalAt(330, 0), entry.LastModifiedTime);
        Assert.Equal(TestTime.LocalAt(330), entry.LastAccessedTime);
        Assert.Null(entry.CreatedTime);
    }

    [Theory]
    [InlineData(23)]
    [InlineData(25)]
    public void Invalid_Ntfs_Attribute_Size_Falls_Back_To_Dos(byte size)
    {
        var ntfs = Ntfs(1, 2, 3, size);
        using var reader = ReaderFactory.OpenReader(new MemoryStream(CreateZip("a", ntfs)));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(new DateTime(2025, 12, 5), reader.Entry.LastModifiedTime);
        Assert.Null(reader.Entry.LastAccessedTime);
        Assert.Null(reader.Entry.CreatedTime);
    }

    private static byte[] Ntfs(long modified, long accessed, long created, byte size = 24)
    {
        var times = new byte[24];
        BinaryPrimitives.WriteInt64LittleEndian(times, modified);
        BinaryPrimitives.WriteInt64LittleEndian(times.AsSpan(8), accessed);
        BinaryPrimitives.WriteInt64LittleEndian(times.AsSpan(16), created);
        // Include an unknown attribute before the time attribute.
        return ExtraField(0x000A, [0, 0, 0, 0, 2, 0, 1, 0, 42, 1, 0, size, 0, .. times]);
    }
}
