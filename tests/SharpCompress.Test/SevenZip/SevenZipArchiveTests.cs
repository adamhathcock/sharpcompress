using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Factories;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipArchiveTests : ArchiveTests
{
    [Fact]
    public void SevenZipArchive_Solid_StreamRead() => ArchiveStreamRead("7Zip.solid.7z");

    [Fact]
    public void SevenZipArchive_NonSolid_StreamRead() => ArchiveStreamRead("7Zip.nonsolid.7z");

    [Fact]
    public void SevenZipArchive_LZMA_StreamRead() => ArchiveStreamRead("7Zip.LZMA.7z");

    [Fact]
    public void SevenZipArchive_LZMA_PathRead() => ArchiveFileRead("7Zip.LZMA.7z");

    [Fact]
    public void SevenZipArchive_StreamCollection_Throws_On_NonSeekable_Stream()
    {
        using var nonSeekable = new ForwardOnlyStream(new MemoryStream());
        using var seekable = new MemoryStream();

        Assert.Throws<ArgumentException>(() =>
            SevenZipArchive.OpenArchive([nonSeekable, seekable])
        );
    }

    [Fact]
    public void SevenZipArchive_Stream_Throws_On_Unreadable_Stream()
    {
        using var unreadable = new TestStream(new MemoryStream(), false, true, true);

        Assert.Throws<ArgumentException>(() => SevenZipArchive.OpenArchive(unreadable));
    }

    [Fact]
    public void SevenZipArchive_LZMAAES_StreamRead() =>
        ArchiveStreamRead(
            "7Zip.LZMA.Aes.7z",
            ReaderOptions.ForExternalStream with
            {
                Password = "testpassword",
            }
        );

    [Fact]
    public void SevenZipArchive_LZMAAES_PathRead() =>
        ArchiveFileRead(
            "7Zip.LZMA.Aes.7z",
            ReaderOptions.ForFilePath with
            {
                Password = "testpassword",
            }
        );

    [Fact]
    public void SevenZipArchive_LZMAAES_NoPasswordExceptionTest() =>
        Assert.Throws<CryptographicException>(() =>
            ArchiveFileRead("7Zip.LZMA.Aes.7z", ReaderOptions.ForFilePath.WithPassword(null))
        ); //was failing with ArgumentNullException not CryptographicException like rar

    [Fact]
    public void SevenZipArchive_PPMd_StreamRead() => ArchiveStreamRead("7Zip.PPMd.7z");

    [Fact]
    public void SevenZipArchive_PPMd_StreamRead_Extract_All() =>
        ArchiveStreamReadExtractAll("7Zip.PPMd.7z", CompressionType.PPMd);

    [Fact]
    public void SevenZipArchive_PPMd_PathRead() => ArchiveFileRead("7Zip.PPMd.7z");

    [Fact]
    public async Task SevenZipArchive_PPMd_ReadingInvalidatedEntryThrowsObjectDisposedException()
    {
        using var archive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.PPMd.7z")
        );
        var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();
        using var first = entries[0].OpenEntryStream();
        Assert.NotEqual(-1, first.ReadByte());
        using var second = entries[1].OpenEntryStream();

        Assert.Throws<ObjectDisposedException>(() => first.ReadByte());
        var buffer = new byte[1];
        await Assert.ThrowsAsync<ObjectDisposedException>(() => first.ReadAsync(buffer, 0, 1));
#if NET8_0_OR_GREATER
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            first.ReadAsync(buffer.AsMemory()).AsTask()
        );
