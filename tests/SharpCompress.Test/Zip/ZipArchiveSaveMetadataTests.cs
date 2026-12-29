using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipArchiveSaveMetadataTests
{
    private const int UnixHost = 3;
    private const uint Executable = 0x81ED0000; // 0100755
    private const uint SymbolicLink = 0xA1FF0000; // 0120777
    private const uint Directory = 0x41C00010; // 040700 and the DOS directory flag

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SaveTo_Keeps_Metadata_Of_Existing_Entries(bool async, bool openFirst)
    {
        var saved = await SaveWithNewEntryAsync(
            CreateArchive(),
            new ZipWriterOptions(CompressionType.Deflate),
            async,
            openFirst
        );

        Assert.Equal(
            [
                ("run.sh", UnixHost, Executable, "entry comment"),
                ("link", UnixHost, SymbolicLink, ""),
                ("dir/", UnixHost, Directory, ""),
                ("new.txt", 0, 0x81000000, ""),
            ],
            ReadCentralDirectory(saved)
        );
        using var archive = ZipArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(4, archive.Entries.Count());
        Assert.Equal("archive comment", ((ZipVolume)archive.Volumes.Single()).Comment);
        using var link = new StreamReader(
            archive.Entries.Single(e => e.Key == "link").OpenEntryStream()
        );
        Assert.Equal("run.sh", await link.ReadToEndAsync());
    }

    [Theory]
    [InlineData(false, "new comment")]
    [InlineData(true, "new comment")]
    [InlineData(false, "")]
    [InlineData(true, "")]
    public async Task SaveTo_Uses_Archive_Comment_From_Options(bool async, string comment)
    {
        var saved = await SaveWithNewEntryAsync(
            CreateArchive(),
            new ZipWriterOptions(CompressionType.Deflate) { ArchiveComment = comment },
            async,
            openFirst: false
        );

        using var archive = ZipArchive.OpenArchive(new MemoryStream(saved));
        Assert.Equal(4, archive.Entries.Count());
        Assert.Equal(comment, ((ZipVolume)archive.Volumes.Single()).Comment);
    }

    private static async Task<byte[]> SaveWithNewEntryAsync(
        byte[] source,
        ZipWriterOptions options,
        bool async,
        bool openFirst
    )
    {
        using var output = new MemoryStream();
        var content = new MemoryStream([1]);
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(new MemoryStream(source));
            if (openFirst)
            {
                await foreach (var entry in archive.EntriesAsync)
                {
                    using var stream = await entry.OpenEntryStreamAsync();
                }
            }
            await archive.AddEntryAsync("new.txt", content, closeStream: true);
            await archive.SaveToAsync(output, options);
        }
        else
        {
            using var archive = ZipArchive.OpenArchive(new MemoryStream(source));
            if (openFirst)
            {
                foreach (var entry in archive.Entries)
                {
                    using var stream = entry.OpenEntryStream();
                }
            }
            archive.AddEntry("new.txt", content, closeStream: true);
            archive.SaveTo(output, options);
        }
        return output.ToArray();
    }

    // The writer has no public option for attributes, so set them in the central directory.
    private static byte[] CreateArchive()
    {
        using var output = new MemoryStream();
        var options = new ZipWriterOptions(CompressionType.Deflate)
        {
            ArchiveComment = "archive comment",
        };
        using (var writer = new ZipWriter(output, options))
        {
            writer.Write(
                "run.sh",
                new MemoryStream(Encoding.ASCII.GetBytes("#!/bin/sh\n")),
                new ZipWriterEntryOptions { EntryComment = "entry comment" }
            );
            writer.Write(
                "link",
                new MemoryStream(Encoding.ASCII.GetBytes("run.sh")),
                (DateTime?)null
            );
            writer.WriteDirectory("dir", null);
        }

        var bytes = output.ToArray();
        uint[] attributes = [Executable, SymbolicLink, Directory];
        var index = 0;
        foreach (var offset in GetCentralDirectoryOffsets(bytes))
        {
            bytes[offset + 5] = UnixHost;
            BitConverter.GetBytes(attributes[index++]).CopyTo(bytes, offset + 38);
        }
        return bytes;
    }

    private static List<(
        string Name,
        int Host,
        uint Attributes,
        string Comment
    )> ReadCentralDirectory(byte[] bytes) =>
        GetCentralDirectoryOffsets(bytes)
            .Select(offset =>
            {
                var nameLength = BitConverter.ToUInt16(bytes, offset + 28);
                var extraLength = BitConverter.ToUInt16(bytes, offset + 30);
                var commentLength = BitConverter.ToUInt16(bytes, offset + 32);
                return (
                    Encoding.UTF8.GetString(bytes, offset + 46, nameLength),
                    (int)bytes[offset + 5],
                    BitConverter.ToUInt32(bytes, offset + 38),
                    Encoding.UTF8.GetString(
                        bytes,
                        offset + 46 + nameLength + extraLength,
                        commentLength
                    )
                );
            })
            .ToList();

    private static IEnumerable<int> GetCentralDirectoryOffsets(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length - 46; i++)
        {
            if (BitConverter.ToUInt32(bytes, i) == 0x02014b50)
            {
                yield return i;
            }
        }
    }
}
