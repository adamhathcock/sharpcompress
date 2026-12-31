using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Streams;

[Collection(SharedArrayPoolCollection.Name)]
public class RarLifetimeTests : TestBase
{
    private const int MinimumWindowSize = 0x40000;

    [Theory]
    [InlineData("Rar.rar", true)]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar5.rar", true)]
    [InlineData("Rar5.rar", false)]
    public async Task Reader_Async_Dispose_Releases_Unpacker_Window(string filename, bool leaveOpen)
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        using var pool = new SharedArrayPoolRecorder();
        await using var reader = await ReaderFactory.OpenAsyncReader(
            input,
            new ReaderOptions { LeaveStreamOpen = leaveOpen },
            CancellationToken.None
        );
        while (await reader.MoveToNextEntryAsync(CancellationToken.None))
        {
            if (!reader.Entry.IsDirectory)
            {
                await reader.WriteEntryToAsync(Stream.Null, CancellationToken.None);
            }
        }

        Assert.Contains(pool.ActiveLengths<byte>(), length => length >= MinimumWindowSize);

        await reader.DisposeAsync();
        await reader.DisposeAsync();
        ((IDisposable)reader).Dispose();

        pool.AssertAllReturned();
        Assert.Equal(leaveOpen, input.CanRead);
    }

    [Theory]
    [InlineData("Rar.rar", true)]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar5.rar", true)]
    [InlineData("Rar5.rar", false)]
    public async Task Archive_Async_Dispose_Releases_Unpacker_Window(
        string filename,
        bool leaveOpen
    )
    {
        using var input = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        using var pool = new SharedArrayPoolRecorder();
        await using var archive = await RarArchive.OpenAsyncArchive(
            input,
            new ReaderOptions { LeaveStreamOpen = leaveOpen },
            CancellationToken.None
        );
        await foreach (var entry in archive.EntriesAsync.Where(entry => !entry.IsDirectory))
        {
            var stream = await entry.OpenEntryStreamAsync(CancellationToken.None);
            await using var scope = stream.DisposeAsyncScope().ConfigureAwait(false);
            await stream.CopyToAsync(Stream.Null, Constants.BufferSize, CancellationToken.None);
        }

        var rarArchive = (RarArchive)archive;
        Assert.Contains(pool.ActiveLengths<byte>(), length => length >= MinimumWindowSize);

        await archive.DisposeAsync();
        await archive.DisposeAsync();
        rarArchive.Dispose();

        pool.AssertAllReturned();
        Assert.Equal(leaveOpen, input.CanRead);
    }
}
