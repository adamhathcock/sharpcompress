#if NET10_0_OR_GREATER
using System;
using System.IO;
using System.Security.Cryptography;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ImageArchiveTests
{
    private const int PageCount = 22;
    private static string DirectoryPath =>
        Environment.GetEnvironmentVariable("SHARPCOMPRESS_IMAGES")!;
    public static bool Enabled => !string.IsNullOrEmpty(DirectoryPath);

    [Theory(
        SkipUnless = nameof(Enabled),
        Skip = "Set SHARPCOMPRESS_IMAGES as described in SharpCompress.Performance/README.md."
    )]
    [InlineData(CompressionType.None)]
    [InlineData(CompressionType.None, true)]
    [InlineData(CompressionType.Deflate)]
    [InlineData(CompressionType.BZip2)]
    [InlineData(CompressionType.LZMA)]
    [InlineData(CompressionType.PPMd)]
    [InlineData(CompressionType.ZStandard)]
    public void Zip_Images_RoundTrip(CompressionType method, bool zip64 = false)
    {
        var suffix = zip64 ? "-zip64" : "";
        var path = Path.Combine(DirectoryPath, $"sharp-{method}{suffix}.cbz");
        using (var output = File.Create(path))
        using (
            var writer = new ZipWriter(output, new ZipWriterOptions(method) { UseZip64 = zip64 })
        )
        {
            for (var number = 1; number <= PageCount; number++)
            {
                var name = $"{number:000}.jpg";
                using var page = File.OpenRead(Path.Combine(DirectoryPath, name));
                writer.Write(name, page);
            }
        }
        VerifyImages(path, method);
    }

    [Theory(
        SkipUnless = nameof(Enabled),
        Skip = "Set SHARPCOMPRESS_IMAGES as described in SharpCompress.Performance/README.md."
    )]
    [InlineData(CompressionType.None)]
    [InlineData(CompressionType.Deflate)]
    [InlineData(CompressionType.BZip2)]
    [InlineData(CompressionType.LZMA)]
    [InlineData(CompressionType.PPMd)]
    [InlineData(CompressionType.ZStandard)]
    [InlineData(CompressionType.Deflate64)]
    [InlineData(CompressionType.Xz)]
    [InlineData(CompressionType.Rar)]
    public void Images_Read_ExternalArchive(CompressionType method)
    {
        var extension = method == CompressionType.Rar ? "cbr" : "cbz";
        var path = Path.Combine(DirectoryPath, $"local-{method}.{extension}");
        Assert.SkipUnless(File.Exists(path), $"Missing external fixture for {method}: {path}");
        VerifyImages(path, method);
    }

    private static void VerifyImages(string path, CompressionType method)
    {
        using var archive = ArchiveFactory.OpenArchive(path);
        var number = 0;
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.OpenEntryStream();
            VerifyPage(++number, method, entry, stream);
        }
        Assert.Equal(PageCount, number);

        using var reader = ReaderFactory.OpenReader(path);
        number = 0;
        while (reader.MoveToNextEntry())
        {
            using var stream = reader.OpenEntryStream();
            VerifyPage(++number, method, reader.Entry, stream);
        }
        Assert.Equal(PageCount, number);
    }

    private static void VerifyPage(int number, CompressionType method, IEntry entry, Stream stream)
    {
        var name = $"{number:000}.jpg";
        Assert.Equal(name, entry.Key);
        Assert.Equal(method, entry.CompressionType);
        using var original = File.OpenRead(Path.Combine(DirectoryPath, name));
        Assert.Equal(original.Length, entry.Size);
        Assert.Equal(SHA256.HashData(original), SHA256.HashData(stream));
    }
}
#endif
