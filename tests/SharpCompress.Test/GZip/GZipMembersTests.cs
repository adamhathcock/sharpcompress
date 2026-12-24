using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.GZip;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Crypto;
using SharpCompress.Detection;
using SharpCompress.Readers;
using SharpCompress.Readers.GZip;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.GZip;

/// <summary>
/// A GZip file can hold several members one after the other (RFC 1952, section 2.2).
/// </summary>
public class GZipMembersTests : TestBase
{
    public GZipMembersTests() => UseExtensionInsteadOfNameToVerify = true;

    private const byte HEADER_CRC = 0x02;
    private const byte EXTRA = 0x04;
    private const byte NAME = 0x08;
    private const byte COMMENT = 0x10;

    private static readonly byte[] Large = Enumerable
        .Range(0, 70000)
        .Select(i => (byte)(i * i / 77))
        .ToArray();

    // An empty member in the middle must not look like the end of the file.
    private static readonly byte[] Members =
    [
        .. CreateMember("first "u8.ToArray()),
        .. CreateMember([]),
        .. CreateMember(Large, HEADER_CRC | EXTRA | NAME | COMMENT),
        .. CreateMember(" last"u8.ToArray()),
    ];

    private static readonly byte[] Content = [.. "first "u8, .. Large, .. " last"u8];

