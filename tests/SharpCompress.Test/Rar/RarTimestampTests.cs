using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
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
        // The first two files have extended time modes 0xB and 0xF respectively.
        await CheckModificationTimes(
            "Rar.none.rar",
            useAsync,
            new DateTime(2002, 5, 19, 8, 43, 42, DateTimeKind.Local).AddTicks(3_278_080),
            new DateTime(2011, 7, 5, 17, 0, 17, DateTimeKind.Local).AddTicks(884_179)
        );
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
