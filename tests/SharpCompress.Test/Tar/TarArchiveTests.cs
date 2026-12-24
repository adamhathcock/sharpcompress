using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Readers;
using SharpCompress.Readers.Tar;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarArchiveTests : ArchiveTests
{
    public TarArchiveTests() => UseExtensionInsteadOfNameToVerify = true;

    [Fact]
    public void TarArchiveStreamRead() => ArchiveStreamRead("Tar.tar");

    [Fact]
    public void TarArchivePathRead() => ArchiveFileRead("Tar.tar");

    [Fact]
    public void TarArchiveStreamRead_Throws_On_NonSeekable_Stream()
    {
        using Stream stream = new ForwardOnlyStream(
            File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"))
        );

        Assert.Throws<ArgumentException>(() => ArchiveFactory.OpenArchive(stream));
    }

    [Fact]
    public void TarArchiveStreamRead_Throws_On_Unreadable_Stream()
    {
        using var unreadable = new TestStream(
            File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar")),
            false,
            true,
            true
        );

        Assert.Throws<ArgumentException>(() => TarArchive.OpenArchive(unreadable));
    }

    [Fact]
    public void TarArchive_StreamCollection_Throws_On_NonSeekable_Stream()
    {
        using var nonSeekable = new ForwardOnlyStream(new MemoryStream());
        using var seekable = new MemoryStream();

        Assert.Throws<ArgumentException>(() => TarArchive.OpenArchive([nonSeekable, seekable]));
    }

    [Fact]
    public void Tar_FileName_Exactly_100_Characters()
    {
        var archive = "Tar_FileName_Exactly_100_Characters.tar";

        // create the 100 char filename
        var filename =
            "filename_with_exactly_100_characters_______________________________________________________________X";

        // Step 1: create a tar file containing a file with the test name
        using (Stream stream = File.OpenWrite(Path.Combine(SCRATCH2_FILES_PATH, archive)))
        using (
            var writer = WriterFactory.OpenWriter(
                stream,
                ArchiveType.Tar,
                new WriterOptions(CompressionType.None)
            )
        )
        using (Stream inputStream = new MemoryStream())
        {
            var sw = new StreamWriter(inputStream);
            sw.Write("dummy filecontent");
            sw.Flush();

            inputStream.Position = 0;
            writer.Write(filename, inputStream, null);
        }

        // Step 2: check if the written tar file can be read correctly
        var unmodified = Path.Combine(SCRATCH2_FILES_PATH, archive);
        using (var archive2 = ArchiveFactory.OpenArchive(unmodified))
        {
            Assert.Equal(1, archive2.Entries.Count());
            Assert.Contains(filename, archive2.Entries.Select(entry => entry.Key));

            foreach (var entry in archive2.Entries)
            {
                using (var sr = new StreamReader(entry.OpenEntryStream()))
                {
                    Assert.Equal("dummy filecontent", sr.ReadLine());
                }
            }
        }
    }

    [Fact]
    public void Tar_NonUstarArchiveWithLongNameDoesNotSkipEntriesAfterTheLongOne()
    {
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "very long filename.tar");
        using var archive = ArchiveFactory.OpenArchive(unmodified);
        Assert.Equal(5, archive.Entries.Count());
        Assert.Contains("very long filename/", archive.Entries.Select(entry => entry.Key));
        Assert.Contains(
            "very long filename/very long filename very long filename very long filename very long filename very long filename very long filename very long filename very long filename very long filename very long filename.jpg",
            archive.Entries.Select(entry => entry.Key)
        );
        Assert.Contains("z_file 1.txt", archive.Entries.Select(entry => entry.Key));
        Assert.Contains("z_file 2.txt", archive.Entries.Select(entry => entry.Key));
        Assert.Contains("z_file 3.txt", archive.Entries.Select(entry => entry.Key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_SaveTo_Keeps_Entry_Modes(bool useAsync)
    {
        var source = new MemoryStream();
        using (var writer = new TarWriter(source, new TarWriterOptions(CompressionType.None, true)))
        {
            writer.WriteDirectory(
                "private",
                null,
                new TarEntryMetadata { Mode = Convert.ToInt64("700", 8) }
            );
            writer.Write(
                "run.sh",
                new MemoryStream(Encoding.UTF8.GetBytes("echo hi")),
                null,
                null,
                new TarEntryMetadata { Mode = Convert.ToInt64("755", 8) }
            );
            writer.Write(
                "key.pem",
                new MemoryStream(Encoding.UTF8.GetBytes("secret")),
                null,
                null,
                new TarEntryMetadata { Mode = Convert.ToInt64("600", 8) }
            );
        }
        source.Position = 0;

        var saved = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true);
        if (useAsync)
        {
            await using var archive = await TarArchive.OpenAsyncArchive(source);
            await archive.SaveToAsync(saved, options);
        }
        else
        {
            using var archive = TarArchive.OpenArchive(source);
            archive.SaveTo(saved, options);
        }
        saved.Position = 0;

        using var reread = TarArchive.OpenArchive(saved);
        var modes = reread.Entries.ToDictionary(e => e.Key!.TrimEnd('/'), e => ((TarEntry)e).Mode);
        // The public directory mode includes the legacy 01000 marker.
        Assert.Equal(Convert.ToInt64("1700", 8), modes["private"]);
        Assert.Equal(Convert.ToInt64("755", 8), modes["run.sh"]);
        Assert.Equal(Convert.ToInt64("600", 8), modes["key.pem"]);
    }

    [Fact]
    public void Tar_VeryLongFilepathReadback()
    {
        var archive = "Tar_VeryLongFilepathReadback.tar";

        // create a very long filename
        var longFilename = "";
        for (var i = 0; i < 600; i = longFilename.Length)
        {
            longFilename += i.ToString("D10") + "-";
        }

        longFilename += ".txt";

        // Step 1: create a tar file containing a file with a long name
        using (Stream stream = File.OpenWrite(Path.Combine(SCRATCH2_FILES_PATH, archive)))
        using (
            var writer = WriterFactory.OpenWriter(
                stream,
                ArchiveType.Tar,
                new WriterOptions(CompressionType.None)
            )
        )
        using (Stream inputStream = new MemoryStream())
        {
            var sw = new StreamWriter(inputStream);
            sw.Write("dummy filecontent");
            sw.Flush();

            inputStream.Position = 0;
            writer.Write(longFilename, inputStream, null);
        }

        // Step 2: check if the written tar file can be read correctly
        var unmodified = Path.Combine(SCRATCH2_FILES_PATH, archive);
        using (var archive2 = ArchiveFactory.OpenArchive(unmodified))
        {
            Assert.Equal(1, archive2.Entries.Count());
            Assert.Contains(longFilename, archive2.Entries.Select(entry => entry.Key));

            foreach (var entry in archive2.Entries)
            {
                using (var sr = new StreamReader(entry.OpenEntryStream()))
                {
                    Assert.Equal("dummy filecontent", sr.ReadLine());
                }
            }
        }
    }

    [Fact]
    public void Tar_UstarArchivePathReadLongName()
    {
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "ustar with long names.tar");
        using var archive = ArchiveFactory.OpenArchive(unmodified);
        Assert.Equal(6, archive.Entries.Count());
        Assert.Contains("Directory/", archive.Entries.Select(entry => entry.Key));
        Assert.Contains(
            "Directory/Some file with veeeeeeeeeery loooooooooong name",
            archive.Entries.Select(entry => entry.Key)
        );
        Assert.Contains(
            "Directory/Directory with veeeeeeeeeery loooooooooong name/",
            archive.Entries.Select(entry => entry.Key)
        );
        Assert.Contains(
            "Directory/Directory with veeeeeeeeeery loooooooooong name/Some file with veeeeeeeeeery loooooooooong name",
            archive.Entries.Select(entry => entry.Key)
        );
        Assert.Contains(
            "Directory/Directory with veeeeeeeeeery loooooooooong name/Directory with veeeeeeeeeery loooooooooong name/",
            archive.Entries.Select(entry => entry.Key)
        );
        Assert.Contains(
            "Directory/Directory with veeeeeeeeeery loooooooooong name/Directory with veeeeeeeeeery loooooooooong name/Some file with veeeeeeeeeery loooooooooong name",
            archive.Entries.Select(entry => entry.Key)
        );
    }

    [Fact]
    public void Tar_PaxLocalHeader_Archive()
    {
        using var scope = TestTime.Freeze(330);
        var archivePath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.PaxLocalHeader.tar");
        using var archive = TarArchive.OpenArchive(archivePath);

        var firstEntry = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "pax/overridden-name.txt");
        Assert.Equal(10, firstEntry.Size);
        Assert.Equal(1234, firstEntry.UserId);
        Assert.Equal(2345, firstEntry.GroupId);
        Assert.Equal(Convert.ToInt64("640", 8), firstEntry.Mode);

        var expectedTime = TestTime.LocalAt(330, 1700000000);
        Assert.Equal(expectedTime, firstEntry.LastModifiedTime);

        var secondEntry = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "second.txt");
        Assert.Equal(2, secondEntry.Size);
        Assert.Equal(11, secondEntry.UserId);
        Assert.Equal(22, secondEntry.GroupId);
        Assert.Equal(Convert.ToInt64("644", 8), secondEntry.Mode);
    }

    [Fact]
    public void Tar_PaxLocalHeader_Link_Archive()
    {
        var archivePath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.PaxLocalHeader.Link.tar");
        using var archive = TarArchive.OpenArchive(archivePath);

        var entry = (TarArchiveEntry)archive.Entries.Single();
        Assert.Equal("pax/link-entry", entry.Key);
        Assert.Equal("pax/target-entry", entry.LinkTarget);
    }

    [Fact]
    public void Tar_PaxGlobalHeader_Archive()
    {
        using var scope = TestTime.Freeze(-480);
        var archivePath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.PaxGlobalHeader.tar");
        using var archive = TarArchive.OpenArchive(archivePath);

        var globalTime = TestTime.LocalAt(-480, 1700000100);
        var localOverrideTime = TestTime.LocalAt(-480, 1700000200);

        var firstEntry = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "global-one.txt");
        Assert.Equal(4000, firstEntry.UserId);
        Assert.Equal(5000, firstEntry.GroupId);
        Assert.Equal(Convert.ToInt64("640", 8), firstEntry.Mode);
        Assert.Equal(globalTime, firstEntry.LastModifiedTime);

        var secondEntry = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "global-local-override.txt");
        Assert.Equal(4010, secondEntry.UserId);
        Assert.Equal(5010, secondEntry.GroupId);
        Assert.Equal(Convert.ToInt64("600", 8), secondEntry.Mode);
        Assert.Equal(localOverrideTime, secondEntry.LastModifiedTime);

        var thirdEntry = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "global-three.txt");
        Assert.Equal(4000, thirdEntry.UserId);
        Assert.Equal(5000, thirdEntry.GroupId);
        Assert.Equal(Convert.ToInt64("640", 8), thirdEntry.Mode);
        Assert.Equal(globalTime, thirdEntry.LastModifiedTime);
    }

    [Fact]
    public void Tar_PaxGlobalHeader_Link_Archive()
    {
        var archivePath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.PaxGlobalHeader.Link.tar");
        using var archive = TarArchive.OpenArchive(archivePath);

        var globalLink = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "global-link");
        Assert.Equal("global-target", globalLink.LinkTarget);
        Assert.Equal(4100, globalLink.UserId);
        Assert.Equal(5100, globalLink.GroupId);
        Assert.Equal(Convert.ToInt64("777", 8), globalLink.Mode);

        var localOverrideLink = (TarArchiveEntry)
            archive.Entries.Single(entry => entry.Key == "local-link-override");
        Assert.Equal("local-target", localOverrideLink.LinkTarget);
        Assert.Equal(4100, localOverrideLink.UserId);
        Assert.Equal(5100, localOverrideLink.GroupId);
        Assert.Equal(Convert.ToInt64("777", 8), localOverrideLink.Mode);
    }

    [Fact]
    public void Tar_Create_New()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Tar.tar");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Tar.noEmptyDirs.tar");

        // var aropt = new Ar

        using (var archive = TarArchive.CreateArchive())
        {
            archive.AddAllFromDirectory(ORIGINAL_FILES_PATH);
            var twopt = new TarWriterOptions(CompressionType.None, true)
            {
                ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(866) },
            };
            archive.SaveTo(scratchPath, twopt);
        }
        CompareArchivesByPath(unmodified, scratchPath);
    }

