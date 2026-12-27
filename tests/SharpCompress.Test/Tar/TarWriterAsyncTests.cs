using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Tar;
using Xunit;

namespace SharpCompress.Test.Tar;

public class TarWriterAsyncTests : WriterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Ustar_Splits_At_Last_Prefix_Fitting_Encoded_Bytes(bool useAsync)
    {
        var prefix = "a/" + new string('界', 51);
        const string suffix = "next/file.txt";
        var path = prefix + "/" + suffix;
        using var output = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR)
        {
            ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 },
        };
        await using (var writer = new TarWriter(output, options))
        {
            if (useAsync)
            {
                await writer.WriteAsync(path, Stream.Null, null);
            }
            else
            {
                writer.Write(path, Stream.Null, null);
            }
        }
        var bytes = output.ToArray();
        Assert.Equal(prefix, Encoding.UTF8.GetString(bytes, 345, 155));
        Assert.Equal(suffix, Encoding.UTF8.GetString(bytes, 0, 100).TrimEnd('\0'));
    }

    public TarWriterAsyncTests()
        : base(ArchiveType.Tar) => UseExtensionInsteadOfNameToVerify = true;

    [Theory]
    [InlineData(TarHeaderWriteFormat.USTAR)]
    [InlineData(TarHeaderWriteFormat.GNU_TAR_LONG_LINK)]
    public async Task Tar_Reused_Header_And_Padding_Do_Not_Leak_Previous_Bytes(
        TarHeaderWriteFormat format
    )
    {
        using var output = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None)
        {
            HeaderFormat = format,
            LeaveStreamOpen = true,
        };
        await using (var writer = new TarWriter(output, options))
        {
            writer.WriteDirectory("a-much-longer-directory", null);
            using var payload = new MemoryStream(new byte[] { 0xFF });
            await writer.WriteAsync("x", payload, null);
        }

        var bytes = output.ToArray();
        Assert.Equal((byte)'x', bytes[512]);
        Assert.All(bytes.Skip(513).Take(99), padding => Assert.Equal(0, padding));
        Assert.Equal(0xFF, bytes[1024]);
        Assert.All(bytes.Skip(1025), padding => Assert.Equal(0, padding));
    }

    [Fact]
    public async ValueTask Tar_Writer_Async() =>
        await WriteAsync(
            CompressionType.None,
            "Tar.noEmptyDirs.tar",
            "Tar.noEmptyDirs.tar",
            Encoding.GetEncoding(866)
        );

    [Fact]
    public async ValueTask Tar_BZip2_Writer_Async() =>
        await WriteAsync(
            CompressionType.BZip2,
            "Tar.noEmptyDirs.tar.bz2",
            "Tar.noEmptyDirs.tar.bz2",
            Encoding.GetEncoding(866)
        );

    [Fact]
    public async ValueTask Tar_LZip_Writer_Async() =>
        await WriteAsync(
            CompressionType.LZip,
            "Tar.noEmptyDirs.tar.lz",
            "Tar.noEmptyDirs.tar.lz",
            Encoding.GetEncoding(866)
        );

    [Fact]
    public async ValueTask Tar_Rar_Write_Async() =>
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await WriteAsync(
                CompressionType.Rar,
                "Zip.ppmd.noEmptyDirs.zip",
                "Zip.ppmd.noEmptyDirs.zip"
            )
        );

    [Theory]
    [InlineData(CompressionType.Xz)]
    [InlineData(CompressionType.ZStandard)]
    [InlineData(CompressionType.Lzw)]
    public async ValueTask Tar_UnsupportedWrapperCompression_Write_Async(
        CompressionType compressionType
    ) =>
        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await WriteAsync(
                compressionType,
                "Zip.ppmd.noEmptyDirs.zip",
                "Zip.ppmd.noEmptyDirs.zip"
            )
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async ValueTask Tar_Finalize_Archive_Async(bool finalizeArchive)
    {
        using var stream = new MemoryStream();
        using Stream content = File.OpenRead(Path.Combine(ORIGINAL_FILES_PATH, "jpg", "test.jpg"));
        await using (
            var writer = new TarWriter(
                new AsyncOnlyStream(stream, false),
                new TarWriterOptions(CompressionType.None, finalizeArchive)
            )
        )
        {
            await writer.WriteAsync("doesn't matter", content, null);
        }

        var paddedContentWithHeader = (content.Length / 512 * 512) + 512 + 512;
        var expectedStreamLength = finalizeArchive
            ? paddedContentWithHeader + (512 * 2)
            : paddedContentWithHeader;
        Assert.Equal(expectedStreamLength, stream.Length);
    }

    [Fact]
    public async ValueTask Tar_Ustar_HeaderFormat_WritesShortPath_Async()
    {
        using var stream = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR);
        await using (var writer = new TarWriter(new AsyncOnlyStream(stream), options))
        using (var content = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
        {
            await writer.WriteAsync("dir/file.txt", content, null);
        }

        stream.Position = 0;
        using var archive = TarArchive.OpenArchive(stream);
        Assert.Single(archive.Entries);
        Assert.Equal("dir/file.txt", archive.Entries.Single().Key);
    }

    [Fact]
    public async ValueTask Tar_Ustar_HeaderFormat_ThrowsForLongPath_Async()
    {
        var longName = new string('a', 160) + ".txt";

        using var stream = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR);
        await using var writer = new TarWriter(new AsyncOnlyStream(stream), options);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("hello"));

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await writer.WriteAsync(longName, content, null)
        );
    }

    [Theory]
    [InlineData('/')]
    [InlineData('\\')]
    public async ValueTask Tar_Ustar_HeaderFormat_WritesLongPathUsingPrefix_Async(char separator)
    {
        // 186 bytes: too long for the 100 byte name field, but splittable into prefix + name
        var longName =
            new string('a', 60)
            + separator
            + new string('b', 60)
            + separator
            + new string('c', 60)
            + ".txt";

        using var stream = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR);
        await using (var writer = new TarWriter(new AsyncOnlyStream(stream), options))
        using (var content = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
        {
            await writer.WriteAsync(longName, content, null);
        }

        stream.Position = 0;
        using var archive = TarArchive.OpenArchive(stream);
        Assert.Single(archive.Entries);
        Assert.Equal(longName.Replace('\\', '/'), archive.Entries.Single().Key);
    }

    [Theory]
    [InlineData(155, 10)]
    [InlineData(50, 100)]
    [InlineData(155, 100)]
    public async ValueTask Tar_Ustar_HeaderFormat_FillsPrefixAndNameFields_Async(
        int prefixLength,
        int nameLength
    )
    {
        // POSIX lets the 155 byte prefix and the 100 byte name use every byte
        // without a terminating NUL.
        var longName = new string('a', prefixLength) + "/" + new string('b', nameLength);

        using var stream = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR);
        await using (var writer = new TarWriter(new AsyncOnlyStream(stream), options))
        using (var content = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
        {
            await writer.WriteAsync(longName, content, null);
        }

        var header = stream.ToArray();
        Assert.Equal(
            new string('b', nameLength),
            Encoding.ASCII.GetString(header, 0, 100).TrimEnd('\0')
        );
        Assert.Equal(
            new string('a', prefixLength),
            Encoding.ASCII.GetString(header, 345, 155).TrimEnd('\0')
        );

        stream.Position = 0;
        using var archive = TarArchive.OpenArchive(stream);
        Assert.Single(archive.Entries);
        Assert.Equal(longName, archive.Entries.Single().Key);
    }

    [Fact]
    public async ValueTask Tar_GnuLongLink_HeaderFormat_WritesLongPath_Async()
    {
        var longName = new string('a', 160) + ".txt";

        using var stream = new MemoryStream();
        var options = new TarWriterOptions(
            CompressionType.None,
            true,
            TarHeaderWriteFormat.GNU_TAR_LONG_LINK
        );

        await using (var writer = new TarWriter(new AsyncOnlyStream(stream), options))
        using (var content = new MemoryStream(Encoding.UTF8.GetBytes("hello")))
        {
            await writer.WriteAsync(longName, content, null);
        }

        stream.Position = 0;
        using var archive = TarArchive.OpenArchive(stream);
        Assert.Single(archive.Entries);
        Assert.Equal(longName, archive.Entries.Single().Key);
    }

    [Fact]
    public async ValueTask Tar_Ustar_HeaderFormat_ThrowsForLongDirectory_Async()
    {
        var longDirectory = new string('a', 170);

        using var stream = new MemoryStream();
        var options = new TarWriterOptions(CompressionType.None, true, TarHeaderWriteFormat.USTAR);
        await using var writer = new TarWriter(new AsyncOnlyStream(stream), options);

        await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            await writer.WriteDirectoryAsync(longDirectory, null)
        );
    }
}
