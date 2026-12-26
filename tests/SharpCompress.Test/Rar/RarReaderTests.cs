using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarReaderTests : ReaderTests
{
    [Fact]
    public void Rar_Multi_Reader() =>
        DoRar_Multi_Reader([
            "Rar.multi.part01.rar",
            "Rar.multi.part02.rar",
            "Rar.multi.part03.rar",
            "Rar.multi.part04.rar",
            "Rar.multi.part05.rar",
            "Rar.multi.part06.rar",
        ]);

    [Fact]
    public void Rar5_Multi_Reader() =>
        DoRar_Multi_Reader([
            "Rar5.multi.part01.rar",
            "Rar5.multi.part02.rar",
            "Rar5.multi.part03.rar",
            "Rar5.multi.part04.rar",
            "Rar5.multi.part05.rar",
            "Rar5.multi.part06.rar",
        ]);

    private void DoRar_Multi_Reader(string[] archives)
    {
        using (
            var reader = RarReader.OpenReader(
                archives
                    .Select(s => Path.Combine(TEST_ARCHIVES_PATH, s))
                    .Select(p => File.OpenRead(p))
            )
        )
        {
            while (reader.MoveToNextEntry())
            {
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Fact]
    public void Rar_Multi_Reader_Encrypted() =>
        DoRar_Multi_Reader_Encrypted([
            "Rar.EncryptedParts.part01.rar",
            "Rar.EncryptedParts.part02.rar",
            "Rar.EncryptedParts.part03.rar",
            "Rar.EncryptedParts.part04.rar",
            "Rar.EncryptedParts.part05.rar",
            "Rar.EncryptedParts.part06.rar",
        ]);

    [Fact]
    public void Rar5_Multi_Reader_Encrypted() =>
        DoRar_Multi_Reader_Encrypted([
            "Rar5.EncryptedParts.part01.rar",
            "Rar5.EncryptedParts.part02.rar",
            "Rar5.EncryptedParts.part03.rar",
            "Rar5.EncryptedParts.part04.rar",
            "Rar5.EncryptedParts.part05.rar",
        ]);

    private void DoRar_Multi_Reader_Encrypted(string[] archives)
    {
        using (
            var reader = RarReader.OpenReader(
                archives
                    .Select(s => Path.Combine(TEST_ARCHIVES_PATH, s))
                    .Select(p => File.OpenRead(p)),
                ReaderOptions.ForExternalStream with
                {
                    Password = "test",
                }
            )
        )
        {
            while (reader.MoveToNextEntry())
            {
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Fact]
    public void Rar_Multi_Reader_Delete_Files() =>
        DoRar_Multi_Reader_Delete_Files([
            "Rar.multi.part01.rar",
            "Rar.multi.part02.rar",
            "Rar.multi.part03.rar",
            "Rar.multi.part04.rar",
            "Rar.multi.part05.rar",
            "Rar.multi.part06.rar",
        ]);

    [Fact]
    public void Rar5_Multi_Reader_Delete_Files() =>
        DoRar_Multi_Reader_Delete_Files([
            "Rar5.multi.part01.rar",
            "Rar5.multi.part02.rar",
            "Rar5.multi.part03.rar",
            "Rar5.multi.part04.rar",
            "Rar5.multi.part05.rar",
            "Rar5.multi.part06.rar",
        ]);

    private void DoRar_Multi_Reader_Delete_Files(string[] archives)
    {
        foreach (var file in archives)
        {
            File.Copy(
                Path.Combine(TEST_ARCHIVES_PATH, file),
                Path.Combine(SCRATCH2_FILES_PATH, file)
            );
        }
        var streams = archives
            .Select(s => Path.Combine(SCRATCH2_FILES_PATH, s))
            .Select(File.OpenRead)
            .ToList();
        using (var reader = RarReader.OpenReader(streams))
        {
            while (reader.MoveToNextEntry())
            {
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
        foreach (var stream in streams)
        {
            stream.Dispose();
        }
        VerifyFiles();

        foreach (var file in archives.Select(s => Path.Combine(SCRATCH2_FILES_PATH, s)))
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Rar_None_Reader() => Read("Rar.none.rar", CompressionType.Rar);

    [Fact]
    public void Rar5_None_Reader() => Read("Rar5.none.rar", CompressionType.Rar);

    [Fact]
    public void Rar_Reader() => Read("Rar.rar", CompressionType.Rar);

    [Fact]
    public void Rar5_Reader() => Read("Rar5.rar", CompressionType.Rar);

    [Fact]
    public void Rar5_CRC_Blake2_Reader() => Read("Rar5.crc_blake2.rar", CompressionType.Rar);

    [Fact]
    public void Rar_EncryptedFileAndHeader_Reader() =>
        ReadRar("Rar.encrypted_filesAndHeader.rar", "test");

    [Fact]
    public void Rar5_EncryptedFileAndHeader_Reader() =>
        ReadRar("Rar5.encrypted_filesAndHeader.rar", "test");

    [Fact]
    public void Rar_EncryptedFileOnly_Reader() => ReadRar("Rar.encrypted_filesOnly.rar", "test");

    [Fact]
    public void Rar5_EncryptedFileOnly_Reader() => ReadRar("Rar5.encrypted_filesOnly.rar", "test");

    [Fact]
    public void Rar_Encrypted_Reader() => ReadRar("Rar.Encrypted.rar", "test");

    [Fact]
    public void Rar5_Encrypted_Reader() => ReadRar("Rar5.encrypted_filesOnly.rar", "test");

    private void ReadRar(string testArchive, string password) =>
        Read(
            testArchive,
            CompressionType.Rar,
            ReaderOptions.ForFilePath with
            {
                Password = password,
            }
        );

    [Fact]
    public void Rar_Entry_Stream() => DoRar_Entry_Stream("Rar.rar");

    [Fact]
    public void Rar5_Entry_Stream() => DoRar_Entry_Stream("Rar5.rar");

    private void DoRar_Entry_Stream(string filename)
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename)))
        using (var reader = ReaderFactory.OpenReader(stream))
        {
            while (reader.MoveToNextEntry())
            {
                if (!reader.Entry.IsDirectory)
                {
                    Assert.Equal(CompressionType.Rar, reader.Entry.CompressionType);
                    using var entryStream = reader.OpenEntryStream();
                    var file = Path.GetFileName(reader.Entry.Key).NotNull();
                    var folder = Path.GetDirectoryName(reader.Entry.Key)
                        ?? throw new InvalidOperationException(
                            "Entry key must have a directory name."
                        );
                    var destdir = Path.Combine(SCRATCH_FILES_PATH, folder);
                    if (!Directory.Exists(destdir))
                    {
                        Directory.CreateDirectory(destdir);
                    }
                    var destinationFileName = Path.Combine(destdir, file);

                    using var fs = File.OpenWrite(destinationFileName);
                    entryStream.CopyTo(fs);
                }
            }
        }
        VerifyFiles();
    }

    [Fact]
    public void Rar_Reader_Audio_program()
    {
        using (
            var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Rar.Audio_program.rar"))
        )
        using (
            var reader = ReaderFactory.OpenReader(
                stream,
                ReaderOptions.ForExternalStream with
                {
                    LookForHeader = true,
                }
            )
        )
        {
            while (reader.MoveToNextEntry())
            {
                Assert.Equal(CompressionType.Rar, reader.Entry.CompressionType);
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
        CompareFilesByPath(
            Path.Combine(SCRATCH_FILES_PATH, "test.dat"),
            Path.Combine(MISC_TEST_FILES_PATH, "test.dat")
        );
    }

    [Fact]
    public void Rar_Jpg_Reader()
    {
        using (var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Rar.jpeg.jpg")))
        using (
            var reader = RarReader.OpenReader(
                stream,
                ReaderOptions.ForExternalStream with
                {
                    LookForHeader = true,
                }
            )
        )
        {
            while (reader.MoveToNextEntry())
            {
                Assert.Equal(CompressionType.Rar, reader.Entry.CompressionType);
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
        VerifyFiles();
    }

    [Fact]
    public void Rar_Solid_Reader() => Read("Rar.solid.rar", CompressionType.Rar);

    [Fact]
    public void Rar_Comment_Reader() => Read("Rar.comment.rar", CompressionType.Rar);

    [Fact]
    public void Rar5_Comment_Reader() => Read("Rar5.comment.rar", CompressionType.Rar);

    [Fact]
    public void Rar5_Solid_Reader() => Read("Rar5.solid.rar", CompressionType.Rar);

    [Fact]
    public void Rar_Solid_Skip_Reader() => DoRar_Solid_Skip_Reader("Rar.solid.rar");

    [Fact]
    public void Rar5_Solid_Skip_Reader() => DoRar_Solid_Skip_Reader("Rar5.solid.rar");

    private void DoRar_Solid_Skip_Reader(string filename)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        using var reader = ReaderFactory.OpenReader(
            stream,
            ReaderOptions.ForExternalStream with
            {
                LookForHeader = true,
            }
        );
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.Key.NotNull().Contains("jpg"))
            {
                Assert.Equal(CompressionType.Rar, reader.Entry.CompressionType);
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
    }

    [Fact]
    public void Rar_Reader_Skip() => DoRar_Reader_Skip("Rar.rar");

    [Fact]
    public void Rar5_Reader_Skip() => DoRar_Reader_Skip("Rar5.rar");

    private void DoRar_Reader_Skip(string filename)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, filename));
        using var reader = ReaderFactory.OpenReader(
            stream,
            ReaderOptions.ForExternalStream with
            {
                LookForHeader = true,
            }
        );
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.Key.NotNull().Contains("jpg"))
            {
                Assert.Equal(CompressionType.Rar, reader.Entry.CompressionType);
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }
    }

    [Fact]
    public void Rar_SkipEncryptedFilesWithoutPassword()
    {
        using var stream = File.OpenRead(
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.encrypted_filesOnly.rar")
        );
        using var reader = ReaderFactory.OpenReader(
            stream,
            ReaderOptions.ForExternalStream with
            {
                LookForHeader = true,
            }
        );
        while (reader.MoveToNextEntry())
        {
            //
        }
    }

    [Fact]
    public void Rar_Iterate_Reader() =>
        Iterate(
            "Rar.rar",
            "Failure jpg exe Empty jpg\\test.jpg exe\\test.exe тест.txt",
            CompressionType.Rar
        );

    [Fact]
    public void Rar2_Iterate_Archive() =>
        Iterate(
            "Rar2.rar",
            "Failure Empty тест.txt jpg\\test.jpg exe\\test.exe jpg exe",
            CompressionType.Rar
        );

    [Fact]
    public void Rar4_Iterate_Archive() =>
        Iterate(
            "Rar4.rar",
            "Failure Empty jpg exe тест.txt jpg\\test.jpg exe\\test.exe",
            CompressionType.Rar
        );

    [Fact]
    public void Rar5_Iterate_Archive() =>
        Iterate(
            "Rar5.rar",
            "Failure jpg exe Empty тест.txt jpg\\test.jpg exe\\test.exe",
            CompressionType.Rar
        );

    [Fact]
    public void Rar_Encrypted_Iterate_Archive() =>
        Iterate(
            "Rar.encrypted_filesOnly.rar",
            "Failure jpg exe Empty тест.txt jpg\\test.jpg exe\\test.exe",
            CompressionType.Rar
        );

    [Fact]
    public void Rar5_Encrypted_Iterate_Archive() =>
        Assert.Throws<CryptographicException>(() =>
            Iterate(
                "Rar5.encrypted_filesOnly.rar",
                "Failure jpg exe Empty тест.txt jpg\\test.jpg exe\\test.exe",
                CompressionType.Rar
            )
        );

    [Fact]
    public void Rar_Iterate_Multipart()
    {
        var expectedOrder = new Stack(
            new[]
            {
                "Failure",
                "jpg",
                "exe",
                "Empty",
                "тест.txt",
                Path.Combine("jpg", "test.jpg"),
                Path.Combine("exe", "test.exe"),
            }
        );
        using var reader = RarReader.OpenReader([
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part01.rar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part02.rar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part03.rar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part04.rar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part05.rar"),
            Path.Combine(TEST_ARCHIVES_PATH, "Rar.multi.part06.rar"),
        ]);
        while (reader.MoveToNextEntry())
        {
            Assert.Equal(expectedOrder.Pop(), reader.Entry.Key);
        }
    }

    [Theory]
    [InlineData("Rar.multi", 6, true)]
    [InlineData("Rar.multi", 6, false)]
    [InlineData("Rar4.multi", 7, true)]
    [InlineData("Rar4.multi", 7, false)]
    [InlineData("Rar5.multi", 6, true)]
    [InlineData("Rar5.multi", 6, false)]
    [InlineData("Rar.multi.solid", 6, true)]
    [InlineData("Rar.multi.solid", 6, false)]
    public void Rar_Multi_Reader_Crc_Matches_Archive(string name, int volumeCount, bool extract)
    {
        var paths = Enumerable
            .Range(1, volumeCount)
            .Select(i => Path.Combine(TEST_ARCHIVES_PATH, $"{name}.part{i:00}.rar"))
            .ToArray();
        using var archive = RarArchive.OpenArchive(paths.Select(p => new FileInfo(p)).ToArray());
        // Split files are the ones whose whole-file CRC is only in the last part's header.
        Assert.Contains(archive.Entries, entry => entry.IsSplitAfter);
        var expected = archive
            .Entries.Where(entry => !entry.IsDirectory)
            .Select(entry => (entry.Key, entry.Crc))
            .ToList();

        using var reader = RarReader.OpenReader(paths);
        var entries = new List<IEntry>();
        while (reader.MoveToNextEntry())
        {
            if (reader.Entry.IsDirectory)
            {
                continue;
            }
            entries.Add(reader.Entry);
            if (extract)
            {
                reader.WriteEntryTo(Stream.Null);
            }
        }

        // Each entry has been extracted or skipped, so the reader has read every last part.
        Assert.Equal(expected, entries.Select(entry => (entry.Key, entry.Crc)).ToList());
    }

    /// <summary>
    /// Older WinRAR versions declared the extra record in the RAR5 recovery
    /// service header ("RR") one byte too short. The parser must not treat
    /// the trailing byte as the start of another record.
    /// </summary>
    [Fact]
    public void Rar5_Short_Extra_Record_Reader()
    {
        using var stream = File.OpenRead(
            Path.Combine(TEST_ARCHIVES_PATH, "Rar5.short_extra_record.rar")
        );
        using var reader = ReaderFactory.OpenReader(stream);

        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("a.txt", reader.Entry.Key);
        using (var output = new MemoryStream())
        {
            reader.WriteEntryTo(output);
            Assert.Equal("hello", System.Text.Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public void Rar2_Main_Header_Comment_Reader()
    {
        using var stream = File.OpenRead(
            Path.Combine(TEST_ARCHIVES_PATH, "Rar2.main_header_comment.rar")
        );
        using var reader = ReaderFactory.OpenReader(stream);

        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("a.txt", reader.Entry.Key);
        using (var output = new MemoryStream())
        {
            reader.WriteEntryTo(output);
            Assert.Equal("hello", System.Text.Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData("Rar.encrypted_japanese_password.rar", "パスワード")]
    [InlineData("Rar.encrypted_long_password.rar", "Abcdefghij0123456789KLMNOPQRS")]
    public void Rar_Encrypted_Password_Hashed_Like_Unrar_Reader(string testArchive, string password)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, testArchive));
        using var reader = ReaderFactory.OpenReader(
            stream,
            new ReaderOptions { Password = password }
        );

        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("a.txt", reader.Entry.Key);
        using (var output = new MemoryStream())
        {
            reader.WriteEntryTo(output);
            Assert.Equal("hello", System.Text.Encoding.ASCII.GetString(output.ToArray()));
        }
        Assert.False(reader.MoveToNextEntry());
    }
}