#endif
        Assert.NotEqual(-1, second.ReadByte());
    }

    [Fact]
    public void SevenZipArchive_LZMA2_StreamRead() => ArchiveStreamRead("7Zip.LZMA2.7z");

    [Fact]
    public void SevenZipArchive_LZMA2_PathRead() => ArchiveFileRead("7Zip.LZMA2.7z");

    [Fact]
    public void SevenZipArchive_LZMA2_EXE_StreamRead() =>
        ArchiveStreamRead(
            new SevenZipFactory(),
            "7Zip.LZMA2.exe",
            ReaderOptions.ForExternalStream.WithLookForHeader(true)
        );

    [Fact]
    public void SevenZipArchive_LZMA2_EXE_PathRead() =>
        ArchiveFileRead(
            "7Zip.LZMA2.exe",
            ReaderOptions.ForFilePath.WithLookForHeader(true),
            new SevenZipFactory()
        );

    [Theory]
    [InlineData("7Zip.LZMA.Aes.7z")]
    [InlineData("7Zip.LZMA2.Aes.7z")]
    public void SevenZipArchive_Aes_ReportsCompressionType(string testArchive)
    {
        // 7-Zip writes 7zAES as the folder's first coder, in front of the codec.
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, testArchive));
        using var archive = SevenZipArchive.OpenArchive(
            stream,
            ReaderOptions.ForExternalStream with
            {
                Password = "testpassword",
            }
        );
        var files = archive.Entries.Where(entry => !entry.IsDirectory && entry.Size > 0).ToList();
        Assert.NotEmpty(files);
        foreach (var entry in files)
        {
            Assert.True(entry.IsEncrypted, entry.Key);
            Assert.Equal(CompressionType.LZMA, entry.CompressionType);
        }
    }

    [Theory]
    [InlineData("7Zip.EmptyStream.7z", CompressionType.None)]
    [InlineData("7Zip.solid.Deflate.7z", CompressionType.Deflate)]
    [InlineData("7Zip.ZSTD.7z", CompressionType.ZStandard)]
    public void SevenZipArchive_ReportsCompressionType(string testArchive, CompressionType expected)
    {
        using var stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, testArchive));
        using var archive = SevenZipArchive.OpenArchive(stream);
        var files = archive.Entries.Where(entry => !entry.IsDirectory).ToList();
        Assert.NotEmpty(files);
        Assert.All(files, entry => Assert.Equal(expected, entry.CompressionType));
    }

    [Theory]
    // 7za a -m0=Deflate64
    [InlineData(
        CompressionType.Deflate64,
        "N3q8ryccAASTFtYwDgAAAAAAAABIAAAAAAAAAMaMIXEBCQD2/zd6IGVudHJ5CgEEBgABCQ4ABwsBAAEDBAEJ"
            + "DAkACAoB4PpPjQAABQEZDAAAAAAAAAAAAAAAABEXAHQAaQBuAHkALwBhAC4AdAB4AHQAAAAAAA=="
    )]
    // Brotli, written by py7zr
    [InlineData(
        CompressionType.Unknown,
        "N3q8ryccAAQC9RBvDAAAAAAAAABxAAAAAAAAAALw8AQLBIA3eiBlbnRyeQoBBAYAAQkMAAcLAQABJAT3EQID"
            + "AQALDAkACA0CCQkKAeD6T40AAAAAAAAFAhEhAGEALgB0AHgAdAAAAGUAbQBwAHQAeQAuAHQAeAB0AAAA"
            + "FBIBAEDllA2ik90BsP6UDaKT3QEVCgEAIICAgSCAgIEAAA=="
    )]
    public void SevenZipArchive_Other_Codecs_ReportCompressionType(
        CompressionType expected,
        string archiveData
    )
    {
        using var stream = new MemoryStream(Convert.FromBase64String(archiveData));
        using var archive = SevenZipArchive.OpenArchive(stream);
        Assert.Equal(expected, archive.Entries.First().CompressionType);
    }

    [Fact]
    public void SevenZipArchive_LZMA2AES_StreamRead() =>
        ArchiveStreamRead(
            "7Zip.LZMA2.Aes.7z",
            ReaderOptions.ForExternalStream with
            {
                Password = "testpassword",
            }
        );

    [Fact]
    public void SevenZipArchive_LZMA2AES_PathRead() =>
        ArchiveFileRead(
            "7Zip.LZMA2.Aes.7z",
            ReaderOptions.ForFilePath with
            {
                Password = "testpassword",
            }
        );

    [Fact]
    public void SevenZipArchive_BZip2_StreamRead() => ArchiveStreamRead("7Zip.BZip2.7z");

    [Fact]
    public void SevenZipArchive_BZip2_PathRead() => ArchiveFileRead("7Zip.BZip2.7z");

    [Fact]
    public void SevenZipArchive_LZMA_Time_Attributes_PathRead() =>
        ArchiveFileReadEx("7Zip.LZMA.7z");

    [Fact]
    public void SevenZipArchive_BZip2_Split() =>
        Assert.Throws<ArchiveOperationException>(() =>
            ArchiveStreamRead(
                ".001",
                null,
                "Original.7z.001",
                "Original.7z.002",
                "Original.7z.003",
                "Original.7z.004",
                "Original.7z.005",
                "Original.7z.006",
                "Original.7z.007"
            )
        );

    //Same as archive as Original.7z.001 ... 007 files without the root directory 'Original\' in the archive - this caused the verify to fail
    [Fact]
    public void SevenZipArchive_BZip2_Split_Working() =>
        Assert.Throws<ArchiveOperationException>(() =>
            ArchiveStreamRead(
                ".001",
                null,
                "7Zip.BZip2.split.001",
                "7Zip.BZip2.split.002",
                "7Zip.BZip2.split.003",
                "7Zip.BZip2.split.004",
                "7Zip.BZip2.split.005",
                "7Zip.BZip2.split.006",
                "7Zip.BZip2.split.007"
            )
        );

    //will detect and load other files
    [Fact]
    public void SevenZipArchive_BZip2_Split_FirstFileRead() =>
        ArchiveFileRead("7Zip.BZip2.split.001");

    //"7Zip.BZip2.split.002",
    //"7Zip.BZip2.split.003",
    //"7Zip.BZip2.split.004",
    //"7Zip.BZip2.split.005",
    //"7Zip.BZip2.split.006",
    //"7Zip.BZip2.split.007"

    [Fact]
    public void SevenZipArchive_Copy_StreamRead() => ArchiveStreamRead("7Zip.Copy.7z");

    [Fact]
    public void SevenZipArchive_Copy_PathRead() => ArchiveFileRead("7Zip.Copy.7z");

    [Fact]
    public void SevenZipArchive_Copy_CompressionType()
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "7Zip.Copy.7z")))
        using (var archive = SevenZipArchive.OpenArchive(stream))
        {
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                Assert.Equal(CompressionType.None, entry.CompressionType);
            }
        }
    }

    [Fact]
    public void SevenZipArchive_ZSTD_StreamRead() => ArchiveStreamRead("7Zip.ZSTD.7z");

    [Fact]
    public void SevenZipArchive_ZSTD_PathRead() => ArchiveFileRead("7Zip.ZSTD.7z");

    [Fact]
    public void SevenZipArchive_ZSTD_Split() =>
        ArchiveStreamMultiRead(
            null,
            "7Zip.ZSTD.Split.7z.001",
            "7Zip.ZSTD.Split.7z.002",
            "7Zip.ZSTD.Split.7z.003",
            "7Zip.ZSTD.Split.7z.004",
            "7Zip.ZSTD.Split.7z.005",
            "7Zip.ZSTD.Split.7z.006"
        );

    [Fact]
    public void SevenZipArchive_EOS_FileRead() => ArchiveFileRead("7Zip.eos.7z");

    [Fact]
    public void SevenZipArchive_Delta_FileRead() => ArchiveFileRead("7Zip.delta.7z");

    [Fact]
    public void SevenZipArchive_ARM_FileRead() => ArchiveFileRead("7Zip.ARM.7z");

    [Fact]
    public void SevenZipArchive_ARMT_FileRead() => ArchiveFileRead("7Zip.ARMT.7z");

    [Fact]
    public void SevenZipArchive_BCJ_FileRead() => ArchiveFileRead("7Zip.BCJ.7z");

    [Fact]
    public void SevenZipArchive_BCJ2_FileRead() => ArchiveFileRead("7Zip.BCJ2.7z");

    [Fact]
    public void SevenZipArchive_IA64_FileRead() => ArchiveFileRead("7Zip.IA64.7z");

    [Fact]
    public void SevenZipArchive_PPC_FileRead() => ArchiveFileRead("7Zip.PPC.7z");

    [Fact]
    public void SevenZipArchive_SPARC_FileRead() => ArchiveFileRead("7Zip.SPARC.7z");

    [Fact]
    public void SevenZipArchive_ARM64_FileRead() => ArchiveFileRead("7Zip.ARM64.7z");

    [Fact]
    public void SevenZipArchive_RISCV_FileRead() => ArchiveFileRead("7Zip.RISCV.7z");

    [Fact]
    public void SevenZipArchive_Filters_FileRead() => ArchiveFileRead("7Zip.Filters.7z");

    [Fact]
    public void SevenZipArchive_Delta_Distance() =>
        ArchiveDeltaDistanceRead("7Zip.delta.distance.7z");

    [Fact]
    public void SevenZipArchive_Tar_PathRead()
    {
        using (Stream stream = File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "7Zip.Tar.tar.7z")))
        using (var archive = SevenZipArchive.OpenArchive(stream))
        {
            var entry = archive.Entries.First();
            entry.WriteToFile(Path.Combine(SCRATCH_FILES_PATH, entry.Key.NotNull()));

            var size = entry.Size;
            var scratch = new FileInfo(Path.Combine(SCRATCH_FILES_PATH, "7Zip.Tar.tar"));
            var test = new FileInfo(Path.Combine(TEST_ARCHIVES_PATH, "7Zip.Tar.tar"));

            Assert.Equal(size, scratch.Length);
            Assert.Equal(size, test.Length);
        }

        CompareArchivesByPath(
            Path.Combine(SCRATCH_FILES_PATH, "7Zip.Tar.tar"),
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.Tar.tar")
        );
    }

    [Fact]
    public void SevenZipArchive_TestEncryptedDetection()
    {
        using var passwordProtectedFilesArchive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.encryptedFiles.7z")
        );
        Assert.True(passwordProtectedFilesArchive.IsEncrypted);
    }

    [Fact]
    public void SevenZipArchive_TestSolidDetection()
    {
        using var oneBlockSolidArchive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.solid.1block.7z")
        );
        Assert.True(oneBlockSolidArchive.IsSolid);

        using var solidArchive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.solid.7z")
        );
        Assert.True(solidArchive.IsSolid);

        using var nonSolidArchive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.nonsolid.7z")
        );
        Assert.False(nonSolidArchive.IsSolid);
    }

    [Fact]
    public void SevenZipArchive_Solid_ExtractAllEntries_Contiguous()
    {
        // This test verifies that solid archives iterate entries as contiguous streams
        // rather than recreating the decompression stream for each entry
        var testArchive = Path.Combine(TEST_ARCHIVES_PATH, "7Zip.solid.7z");
        using var archive = SevenZipArchive.OpenArchive(testArchive);
        Assert.True(archive.IsSolid);

        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                reader.WriteEntryToDirectory(SCRATCH_FILES_PATH);
            }
        }

        VerifyFiles();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SevenZipArchive_Solid_ReadsNextEntryAfterPartialRead(bool async)
    {
        using var archive = SevenZipArchive.OpenArchive(
            Path.Combine(TEST_ARCHIVES_PATH, "7Zip.solid.1block.7z")
        );
        var entries = archive.Entries.Where(x => !x.IsDirectory).ToList();
        using (
            var stream = async
                ? await entries[0].OpenEntryStreamAsync()
                : entries[0].OpenEntryStream()
        )
        {
            _ = async ? await stream.ReadAsync(new byte[1], 0, 1) : stream.Read(new byte[1], 0, 1);
        }

        using var content = new MemoryStream();
        using (
            var stream = async
                ? await entries[1].OpenEntryStreamAsync()
                : entries[1].OpenEntryStream()
        )
        {
            if (async)
            {
                await stream.CopyToAsync(content);
            }
            else
            {
                stream.CopyTo(content);
            }
        }

        Assert.Equal(
            File.ReadAllBytes(Path.Combine(ORIGINAL_FILES_PATH, entries[1].Key.NotNull())),
            content.ToArray()
        );
    }

    [Fact]
    public void SevenZipArchive_Solid_VerifyStreamReuse()
    {
        // This test verifies that the folder stream is reused within each folder
        // and not recreated for each entry in solid archives
        var testArchive = Path.Combine(TEST_ARCHIVES_PATH, "7Zip.solid.7z");
        using var archive = SevenZipArchive.OpenArchive(testArchive);
        Assert.True(archive.IsSolid);

        using var reader = archive.ExtractAllEntries();

        var sevenZipReader = Assert.IsType<SevenZipArchive.SevenZipReader>(reader);
        sevenZipReader.DiagnosticsEnabled = true;

        Stream? currentFolderStreamInstance = null;
        object? currentFolder = null;
        var entryCount = 0;
        var entriesInCurrentFolder = 0;
        var streamRecreationsWithinFolder = 0;

        while (reader.MoveToNextEntry())
        {
            if (!reader.Entry.IsDirectory)
            {
                // Extract the entry to trigger GetEntryStream
                using var entryStream = reader.OpenEntryStream();
                var buffer = new byte[4096];
                while (entryStream.Read(buffer, 0, buffer.Length) > 0)
                {
                    // Read the stream to completion
                }

                entryCount++;

                var folderStream = sevenZipReader.DiagnosticsCurrentFolderStream;
                var folder = sevenZipReader.DiagnosticsCurrentFolder;

                Assert.NotNull(folderStream); // Folder stream should exist

                // Check if we're in a new folder
                if (currentFolder == null || !ReferenceEquals(currentFolder, folder))
                {
                    // Starting a new folder
                    currentFolder = folder;
                    currentFolderStreamInstance = folderStream;
                    entriesInCurrentFolder = 1;
                }
                else
                {
                    // Same folder - verify stream wasn't recreated
                    entriesInCurrentFolder++;

                    if (!ReferenceEquals(currentFolderStreamInstance, folderStream))
                    {
                        // Stream was recreated within the same folder - this is the bug we're testing for!
                        streamRecreationsWithinFolder++;
                    }

                    currentFolderStreamInstance = folderStream;
                }
            }
        }

        // Verify we actually tested multiple entries
        Assert.True(entryCount > 1, "Test should have multiple entries to verify stream reuse");

        // The critical check: within a single folder, the stream should NEVER be recreated
        Assert.Equal(0, streamRecreationsWithinFolder); // Folder stream should remain the same for all entries in the same folder
    }

    [Fact]
    public void SevenZipArchive_EmptyStream_WriteToDirectory()
    {
        // This test specifically verifies that archives with empty-stream entries
        // (files with size 0 and no compressed data) can be extracted without throwing
        // NullReferenceException. This was previously failing because the folder was null
        // for empty-stream entries.
        var testArchive = Path.Combine(TEST_ARCHIVES_PATH, "7Zip.EmptyStream.7z");
        using var archive = SevenZipArchive.OpenArchive(testArchive);

        var emptyStreamFileCount = 0;
        foreach (var entry in archive.Entries)
        {
            if (!entry.IsDirectory)
            {
                // Verify this is actually an empty-stream entry (HasStream == false)
                var sevenZipEntry = entry as SevenZipEntry;
                if (sevenZipEntry?.FilePart.Header.HasStream == false)
                {
                    emptyStreamFileCount++;
                }

                // This should not throw NullReferenceException
                entry.WriteToDirectory(SCRATCH_FILES_PATH);
            }
        }

        // Ensure we actually tested empty-stream entries
        Assert.True(
            emptyStreamFileCount > 0,
            "Test archive should contain at least one empty-stream entry"
        );

        // Verify that empty files were created
        var extractedFiles = Directory.GetFiles(
            SCRATCH_FILES_PATH,
            "*",
            SearchOption.AllDirectories
        );
        Assert.NotEmpty(extractedFiles);

        // All extracted files should be empty (0 bytes)
        foreach (var file in extractedFiles)
        {
            var fileInfo = new FileInfo(file);
            Assert.Equal(0, fileInfo.Length);
        }
    }

    [Fact]
    public void SevenZipArchive_ParallelFolderLimit_DefaultAndValidation()
    {
        var options = new ReaderOptions();
        Assert.Equal(256L << 20, options.MaxSevenZipParallelFolderBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            options.MaxSevenZipParallelFolderBytes = -1
        );
    }

