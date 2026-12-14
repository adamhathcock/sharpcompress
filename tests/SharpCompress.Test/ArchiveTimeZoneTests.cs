using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Services;
using SharpCompress.Writers;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test;

public class ArchiveTimeZoneTests : TestBase
{
    [Theory]
    [InlineData(ArchiveType.GZip)]
    [InlineData(ArchiveType.Tar)]
    [InlineData(ArchiveType.Zip)]
    public void Newly_Added_Entries_Expose_Local_Time(ArchiveType format)
    {
        using var scope = TestTime.Freeze(330);
        using IWritableArchive archive = format switch
        {
            ArchiveType.GZip => GZipArchive.CreateArchive(),
            ArchiveType.Tar => TarArchive.CreateArchive(),
            ArchiveType.Zip => ZipArchive.CreateArchive(),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        using var data = new MemoryStream([1]);
        var entry = archive.AddEntry("a", data, false, data.Length, TestTime.Utc);
        Assert.Equal(TestTime.LocalAt(330), entry.LastModifiedTime);
        Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
        if (format != ArchiveType.GZip)
        {
            var wallTime = DateTime.SpecifyKind(TestTime.Utc, DateTimeKind.Unspecified);
            var directory = archive.AddDirectoryEntry("b", wallTime);
            Assert.Equal(wallTime, directory.LastModifiedTime);
            Assert.Equal(DateTimeKind.Local, directory.LastModifiedTime?.Kind);
            Assert.Null(archive.AddDirectoryEntry("c").LastModifiedTime);
        }
    }

    [Fact]
    public async Task SevenZip_Exposes_All_Three_Local_File_Times()
    {
        using var scope = TestTime.Freeze(330);
        var path = Path.Combine(TEST_ARCHIVES_PATH, "7Zip.EmptyStream.7z");
        using var archive = ArchiveFactory.OpenArchive(path);
        Check(archive.Entries.First());
        await using var asyncArchive = await ArchiveFactory.OpenAsyncArchive(
            path,
            cancellationToken: TestContext.Current.CancellationToken
        );
        Check(await asyncArchive.EntriesAsync.FirstAsync());

        static void Check(IEntry entry)
        {
            Assert.Equal("NewFolder", entry.Key);
            var local = new DateTime(2025, 11, 24, 9, 59, 32, DateTimeKind.Local);
            Assert.Equal(local.AddTicks(5_614_000), entry.LastModifiedTime);
            Assert.Equal(local.AddTicks(5_614_000), entry.CreatedTime);
            Assert.Equal(local.AddSeconds(1).AddTicks(6_258_711), entry.LastAccessedTime);
            Assert.Equal(DateTimeKind.Local, entry.CreatedTime?.Kind);
            Assert.Equal(DateTimeKind.Local, entry.LastAccessedTime?.Kind);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task File_Modification_Time_Survives_Changing_Zones(bool useArchive, bool useAsync)
    {
        var token = TestContext.Current.CancellationToken;
        var source = new FileInfo(GetScratchPath("source.txt"));
        File.WriteAllText(source.FullName, "contents");
        var modified = TestTime.Instant.AddDays(-1);
        source.LastWriteTimeUtc = modified.UtcDateTime;
        using var output = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true);
        using (TestTime.Freeze(330))
        {
            if (useArchive && useAsync)
            {
                await using var archive = await TarArchive.CreateAsyncArchive();
                await archive.AddEntryAsync(source.Name, source);
                await archive.SaveToAsync(output, options, token);
            }
            else if (useArchive)
            {
                using var archive = TarArchive.CreateArchive();
                archive.AddEntry(source.Name, source);
                archive.SaveTo(output, options);
            }
            else if (useAsync)
            {
                await using var writer = new TarWriter(output, options);
                await writer.WriteAsync(source.Name, source, token);
            }
            else
            {
                using var writer = new TarWriter(output, options);
                writer.Write(source.Name, source);
            }
        }

        using var scope = TestTime.Freeze(-480);
        var destination = GetScratch2Path(source.Name);
        var expectedLocal = TestTime.LocalAt(-480, modified.ToUnixTimeSeconds());
        output.Position = 0;
        if (useAsync)
        {
            await using var archive = await TarArchive.OpenAsyncArchive(
                output,
                cancellationToken: token
            );
            var entry = await archive.EntriesAsync.SingleAsync();
            Assert.Equal(expectedLocal, entry.LastModifiedTime);
            await entry.WriteToFileAsync(destination, cancellationToken: token);
        }
        else
        {
            using var archive = TarArchive.OpenArchive(output);
            var entry = Assert.Single(archive.Entries);
            Assert.Equal(expectedLocal, entry.LastModifiedTime);
            entry.WriteToFile(destination);
        }
        Assert.Equal(modified.UtcDateTime, File.GetLastWriteTimeUtc(destination));
    }

    [Theory]
    [InlineData(ArchiveType.Tar, CompressionType.None)]
    [InlineData(ArchiveType.SevenZip, CompressionType.LZMA)]
    [InlineData(ArchiveType.GZip, CompressionType.GZip)]
    public void Writers_Interpret_Unspecified_Time_In_The_Writing_Zone(
        ArchiveType format,
        CompressionType compression
    )
    {
        using var output = new MemoryStream();
        var options = new WriterOptions(compression) { LeaveStreamOpen = true };
        using (TestTime.Freeze(330))
        using (var writer = WriterFactory.OpenWriter(output, format, options))
        {
            using var data = new MemoryStream([1]);
            var wallTime = DateTime.SpecifyKind(TestTime.LocalAt(330), DateTimeKind.Unspecified);
            writer.Write("a", data, wallTime);
        }

        using var scope = TestTime.Freeze(-480);
        output.Position = 0;
        using var archive = ArchiveFactory.OpenArchive(output);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(TestTime.LocalAt(-480), entry.LastModifiedTime);
        Assert.Equal(DateTimeKind.Local, entry.LastModifiedTime?.Kind);
    }

    [Theory]
    [InlineData(ArchiveType.Tar, CompressionType.None)]
    [InlineData(ArchiveType.SevenZip, CompressionType.LZMA)]
    public void Local_Timestamps_Cross_Daylight_Saving_And_Zone_Boundaries(
        ArchiveType format,
        CompressionType compression
    )
    {
#if WINDOWS
        const string pacific = "Pacific Standard Time";
#else
        const string pacific = "America/Los_Angeles";
#endif
        var clock = new FakeTimeProvider(TestTime.Instant);
        clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById(pacific));
        using var output = new MemoryStream();
        var options = new WriterOptions(compression) { LeaveStreamOpen = true };
        using (LibraryDefaults.UseTimeProvider(clock))
        using (var writer = WriterFactory.OpenWriter(output, format, options))
        {
            // Two seconds apart in UTC, across the spring-forward gap in California.
            using var first = new MemoryStream([1]);
            using var second = new MemoryStream([2]);
            writer.Write("before", first, new DateTime(2024, 3, 10, 1, 59, 58, DateTimeKind.Local));
            writer.Write("after", second, new DateTime(2024, 3, 10, 3, 0, 0, DateTimeKind.Local));
        }

        using var scope = TestTime.Freeze(330);
        output.Position = 0;
        using var archive = ArchiveFactory.OpenArchive(output);
        var times = archive.Entries.ToDictionary(
            entry => entry.Key!,
            entry => entry.LastModifiedTime
        );
        Assert.Equal(new DateTime(2024, 3, 10, 15, 29, 58), times["before"]);
        Assert.Equal(new DateTime(2024, 3, 10, 15, 30, 0), times["after"]);
        Assert.All(times.Values, time => Assert.Equal(DateTimeKind.Local, time?.Kind));
    }
}