#if NET8_0_OR_GREATER
    [Fact]
    public void Tar_Create_New_Stores_Symlinked_File_Contents()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
        File.WriteAllBytes(Path.Combine(SCRATCH2_FILES_PATH, "data.bin"), data);
        File.CreateSymbolicLink(Path.Combine(SCRATCH2_FILES_PATH, "link.bin"), "data.bin");

        using var stream = new MemoryStream();
        using (var archive = TarArchive.CreateArchive())
        {
            archive.AddAllFromDirectory(SCRATCH2_FILES_PATH);
            archive.SaveTo(stream, new TarWriterOptions(CompressionType.None, true));
        }

        stream.Position = 0;
        using var reader = TarArchive.OpenArchive(stream);
        var link = reader.Entries.Single(entry =>
            entry.Key.NotNull().EndsWith("link.bin", StringComparison.Ordinal)
        );
        using var content = new MemoryStream();
        using (var entryStream = link.OpenEntryStream())
        {
            entryStream.CopyTo(content);
        }
        Assert.Equal(data, content.ToArray());
    }
#endif

    [Fact]
    public void Tar_Random_Write_Add()
    {
        var jpg = Path.Combine(ORIGINAL_FILES_PATH, "jpg", "test.jpg");
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Tar.mod.tar");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Tar.mod.tar");
        var modified = Path.Combine(TEST_ARCHIVES_PATH, "Tar.noEmptyDirs.tar");

        using (var archive = TarArchive.OpenArchive(unmodified))
        {
            archive.AddEntry("jpg\\test.jpg", jpg);
            archive.SaveTo(scratchPath, new TarWriterOptions(CompressionType.None, true));
        }
        CompareArchivesByPath(modified, scratchPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_AddEntry_Without_Size_Stores_The_Whole_Stream(bool useAsync)
    {
        var data = Encoding.UTF8.GetBytes("test");
        using var source = new MemoryStream(data);
        var saved = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true);
        if (useAsync)
        {
            await using var archive = await TarArchive.CreateAsyncArchive();
            await archive.AddEntryAsync("test.txt", source);
            await archive.SaveToAsync(saved, options);
        }
        else
        {
            using var archive = TarArchive.CreateArchive();
            archive.AddEntry("test.txt", source);
            archive.SaveTo(saved, options);
        }
        saved.Position = 0;

        using var reread = TarArchive.OpenArchive(saved);
        using var content = new MemoryStream();
        using (var entryStream = reread.Entries.Single().OpenEntryStream())
        {
            entryStream.CopyTo(content);
        }
        Assert.Equal(data, content.ToArray());
    }

    [Fact]
    public void Tar_Random_Write_Remove()
    {
        var scratchPath = Path.Combine(SCRATCH_FILES_PATH, "Tar.mod.tar");
        var modified = Path.Combine(TEST_ARCHIVES_PATH, "Tar.mod.tar");
        var unmodified = Path.Combine(TEST_ARCHIVES_PATH, "Tar.noEmptyDirs.tar");

        using (var archive = TarArchive.OpenArchive(unmodified))
        {
            var entry = archive.Entries.Single(x =>
                x.Key.NotNull().EndsWith("jpg", StringComparison.OrdinalIgnoreCase)
            );
            archive.RemoveEntry(entry);
            archive.SaveTo(scratchPath, new TarWriterOptions(CompressionType.None, true));
        }
        CompareArchivesByPath(modified, scratchPath);
    }

    [Fact]
    public void Tar_Containing_Rar_Archive()
    {
        var archiveFullPath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.ContainsRar.tar");
        using Stream stream = File.OpenRead(archiveFullPath);
        using var archive = ArchiveFactory.OpenArchive(stream);
        Assert.True(archive.Type == ArchiveType.Tar);
    }

    [Fact]
    public void Tar_Empty_Archive()
    {
        var archiveFullPath = Path.Combine(TEST_ARCHIVES_PATH, "Tar.Empty.tar");
        using Stream stream = File.OpenRead(archiveFullPath);
        using var archive = ArchiveFactory.OpenArchive(stream);
        Assert.True(archive.Type == ArchiveType.Tar);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(128)]
    public void Tar_Japanese_Name(int length)
    {
        using var mstm = new MemoryStream();
        var enc = new ArchiveEncoding { Default = Encoding.UTF8 };
        var twopt = new TarWriterOptions(CompressionType.None, true) { ArchiveEncoding = enc };
        var fname = new string((char)0x3042, length);
        using (var tw = new TarWriter(mstm, twopt))
        using (var input = new MemoryStream(new byte[32]))
        {
            tw.Write(fname, input, null);
        }
        using (var inputMemory = new MemoryStream(mstm.ToArray()))
        {
            var tropt = ReaderOptions.ForExternalStream.WithArchiveEncoding(enc);
            using (var tr = TarReader.OpenReader(inputMemory, tropt))
            {
                while (tr.MoveToNextEntry())
                {
                    Assert.Equal(fname, tr.Entry.Key);
                }
            }
        }
    }

    [Fact]
    public void Tar_Read_One_At_A_Time()
    {
        var archiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 };
        var tarWriterOptions = new TarWriterOptions(CompressionType.None, true)
        {
            ArchiveEncoding = archiveEncoding,
        };
        var testBytes = Encoding.UTF8.GetBytes("This is a test.");

        using var memoryStream = new MemoryStream();
        using (var tarWriter = new TarWriter(memoryStream, tarWriterOptions))
        using (var testFileStream = new MemoryStream(testBytes))
        {
            tarWriter.Write("test1.txt", testFileStream);
            testFileStream.Position = 0;
            tarWriter.Write("test2.txt", testFileStream);
        }

        memoryStream.Position = 0;

        var numberOfEntries = 0;

        using (var archive = ArchiveFactory.OpenArchive(memoryStream))
        {
            foreach (var entry in archive.Entries)
            {
                ++numberOfEntries;

                using var tarEntryStream = entry.OpenEntryStream();
                using var testFileStream = new MemoryStream();
                tarEntryStream.CopyTo(testFileStream);
                Assert.Equal(testBytes.Length, testFileStream.Length);
            }
        }

        Assert.Equal(2, numberOfEntries);
    }

    [Fact]
    public void Tar_Read_One_At_A_Time_Without_Disposing_Entry_Stream()
    {
        var archiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 };
        var tarWriterOptions = new TarWriterOptions(CompressionType.None, true)
        {
            ArchiveEncoding = archiveEncoding,
        };
        var testBytes = Encoding.UTF8.GetBytes("This is a test.");

        using var memoryStream = new MemoryStream();
        using (var tarWriter = new TarWriter(memoryStream, tarWriterOptions))
        using (var testFileStream = new MemoryStream(testBytes))
        {
            tarWriter.Write("file0.txt", testFileStream);
            testFileStream.Position = 0;
            tarWriter.Write("file1.txt", testFileStream);
            tarWriter.WriteDirectory("folder0", null);
            testFileStream.Position = 0;
            tarWriter.Write("folder0/file_in_folder0.txt", testFileStream);
        }

        memoryStream.Position = 0;

        var entryKeys = new List<string?>();
        var openEntryStreams = new List<Stream>();

        using (var archive = ArchiveFactory.OpenArchive(memoryStream))
        {
            foreach (var entry in archive.Entries)
            {
                entryKeys.Add(entry.Key);
                if (entry.IsDirectory)
                {
                    continue;
                }

                var tarEntryStream = entry.OpenEntryStream();
                openEntryStreams.Add(tarEntryStream);

                using var testFileStream = new MemoryStream();
                tarEntryStream.CopyTo(testFileStream);
                Assert.Equal(testBytes.Length, testFileStream.Length);
            }

            Assert.Equal(4, archive.Entries.Count());
        }

        openEntryStreams.ForEach(stream => stream.Dispose());

        Assert.Equal(
            ["file0.txt", "file1.txt", "folder0/", "folder0/file_in_folder0.txt"],
            entryKeys
        );
    }

    [Fact]
    public void Tar_Detect_Test()
    {
        var isTar = TarArchive.IsTarFile(Path.Combine(TEST_ARCHIVES_PATH, "false.positive.tar"));

        Assert.False(isTar);
    }

    [Theory]
    [InlineData("Tar.tar.gz")]
    [InlineData("Tar.tar.bz2")]
    [InlineData("Tar.tar.lz")]
    [InlineData("Tar.tar.xz")]
    [InlineData("Tar.tar.zst")]
    [InlineData("Tar.tar.Z")]
    public void ArchiveFactoryStreamRead_Autodetect_RejectsCompressedTar(string archiveName)
    {
        using Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName));

        Assert.Throws<ArchiveOperationException>(() => ArchiveFactory.OpenArchive(stream));
    }

    [Theory]
    [InlineData("Tar.tar.gz")]
    [InlineData("Tar.tar.bz2")]
    [InlineData("Tar.tar.lz")]
    [InlineData("Tar.tar.xz")]
    [InlineData("Tar.tar.zst")]
    [InlineData("Tar.tar.Z")]
    public void TarArchiveOpenArchive_RejectsCompressedTar(string archiveName)
    {
        using Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, archiveName));

        Assert.Throws<InvalidFormatException>(() => TarArchive.OpenArchive(stream));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TarArchiveOpenArchive_RejectionHonorsLeaveStreamOpen(
        bool leaveStreamOpen,
        bool expectedDisposed
    )
    {
        using var file = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
        var stream = new TestStream(file);
        var options = ReaderOptions.ForExternalStream.WithLeaveStreamOpen(leaveStreamOpen);

        Assert.Throws<InvalidFormatException>(() => TarArchive.OpenArchive(stream, options));

        Assert.Equal(expectedDisposed, stream.IsDisposed);
        if (!stream.IsDisposed)
        {
            stream.Dispose();
        }
    }

    [Fact]
    public void TarReaderStreamRead_Autodetect_CompressedTar()
    {
        using Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar.gz"));
        using var reader = ReaderFactory.OpenReader(stream);

        Assert.Equal(ArchiveType.Tar, reader.Type);
        Assert.True(reader.MoveToNextEntry());
    }
}