#if !LEGACY_DOTNET
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SevenZipArchive_EnableParallelism_OptInEngagesParallelDecodePath(
        bool multipleChunksPerBlock
    )
    {
        var archivePath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-optin.7z");
        byte[] payload;
        if (multipleChunksPerBlock)
        {
            // Each byte has four random bits. A 2 MiB block compresses to about 1 MiB, which
            // needs many LZMA2 chunks because one chunk holds at most 64 KiB.
            payload = new byte[5_000_000];
            new Random(1672).NextBytes(payload);
            for (var i = 0; i < payload.Length; i++)
            {
                payload[i] &= 0x0F;
            }
            WriteParallelDecodeTestArchive(archivePath, payload);
            Assert.InRange(new FileInfo(archivePath).Length, 1, payload.Length * 3 / 4);
        }
        else
        {
            payload = CreateParallelDecodeTestArchive(archivePath);
        }

        Assert.Equal(
            payload,
            ReadSinglePayloadEntry(
                () => SevenZipArchive.OpenArchive(archivePath, ReaderOptions.ForFilePath),
                out var sequentialFolderStreamType
            )
        );
        Assert.NotEqual(typeof(FileStream), sequentialFolderStreamType);

        Assert.Equal(
            payload,
            ReadSinglePayloadEntry(
                () =>
                    SevenZipArchive.OpenArchive(
                        archivePath,
                        ReaderOptions.ForFilePath.WithEnableParallelism(true)
                    ),
                out var parallelFolderStreamType
            )
        );
        Assert.Equal(typeof(FileStream), parallelFolderStreamType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SevenZipArchive_EnableParallelism_AsyncDecodesInParallel(bool parallel)
    {
        var token = TestContext.Current.CancellationToken;
        var archivePath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-async.7z");
        var payload = CreateParallelDecodeTestArchive(archivePath);
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            archivePath,
            ReaderOptions.ForFilePath.WithEnableParallelism(parallel),
            token
        );
        await using var reader = await archive.ExtractAllEntriesAsync();
        var sevenZipReader = Assert.IsType<SevenZipArchive.SevenZipReader>(reader);
        sevenZipReader.DiagnosticsEnabled = true;

        Assert.True(await reader.MoveToNextEntryAsync(token));
        using var output = new MemoryStream();
        await using (var entryStream = await reader.OpenEntryStreamAsync(token))
        {
            await entryStream.CopyToAsync(output, token);
            Assert.Equal(parallel, sevenZipReader.DiagnosticsCurrentFolderStream is FileStream);
        }

        Assert.Equal(payload, output.ToArray());
    }

    [Fact]
    public async Task SevenZipArchive_EnableParallelism_AsyncEntryStreamAndDirectory()
    {
        var token = TestContext.Current.CancellationToken;
        var archivePath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-async.7z");
        var payload = CreateParallelDecodeTestArchive(archivePath);
        var destination = Path.Combine(SCRATCH_FILES_PATH, "out");
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            archivePath,
            ReaderOptions.ForFilePath.WithEnableParallelism(true),
            token
        );

        await foreach (var entry in archive.EntriesAsync)
        {
            using var output = new MemoryStream();
            await using var stream = await entry.OpenEntryStreamAsync(token);
            await stream.CopyToAsync(output, token);
            Assert.Equal(payload, output.ToArray());
        }
        Directory.CreateDirectory(destination);
        await archive.WriteToDirectoryAsync(destination, cancellationToken: token);

        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(destination, "payload.bin")));
    }

    [Fact]
    public async Task SevenZipArchive_EnableParallelism_AsyncDamagedBlock_SameErrorAsSequential()
    {
        var archivePath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-damaged.7z");
        CreateParallelDecodeTestArchive(archivePath);
        var bytes = File.ReadAllBytes(archivePath);
        // The payload of the first chunk starts after the 7z header and the chunk header.
        bytes.AsSpan(32 + 6, 16).Fill(0xFF);
        File.WriteAllBytes(archivePath, bytes);

        var sequential = await Assert.ThrowsAnyAsync<SharpCompressException>(() => Read(false));
        var parallel = await Assert.ThrowsAnyAsync<SharpCompressException>(() => Read(true));

        Assert.IsType(sequential.GetType(), parallel);

        async Task Read(bool enableParallelism)
        {
            var token = TestContext.Current.CancellationToken;
            await using var archive = await SevenZipArchive.OpenAsyncArchive(
                archivePath,
                ReaderOptions.ForFilePath.WithEnableParallelism(enableParallelism),
                token
            );
            var entry = await archive.EntriesAsync.FirstAsync(token);
            await using var stream = await entry.OpenEntryStreamAsync(token);
            await stream.CopyToAsync(Stream.Null, token);
        }
    }

    [Fact]
    public async Task Lzma2ParallelDecoder_Cancelled_DoesNotFallBackToSequential()
    {
        using var input = new MemoryStream([1, 0, 0, 42, 0]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Lzma2ParallelDecoder.TryScanBlocksAsync(
                input,
                0,
                input.Length,
                1,
                new CancellationToken(canceled: true)
            )
        );
    }

    [Fact]
    public void SevenZipArchive_ParallelFolderLimit_FallsBackAboveLimit()
    {
        var path = Path.Combine(SCRATCH_FILES_PATH, "parallel-folder-limit.7z");
        var payload = CreateParallelDecodeTestArchive(path);
        foreach (var limit in new[] { 0L, payload.LongLength - 1, payload.LongLength })
        {
            var options = new ReaderOptions
            {
                EnableParallelism = true,
                MaxSevenZipParallelFolderBytes = limit,
            };
            Assert.Equal(
                payload,
                ReadSinglePayloadEntry(
                    () => SevenZipArchive.OpenArchive(path, options),
                    out var streamType
                )
            );
            Assert.Equal(
                limit == payload.LongLength && Environment.ProcessorCount > 1,
                streamType == typeof(FileStream)
            );
        }
    }

    [Fact]
    public void SevenZipArchive_EnableParallelism_MultipartLzma2FallsBackToSequentialDecode()
    {
        var archivePath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-multipart.7z");
        var payload = CreateParallelDecodeTestArchive(archivePath);
        var archiveBytes = File.ReadAllBytes(archivePath);
        const int splitOffset = 64;
        Assert.True(archiveBytes.Length > splitOffset);

        var firstPartPath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-multipart.001");
        var secondPartPath = Path.Combine(SCRATCH_FILES_PATH, "parallel-decode-multipart.002");
        File.WriteAllBytes(firstPartPath, archiveBytes[..splitOffset]);
        File.WriteAllBytes(secondPartPath, archiveBytes[splitOffset..]);
        var parts = new[] { new FileInfo(firstPartPath), new FileInfo(secondPartPath) };

        Assert.Equal(
            payload,
            ReadSinglePayloadEntry(
                () =>
                    SevenZipArchive.OpenArchive(
                        parts,
                        ReaderOptions.ForFilePath.WithEnableParallelism(true)
                    ),
                out var folderStreamType
            )
        );
        Assert.NotEqual(typeof(FileStream), folderStreamType);
    }

    private static byte[] CreateParallelDecodeTestArchive(string archivePath)
    {
        // Highly repetitive so it compresses well, and large enough that -- combined with the
        // small dictionary below -- the encoder is forced to periodically reset the dictionary,
        // producing multiple independently-decodable LZMA2 restart blocks.
        var payload = new byte[20_000_000];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i % 7);
        }

        WriteParallelDecodeTestArchive(archivePath, payload);
        return payload;
    }

    private static void WriteParallelDecodeTestArchive(string archivePath, byte[] payload)
    {
        using var archiveStream = File.Create(archivePath);
        using var writer = new SevenZipWriter(
            archiveStream,
            new SevenZipWriterOptions(CompressionType.LZMA2)
            {
                LzmaProperties = new LzmaEncoderProperties(
                    eos: false,
                    dictionary: 1 << 20,
                    numFastBytes: 32
                ),
            }
        );
        using var source = new MemoryStream(payload);
        writer.Write("payload.bin", source, TestTime.Utc);
    }

    private static byte[] ReadSinglePayloadEntry(
        Func<IArchive> openArchive,
        out Type folderStreamType
    )
    {
        using var archive = Assert.IsType<SevenZipArchive>(openArchive());
        using var reader = archive.ExtractAllEntries();
        var sevenZipReader = Assert.IsType<SevenZipArchive.SevenZipReader>(reader);
        sevenZipReader.DiagnosticsEnabled = true;

        Assert.True(reader.MoveToNextEntry());
        using var entryStream = reader.OpenEntryStream();
        using var output = new MemoryStream();
        entryStream.CopyTo(output);

        folderStreamType = sevenZipReader.DiagnosticsCurrentFolderStream!.GetType();
        return output.ToArray();
    }
#endif
}
