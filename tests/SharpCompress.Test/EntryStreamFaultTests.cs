using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test;

public class EntryStreamFaultTests
{
    // The CRC check would also report a short entry, and hide a decoder that doesn't.
    private static readonly ReaderOptions Options = ReaderOptions.ForExternalStream with
    {
        CheckCrc = false,
    };

    [Theory]
    [InlineData("Arj.method1.arj", 2, typeof(IncompleteArchiveException))]
    [InlineData("Arj.method4.arj", 2, typeof(IncompleteArchiveException))]
    [InlineData("Ace.store.ace", 4, typeof(IncompleteArchiveException))]
    [InlineData("Arc.uncompressed.arc", 2, typeof(IncompleteArchiveException))]
    [InlineData("Arc.squeezed.arc", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.deflate.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Arj.method4.largefile.arj", 1, typeof(IncompleteArchiveException))]
    [InlineData("Zip.deflate.dd.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.none.datadescriptors.zip", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.implode.zip", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.ppmd.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Zip.reduce1.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.shrink.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Rar.rar", 3, typeof(IncompleteArchiveException))]
    [InlineData("Rar5.rar", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.lzma.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Tar.tar.lz", 5, typeof(IncompleteArchiveException))]
    [InlineData("Tar.tar.xz", 5, typeof(DataErrorException))]
    public void Truncated_Decoder_Fails_Once(string file, int entryNumber, Type error)
    {
        using var input = HalfArchive(file);
        using (var reader = ReaderFactory.OpenReader(input, Options))
        {
            for (var i = 1; i < entryNumber; ++i)
            {
                Assert.True(reader.MoveToNextEntry());
                reader.WriteEntryTo(Stream.Null);
            }
            Assert.True(reader.MoveToNextEntry());
            using (var entry = reader.OpenEntryStream())
            {
                Assert.Throws(error, () => entry.CopyTo(Stream.Null, 8192));
                Assert.Throws<InvalidOperationException>(() => entry.ReadByte());
            }
            Assert.True(reader.Cancelled);
            Assert.Throws<ReaderCancelledException>(() => reader.MoveToNextEntry());
        }
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData("Arj.method1.arj", 2, typeof(IncompleteArchiveException))]
    [InlineData("Arj.method4.arj", 2, typeof(IncompleteArchiveException))]
    [InlineData("Ace.store.ace", 4, typeof(IncompleteArchiveException))]
    [InlineData("Arc.uncompressed.arc", 2, typeof(IncompleteArchiveException))]
    [InlineData("Arc.squeezed.arc", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.deflate.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Arj.method4.largefile.arj", 1, typeof(IncompleteArchiveException))]
    [InlineData("Zip.deflate.dd.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.none.datadescriptors.zip", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.implode.zip", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.ppmd.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Zip.reduce1.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Zip.shrink.zip", 3, typeof(IncompleteArchiveException))]
    [InlineData("Rar.rar", 3, typeof(IncompleteArchiveException))]
    [InlineData("Rar5.rar", 2, typeof(IncompleteArchiveException))]
    [InlineData("Zip.lzma.zip", 5, typeof(IncompleteArchiveException))]
    [InlineData("Tar.tar.lz", 5, typeof(IncompleteArchiveException))]
    public async Task Truncated_Decoder_Fails_Once_Async(string file, int entryNumber, Type error)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = HalfArchive(file);
        await using (var reader = await ReaderFactory.OpenAsyncReader(input, Options, token))
        {
            for (var i = 1; i < entryNumber; ++i)
            {
                Assert.True(await reader.MoveToNextEntryAsync(token));
                await reader.WriteEntryToAsync(Stream.Null, token);
            }
            Assert.True(await reader.MoveToNextEntryAsync(token));
            await using (var entry = await reader.OpenEntryStreamAsync(token))
            {
                await Assert.ThrowsAsync(error, () => entry.CopyToAsync(Stream.Null, 8192, token));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    entry.ReadAsync(new byte[1], 0, 1, token)
                );
            }
            Assert.True(reader.Cancelled);
            await Assert.ThrowsAsync<ReaderCancelledException>(async () =>
                await reader.MoveToNextEntryAsync(token)
            );
        }
        Assert.True(input.CanRead);
    }

    [Theory]
    [InlineData("Ace.store.ace", 4)]
    [InlineData("Arc.uncompressed.arc", 2)]
    [InlineData("Arj.method1.arj", 2)]
    [InlineData("Rar.rar", 3)]
    [InlineData("Rar5.rar", 2)]
    [InlineData("Zip.deflate.zip", 5)]
    public async Task Skipping_Truncated_Entry_Fails(string file, int entryNumber)
    {
        var token = TestContext.Current.CancellationToken;
        // The reader seeks over entries only in a stream that it owns.
        foreach (var leaveOpen in new[] { true, false })
        {
            var options = new ReaderOptions { LeaveStreamOpen = leaveOpen };
            using (var reader = ReaderFactory.OpenReader(HalfArchive(file), options))
            {
                for (var i = 1; i <= entryNumber; ++i)
                {
                    Assert.True(reader.MoveToNextEntry());
                }
                Assert.Throws<IncompleteArchiveException>(() => reader.MoveToNextEntry());
            }

            await using var asyncReader = await ReaderFactory.OpenAsyncReader(
                HalfArchive(file),
                options,
                token
            );
            for (var i = 1; i <= entryNumber; ++i)
            {
                Assert.True(await asyncReader.MoveToNextEntryAsync(token));
            }
            await Assert.ThrowsAsync<IncompleteArchiveException>(async () =>
                await asyncReader.MoveToNextEntryAsync(token)
            );
        }
    }

    private static MemoryStream HalfArchive(string file)
    {
        var bytes = File.ReadAllBytes(Path.Combine(TestBase.TEST_ARCHIVES_PATH, file));
        return new MemoryStream(bytes, 0, bytes.Length / 2, writable: false);
    }
}
