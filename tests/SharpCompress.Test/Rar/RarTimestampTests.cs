using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors.Rar;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarTimestampTests : TestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar4_Extended_Time_Preserves_Even_And_Odd_Seconds(bool useAsync)
    {
        using var scope = TestTime.Freeze(330);
        // The first two files have extended time modes 0xB and 0xF respectively.
        await CheckModificationTimes(
            "Rar.none.rar",
            useAsync,
            new DateTime(2002, 5, 19, 8, 43, 42, DateTimeKind.Local).AddTicks(3_278_080),
            new DateTime(2011, 7, 5, 17, 0, 17, DateTimeKind.Local).AddTicks(884_179)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_Unix_Modification_Time_Preserves_Fractions(bool useAsync)
    {
        using var scope = TestTime.Freeze(-480);
        await CheckModificationTimes(
            "Rar5.comment.rar",
            useAsync,
            new DateTime(2002, 5, 19, 4, 43, 42, DateTimeKind.Local).AddTicks(3_278_080),
            new DateTime(2011, 7, 5, 13, 0, 17, DateTimeKind.Local).AddTicks(884_179)
        );
    }

    [Fact]
    public void Rar4_Invalid_Dos_Time_Does_Not_Shift_The_Creation_Time()
    {
        // The first header's three fraction bytes precede a new creation time.
        var data = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Rar.none.rar"));
        const int start = 20;
        Array.Clear(data, start + 20, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(start + 5), 53);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(64), 0xB800);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(69), 0x58779997);
        BinaryPrimitives.WriteUInt16LittleEndian(
            data.AsSpan(start),
            (ushort)~RarCRC.CheckCrc(uint.MaxValue, data, start + 2, 51)
        );
        using var reader = ReaderFactory.OpenReader(new MemoryStream(data));
        Assert.True(reader.MoveToNextEntry());
        Assert.Null(reader.Entry.LastModifiedTime);
        Assert.Equal(new DateTime(2024, 3, 23, 19, 12, 46), reader.Entry.CreatedTime);
        Assert.Equal(DateTimeKind.Local, reader.Entry.CreatedTime?.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_Windows_File_Time_Uses_The_Local_Zone(bool useAsync)
    {
        using var scope = TestTime.Freeze(330);
        // Same instants as Rar5.comment.rar, stored as Windows FILETIME instead of Unix time.
        await CheckModificationTimes(
            "Rar5.none.rar",
            useAsync,
            new DateTime(2002, 5, 19, 18, 13, 42, DateTimeKind.Local).AddTicks(3_278_080),
            new DateTime(2011, 7, 6, 2, 30, 17, DateTimeKind.Local).AddTicks(884_179)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rar5_Unix_Fractions_Must_Fit_In_The_Time_Record(bool truncated)
    {
        // File header with an HTIME record: three seconds fields, then three nanoseconds fields.
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 0, 0, 0, 0, 37, 2, 1, 27, 0, 0, 0, 0, 1, 1, (byte)'a' });
        writer.Write((byte)(truncated ? 22 : 26));
        writer.Write(new byte[] { 3, 0x1f });
        writer.Write(1u);
        writer.Write(2u);
        writer.Write(3u);
        writer.Write(199u);
        writer.Write(200u | 0x80000000u);
        writer.Write(1_000_000_000u);
        var data = stream.GetBuffer();
        BinaryPrimitives.WriteUInt32LittleEndian(
            data,
            ~RarCRC.CheckCrc(uint.MaxValue, data, 4, (int)stream.Length - 4)
        );
        stream.Position = 0;
        using var reader = new RarCrcBinaryReader(stream);
        var header = RarHeader.TryReadBase(reader, true, new ArchiveEncoding());
        Assert.NotNull(header);
        if (truncated)
        {
            Assert.Throws<InvalidFormatException>(() =>
                FileHeader.Create(header, reader, HeaderType.File)
            );
            return;
        }
        var file = FileHeader.Create(header, reader, HeaderType.File);

        var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        // Truncate sub-tick precision, mask reserved bits and ignore invalid fractions (>= 1 s).
        Assert.Equal(epoch.AddSeconds(1).AddTicks(1), file.FileLastModifiedTime);
        Assert.Equal(epoch.AddSeconds(2).AddTicks(2), file.FileCreatedTime);
        Assert.Equal(epoch.AddSeconds(3), file.FileLastAccessedTime);
    }

    private static async Task CheckModificationTimes(
        string filename,
        bool useAsync,
        params DateTime[] expected
    )
    {
        var path = Path.Combine(TEST_ARCHIVES_PATH, filename);
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var archive = await RarArchive.OpenAsyncArchive(
                path,
                cancellationToken: token
            );
            await using var reader = await ReaderFactory.OpenAsyncReader(
                path,
                cancellationToken: token
            );
            await using var entries = archive.EntriesAsync.GetAsyncEnumerator(token);
            foreach (var time in expected)
            {
                Assert.True(await entries.MoveNextAsync());
                Check(time, entries.Current.LastModifiedTime);
                Assert.True(await reader.MoveToNextEntryAsync(token));
                Check(time, reader.Entry.LastModifiedTime);
            }
        }
        else
        {
            using var archive = RarArchive.OpenArchive(path);
            using var reader = ReaderFactory.OpenReader(path);
            using var entries = archive.Entries.GetEnumerator();
            foreach (var time in expected)
            {
                Assert.True(entries.MoveNext());
                Check(time, entries.Current.LastModifiedTime);
                Assert.True(reader.MoveToNextEntry());
                Check(time, reader.Entry.LastModifiedTime);
            }
        }

        static void Check(DateTime expectedTime, DateTime? actual)
        {
            Assert.Equal(expectedTime, actual);
            Assert.Equal(expectedTime.Kind, actual?.Kind);
        }
    }
}