    private static byte[] CreateMember(byte[] content, byte flags = 0, int extraLength = 300)
    {
        using var output = new MemoryStream();
        output.Write([0x1F, 0x8B, 8, flags, 0, 0, 0, 0, 0, 0xFF], 0, 10);
        if ((flags & EXTRA) != 0)
        {
            output.WriteByte((byte)extraLength);
            output.WriteByte((byte)(extraLength >> 8));
            output.Write(new byte[extraLength], 0, extraLength);
        }
        if ((flags & NAME) != 0)
        {
            var name = Encoding.ASCII.GetBytes($"{content.Length}.bin\0");
            output.Write(name, 0, name.Length);
        }
        if ((flags & COMMENT) != 0)
        {
            output.Write("comment\0"u8.ToArray(), 0, 8);
        }
        if ((flags & HEADER_CRC) != 0)
        {
            output.Write([0, 0], 0, 2);
        }
        using (
            var deflate = new DeflateStream(
                output,
                CompressionMode.Compress,
                CompressionLevel.Default,
                leaveOpen: true
            )
        )
        {
            deflate.Write(content, 0, content.Length);
        }
        var trailer = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, Crc32Stream.Compute(content));
        BinaryPrimitives.WriteInt32LittleEndian(trailer.AsSpan(4), content.Length);
        output.Write(trailer, 0, trailer.Length);
        return output.ToArray();
    }

    private static async Task<byte[]> ReadToEnd(Stream stream, bool useAsync)
    {
        using var output = new MemoryStream();
        if (useAsync)
        {
            await stream.CopyToAsync(output, 81920, CancellationToken.None);
        }
        else
        {
            stream.CopyTo(output);
        }
        return output.ToArray();
    }

    private static async Task<byte[]> ReadGZipStream(byte[] data, bool useAsync)
    {
        using var stream = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        return await ReadToEnd(stream, useAsync);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, int.MaxValue)]
    [InlineData(true, int.MaxValue)]
    public async Task GZipStream_Reads_All_Members(bool useAsync, int maxReadSize)
    {
        using var input = new ShortReadStream(new MemoryStream(Members), maxReadSize);
        using var stream = new GZipStream(input, CompressionMode.Decompress);

        Assert.Equal(Content, await ReadToEnd(stream, useAsync));
        // The first member has no name. The names of the next ones are not used.
        Assert.Null(stream.FileName);
        // Everything but the trailer of the last member.
        Assert.Equal(Members.Length - 8, stream.Position);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipStream_Ignores_Data_After_The_Last_Member(bool useAsync)
    {
        foreach (var trailing in new[] { new byte[100], [0x1F], [0x1F, 0x8B, 7, 0] })
        {
            using var input = new MemoryStream([.. Members, .. trailing]);
            using var stream = new GZipStream(input, CompressionMode.Decompress);
            Assert.Equal(Content, await ReadToEnd(stream, useAsync));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipStream_Throws_When_The_Next_Header_Is_Truncated(bool useAsync)
    {
        var next = CreateMember(Large, HEADER_CRC | EXTRA | NAME | COMMENT);
        var headerLength = 10 + 2 + 300 + "70000.bin".Length + 1 + "comment".Length + 1 + 2;
        foreach (var length in new[] { 3, 9, 11, 200, 315, 325, headerLength - 1 })
        {
            // Disposing the stream must not replace the error.
            var exception = await Assert.ThrowsAsync<ZlibException>(() =>
                ReadGZipStream([.. Members, .. next.AsSpan(0, length)], useAsync)
            );
            Assert.Contains("header", exception.Message);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipArchive_Extracts_All_Members(bool useAsync)
    {
        using var archive = GZipArchive.OpenArchive(new MemoryStream(Members));
        var entry = archive.Entries.Single();
        var destination = Path.Combine(SCRATCH_FILES_PATH, "archive.bin");
        if (useAsync)
        {
            await entry.WriteToFileAsync(destination, cancellationToken: CancellationToken.None);
        }
        else
        {
            entry.WriteToFile(destination);
        }

        Assert.Equal(Content, File.ReadAllBytes(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZipReader_Extracts_All_Members(bool useAsync)
    {
        var destination = Path.Combine(SCRATCH_FILES_PATH, "reader.bin");
        await ReadForwardOnly(Members, destination, useAsync);

        Assert.Equal(Content, File.ReadAllBytes(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GZip_Extraction_Checks_Every_Member(bool useAsync)
    {
        var first = CreateMember("first "u8.ToArray(), NAME);
        var last = CreateMember(" last"u8.ToArray());
        // The checksum and the size of the first member, and the checksum of the last one.
        foreach (var offset in new[] { first.Length - 8, first.Length - 4, first.Length + 14 })
        {
            byte[] data = [.. first, .. last];
            data[offset] ^= 1;
            var destination = Path.Combine(SCRATCH_FILES_PATH, "corrupt.bin");

            await Assert.ThrowsAsync<ZlibException>(() => ReadGZipStream(data, useAsync));

            using var archive = GZipArchive.OpenArchive(new MemoryStream(data));
            var entry = archive.Entries.Single();
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
            {
                if (useAsync)
                {
                    await entry.WriteToFileAsync(
                        destination,
                        cancellationToken: CancellationToken.None
                    );
                }
                else
                {
                    entry.WriteToFile(destination);
                }
            });
            await Assert.ThrowsAsync<InvalidFormatException>(() =>
                ReadForwardOnly(data, destination, useAsync)
            );
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReaderFactory_Rewinds_After_Small_Members_With_Large_Headers(bool useAsync)
    {
        // Format detection needs 512 bytes to look for a tar header. The members before them
        // are larger than the rewind buffer.
        byte[] data =
        [
            .. Enumerable
                .Range(0, 4)
                .SelectMany(_ => CreateMember("x"u8.ToArray(), EXTRA, extraLength: 40000)),
            .. CreateMember(Large),
        ];
        byte[] expected = [.. "xxxx"u8, .. Large];

        Stream input = new ForwardOnlyStream(new MemoryStream(data));
        using var output = new MemoryStream();
        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(input),
                cancellationToken: CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await reader.WriteEntryToAsync(output, CancellationToken.None);
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryTo(output);
        }

        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void Detection_Agrees_With_The_Reader_When_The_First_Member_Is_Small()
    {
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        byte[] data =
        [
            .. CreateMember(tar.AsSpan(0, 100).ToArray()),
            .. CreateMember(tar.AsSpan(100).ToArray()),
        ];

        using var reader = ReaderFactory.OpenReader(new MemoryStream(data));
        Assert.Equal(
            reader.Type,
            ArchiveDetector.DetectArchive(new MemoryStream(data))?.ContainerType
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_Reader_Reads_All_Members(bool useAsync)
    {
        var tar = File.ReadAllBytes(Path.Combine(TEST_ARCHIVES_PATH, "Tar.tar"));
        // The second member starts in the data of an entry.
        byte[] data =
        [
            .. CreateMember(tar.AsSpan(0, 3000).ToArray()),
            .. CreateMember(tar.AsSpan(3000).ToArray()),
        ];

        Stream input = new ForwardOnlyStream(new MemoryStream(data));
        if (useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(input),
                cancellationToken: CancellationToken.None
            );
            await reader.WriteAllToDirectoryAsync(
                SCRATCH_FILES_PATH,
                cancellationToken: CancellationToken.None
            );
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input);
            reader.WriteAllToDirectory(SCRATCH_FILES_PATH);
        }

        VerifyFiles();
    }

    private static async Task ReadForwardOnly(byte[] data, string destination, bool useAsync)
    {
        Stream input = new ForwardOnlyStream(new MemoryStream(data));
        if (useAsync)
        {
            await using var reader = await GZipReader.OpenAsyncReader(
                new AsyncOnlyStream(input),
                cancellationToken: CancellationToken.None
            );
            Assert.True(await reader.MoveToNextEntryAsync(CancellationToken.None));
            await reader.WriteEntryToFileAsync(
                destination,
                cancellationToken: CancellationToken.None
            );
        }
        else
        {
            using var reader = GZipReader.OpenReader(input);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryToFile(destination);
        }
    }
}
