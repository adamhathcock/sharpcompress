using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarConcatenatedBZip2Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_BZip2_Reads_All_Concatenated_Streams(bool useAsync)
    {
        var expected = new Dictionary<string, byte[]>
        {
            ["first.bin"] = CreateData(5000),
            ["second.bin"] = CreateData(4000),
        };
        using var archive = new MemoryStream();
        CompressInParts(CreateTar(expected), archive);
        archive.Position = 0;

        var actual = await ReadEntries(new ForwardOnlyStream(archive), useAsync);

        Assert.Equal(expected, actual);
    }

    // pbzip2 also compresses each part of a file to its own bzip2 stream.
    private static void CompressInParts(byte[] tar, Stream output)
    {
        const int partSize = 3000;
        for (var offset = 0; offset < tar.Length; offset += partSize)
        {
            using var part = BZip2Stream.Create(
                output,
                CompressionMode.Compress,
                decompressConcatenated: false,
                leaveOpen: true
            );
            part.Write(tar, offset, Math.Min(partSize, tar.Length - offset));
        }
    }

    private static async Task<Dictionary<string, byte[]>> ReadEntries(Stream stream, bool useAsync)
    {
        var entries = new Dictionary<string, byte[]>();
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(stream),
                cancellationToken: token
            );
            while (await reader.MoveToNextEntryAsync(token))
            {
                using var content = new MemoryStream();
                await reader.WriteEntryToAsync(content, token);
                entries.Add(reader.Entry.Key!, content.ToArray());
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(stream);
            while (reader.MoveToNextEntry())
            {
                using var content = new MemoryStream();
                reader.WriteEntryTo(content);
                entries.Add(reader.Entry.Key!, content.ToArray());
            }
        }
        return entries;
    }

    private static byte[] CreateTar(Dictionary<string, byte[]> entries)
    {
        using var output = new MemoryStream();
        using (
            var writer = new TarWriter(
                output,
                new TarWriterOptions(CompressionType.None, finalizeArchiveOnClose: true)
                {
                    LeaveStreamOpen = true,
                }
            )
        )
        {
            foreach (var entry in entries)
            {
                using var source = new MemoryStream(entry.Value);
                writer.Write(entry.Key, source, null);
            }
        }
        return output.ToArray();
    }

    private static byte[] CreateData(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        return data;
    }
}
