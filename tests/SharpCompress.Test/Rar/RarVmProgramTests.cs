using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarVmProgramTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Custom_Filter_Is_Rejected(bool useArchive, bool useAsync)
    {
        using var timeout = new CancellationTokenSource();
        var extraction = Task.Run(() => ExtractAsync(useArchive, useAsync, timeout.Token));
        var finished = await Task.WhenAny(
            extraction,
            Task.Delay(TimeSpan.FromSeconds(30), timeout.Token)
        );
        Assert.Same(extraction, finished);
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => extraction);
        Assert.Contains("RAR VM", error.Message);
        timeout.Cancel();
    }

    private static async Task ExtractAsync(
        bool useArchive,
        bool useAsync,
        CancellationToken cancellationToken
    )
    {
        using var input = new MemoryStream(_jumpPastEnd);
        if (useArchive && useAsync)
        {
            await using var archive = await RarArchive.OpenAsyncArchive(
                input,
                cancellationToken: cancellationToken
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                await entry.WriteToAsync(Stream.Null, cancellationToken: cancellationToken);
            }
        }
        else if (useArchive)
        {
            using var archive = RarArchive.OpenArchive(input);
            archive.Entries.Single().WriteTo(Stream.Null);
        }
        else if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                input,
                cancellationToken: cancellationToken
            );
            Assert.True(await reader.MoveToNextEntryAsync(cancellationToken));
            await reader.WriteEntryToAsync(Stream.Null, cancellationToken);
        }
        else
        {
            using var reader = RarReader.OpenReader(input);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryTo(Stream.Null);
        }
    }

    // RAR 2.9 (-m3) entry "a.txt": a filter over bytes 0-7 with the two-byte program 40 40
    // ("JMP 2", one past its last instruction; it used to never end), then the 8 bytes
    // of literal data. The file CRC matches the unfiltered bytes.
    // csharpier-ignore
    private static readonly byte[] _jumpPastEnd =
    [
        0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x00, 0xcf, 0x90, 0x73, 0x00, 0x00,
        0x0d, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x18, 0x5f, 0x74, 0x00,
        0x80, 0x25, 0x00, 0x19, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x02,
        0x18, 0x19, 0x61, 0x4b, 0x00, 0x31, 0x8e, 0x5a, 0x1d, 0x33, 0x05, 0x00,
        0x20, 0x00, 0x00, 0x00, 0x61, 0x2e, 0x74, 0x78, 0x74, 0x08, 0xc0, 0x80,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0c, 0xb0, 0x8d, 0xfe, 0xcc, 0xb7,
        0xff, 0x7d, 0x20, 0x00, 0x10, 0x12, 0x02, 0x05, 0x10, 0x60, 0xc4, 0x3d,
        0x7b, 0x00, 0x40, 0x07, 0x00,
    ];
}
