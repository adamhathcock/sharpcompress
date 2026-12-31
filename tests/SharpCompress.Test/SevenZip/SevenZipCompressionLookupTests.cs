using System;
using System.IO;
using System.Linq;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA.Utilities;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipCompressionLookupTests
{
    [Fact]
    public void FolderOffsets_SkipEmptyEntries_AndResetAcrossFolders()
    {
        const long large = (long)uint.MaxValue + 1;
        var db = new ArchiveDatabase(new PasswordProvider())
        {
            _folders = [new CFolder(), new CFolder(), new CFolder()],
            _numUnpackStreamsVector = [2, 0, 2],
            _files =
            [
                new CFileItem { HasStream = false },
                new CFileItem { Size = large },
                new CFileItem { HasStream = false },
                new CFileItem { Size = 12 },
                new CFileItem { Size = 5 },
                new CFileItem { Size = 3 },
            ],
        };
        db.Fill();
        Assert.Equal(0L, db._files[1].OffsetInFolder);
        Assert.Equal(large, db._files[3].OffsetInFolder);
        Assert.Equal(0L, db._files[4].OffsetInFolder);
        Assert.Equal(5L, db._files[5].OffsetInFolder);
        db._files[1].Size = 7;
        db.Fill();
        Assert.Equal(7L, db._files[3].OffsetInFolder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportsCodecWithOrWithoutAes(bool encrypted)
    {
        var part = CreatePart(encrypted, true);
        Assert.Equal(CompressionType.LZMA, part.CompressionType);
        Assert.Equal(CompressionType.LZMA, part.CompressionType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingCodecRetainsInvalidFormatError(bool encrypted) =>
        Assert.Throws<InvalidFormatException>(() => CreatePart(encrypted, false).CompressionType);

#if !LEGACY_DOTNET && !DEBUG
    [Fact]
    public void UncachedLookupDoesNotAllocate()
    {
        // The property caches its result, so each lookup needs its own part.
        var samples = Enumerable
            .Range(0, 4)
            .Select(_ => Enumerable.Range(0, 1_000).Select(_ => CreatePart(true, true)).ToArray())
            .ToArray();
        // Warm up the full loop. One-time runtime costs can still affect a batch,
        // but a per-lookup allocation would appear in every batch.
        _ = MeasureBatch(samples[0]);
        var allocated = long.MaxValue;
        for (var sample = 1; sample < samples.Length; sample++)
        {
            allocated = Math.Min(allocated, MeasureBatch(samples[sample]));
        }
        Assert.Equal(0L, allocated);

        static long MeasureBatch(SevenZipFilePart[] parts)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            foreach (var part in parts)
            {
                _ = part.CompressionType;
            }
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
    }
#endif

    private static SevenZipFilePart CreatePart(bool encrypted, bool codec)
    {
        var folder = new CFolder();
        if (encrypted)
        {
            folder._coders.Add(new CCoderInfo { _methodId = CMethodId.K_AES });
        }
        if (codec)
        {
            folder._coders.Add(new CCoderInfo { _methodId = CMethodId.K_LZMA2 });
        }
        var database = new ArchiveDatabase(new PasswordProvider());
        database._files = new CFileItem[1];
        database._folders.Add(folder);
        database._fileIndexToFolderIndexMap.Add(0);
        return new SevenZipFilePart(Stream.Null, database, 0, new ArchiveEncoding());
    }

    private sealed class PasswordProvider : IPasswordProvider
    {
        public string? CryptoGetTextPassword() => null;
    }
}
