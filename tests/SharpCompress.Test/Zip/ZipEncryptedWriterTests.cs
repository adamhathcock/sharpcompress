using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipEncryptedWriterTests
{
    private const string Password = "zip-pässword";
    private static readonly DateTime Modified = new(2024, 5, 6, 17, 42, 12);

    private static byte[] Payload()
    {
        var bytes = new byte[200001];
        new Random(123).NextBytes(bytes);
        return bytes;
    }

    [Theory]
    [InlineData(ZipEncryptionType.Aes128)]
    [InlineData(ZipEncryptionType.Aes256)]
    [InlineData(ZipEncryptionType.PkwareTraditional)]
    public void Zip_Encrypted_Chunked_Writes(ZipEncryptionType encryption)
    {
        var data = Payload();
        using var output = new MemoryStream();
        var options = new ZipWriterOptions(CompressionType.None)
        {
            Password = Password,
            EncryptionType = encryption,
            ArchiveEncoding = new ArchiveEncoding { Default = Encoding.UTF8 },
        };
        using (var writer = new ZipWriter(output, options))
        {
            writer.WriteDirectory("data", Modified);
            using (
                var entry = writer.WriteToStream(
                    "data/é.bin",
                    new ZipWriterEntryOptions { ModificationDateTime = Modified }
                )
            )
            {
                entry.Write(data, 0, 5);
                entry.Flush();
                entry.Write(data, 5, 4097);
                entry.Write(data, 4102, data.Length - 4102);
            }
            writer.Write("empty", Stream.Null, Modified);
        }

        Assert.True(output.CanWrite);
        output.Position = 0;
        using var archive = ZipArchive.OpenArchive(
            output,
            new ReaderOptions { Password = Password }
        );
        var entries = archive.Entries.ToArray();
        Assert.Equal(3, entries.Length);
        Assert.True(entries[0].IsDirectory);
        Assert.False(entries[0].IsEncrypted);
        Assert.Equal("data/é.bin", entries[1].Key);
        Assert.True(entries[1].IsEncrypted);
        Assert.Equal(CompressionType.None, entries[1].CompressionType);
        Assert.Equal(Payload(), Read(entries[1].OpenEntryStream()));
        Assert.True(entries[2].IsEncrypted);
        Assert.Empty(Read(entries[2].OpenEntryStream()));
    }

    [Theory]
    [InlineData(CompressionType.Deflate, ZipEncryptionType.Aes256)]
    [InlineData(CompressionType.Deflate, ZipEncryptionType.PkwareTraditional)]
    [InlineData(CompressionType.BZip2, ZipEncryptionType.Aes128)]
    [InlineData(CompressionType.PPMd, ZipEncryptionType.Aes256)]
    [InlineData(CompressionType.ZStandard, ZipEncryptionType.Aes256)]
    [InlineData(CompressionType.ZStandard, ZipEncryptionType.PkwareTraditional)]
    public void Zip_Encrypted_Compressed_Data(CompressionType method, ZipEncryptionType encryption)
    {
        var data = Payload();
        using var output = new MemoryStream();
        using var source = new MemoryStream(data);
        using (
            var writer = WriterFactory.OpenWriter(
                output,
                ArchiveType.Zip,
                new ZipWriterOptions(method) { Password = Password, EncryptionType = encryption }
            )
        )
        {
            writer.Write("test.bin", source, Modified);
        }
        output.Position = 0;
        using var archive = ZipArchive.OpenArchive(
            output,
            new ReaderOptions { Password = Password }
        );
        var entry = Assert.Single(archive.Entries);
        Assert.True(entry.IsEncrypted);
        Assert.Equal(method, entry.CompressionType);
        Assert.Equal(data, Read(entry.OpenEntryStream()));
    }

    [Theory]
    [InlineData(ZipEncryptionType.Aes256, false)]
    [InlineData(ZipEncryptionType.Aes128, true)]
    [InlineData(ZipEncryptionType.PkwareTraditional, true)]
    public async Task Zip_Encrypted_Async_Writer(ZipEncryptionType encryption, bool forwardOnly)
    {
        var data = Payload();
        using var output = new MemoryStream();
        using var destination = new AsyncOnlyStream(
            forwardOnly ? new ForwardOnlyStream(output) : output
        );
        var options = new ZipWriterOptions(CompressionType.Deflate)
        {
            Password = Password,
            EncryptionType = encryption,
            UseZip64 = true,
        };
        using var source = new MemoryStream(data);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await using (
            var writer = await WriterFactory.OpenAsyncWriter(destination, ArchiveType.Zip, options)
        )
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await writer.WriteAsync("canceled", source, Modified, canceled.Token)
            );
            await writer.WriteAsync("data", source, Modified, CancellationToken.None);
            await writer.WriteAsync("empty", Stream.Null, Modified, CancellationToken.None);
        }

        Assert.True(destination.CanWrite);
        output.Position = 0;
        await using var reader = await ReaderFactory.OpenAsyncReader(
            output,
            new ReaderOptions { Password = Password }
        );
        Assert.True(await reader.MoveToNextEntryAsync());
        Assert.True(reader.Entry.IsEncrypted);
        using var extracted = new MemoryStream();
        await reader.WriteEntryToAsync(extracted, CancellationToken.None);
        Assert.Equal(data, extracted.ToArray());
        Assert.True(await reader.MoveToNextEntryAsync());
        Assert.Equal("empty", reader.Entry.Key);
        await reader.WriteEntryToAsync(extracted, CancellationToken.None);
        Assert.Equal(data.Length, extracted.Length);
        Assert.False(await reader.MoveToNextEntryAsync());
    }

    [Fact]
    public void Zip_Archive_Password_Defaults_To_Ae2_With_Zero_Crc()
    {
        using var output = new MemoryStream();
        using var source = new MemoryStream(Payload());
        using (var archive = ZipArchive.CreateArchive())
        {
            archive.AddEntry("a", source, false);
            archive.SaveTo(
                output,
                new ZipWriterOptions(CompressionType.Deflate) { Password = Password }
            );
        }

        var zip = output.ToArray();
        var central = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6));
        Assert.Equal(99, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(8)));
        Assert.Equal(99, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(central + 10)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(14)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(central + 16)));
        byte[] aes256Deflate = [1, 0x99, 7, 0, 2, 0, (byte)'A', (byte)'E', 3, 8, 0];
        Assert.Equal(aes256Deflate, zip.AsSpan(31, 11).ToArray());
        Assert.Equal(aes256Deflate, zip.AsSpan(central + 47, 11).ToArray());

        // The last ten bytes before the central directory authenticate the ciphertext.
        zip[central - 1] ^= 1;
        using var tampered = new MemoryStream(zip);
        using var reopened = ZipArchive.OpenArchive(
            tampered,
            new ReaderOptions { Password = Password }
        );
        Assert.Throws<InvalidFormatException>(() =>
            Read(reopened.Entries.Single().OpenEntryStream())
        );
    }

    public static TheoryData<CompressionType, bool, bool> DamagedTagCases()
    {
        var data = new TheoryData<CompressionType, bool, bool>();
        foreach (
            var compression in new[]
            {
                CompressionType.None,
                CompressionType.Deflate,
                CompressionType.BZip2,
                CompressionType.PPMd,
                CompressionType.ZStandard,
            }
        )
        {
            foreach (var readAll in new[] { false, true })
            {
                data.Add(compression, readAll, false);
                data.Add(compression, readAll, true);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(DamagedTagCases))]
    public async Task Zip_Aes_Rejects_Damaged_Tag(
        CompressionType compression,
        bool readAll,
        bool useAsync
    )
    {
        using var output = new MemoryStream();
        var options = new ZipWriterOptions(compression)
        {
            Password = Password,
            EncryptionType = ZipEncryptionType.Aes256,
        };
        using (var writer = new ZipWriter(output, options))
        using (var source = new MemoryStream(Payload()))
        {
            writer.Write("a", source, Modified);
        }
        var zip = output.ToArray();
        var central = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6));

        // The unchanged archive is valid, so only the tag can cause the error.
        await ReadArchive();
        await ReadForward();
        zip[central - 1] ^= 1;
        await Assert.ThrowsAsync<InvalidFormatException>(ReadArchive);
        await Assert.ThrowsAsync<InvalidFormatException>(ReadForward);

        async Task ReadArchive()
        {
            using var archive = ZipArchive.OpenArchive(
                new MemoryStream(zip),
                new ReaderOptions { Password = Password }
            );
            var entry = archive.Entries.Single();
            await ReadEntry(
                useAsync
                    ? await entry.OpenEntryStreamAsync(TestContext.Current.CancellationToken)
                    : entry.OpenEntryStream()
            );
        }

        async Task ReadForward()
        {
            using var reader = ReaderFactory.OpenReader(
                new MemoryStream(zip),
                new ReaderOptions { Password = Password }
            );
            Assert.True(reader.MoveToNextEntry());
            await ReadEntry(reader.OpenEntryStream());
        }

        async Task ReadEntry(Stream stream)
        {
            using var result = new MemoryStream();
            if (useAsync)
            {
                await using var scope = stream.DisposeAsyncScope();
                await stream.ReadAsync(new byte[10], 0, 10, TestContext.Current.CancellationToken);
                if (readAll)
                {
                    await stream.CopyToAsync(result, 4096, TestContext.Current.CancellationToken);
                }
            }
            else
            {
                using var scope = stream;
                _ = stream.Read(new byte[10], 0, 10);
                if (readAll)
                {
                    stream.CopyTo(result);
                }
            }
        }
    }

    [Fact]
    public void Zip_Encrypted_Requires_Correct_Password()
    {
        using var output = new MemoryStream();
        var options = new ZipWriterOptions(CompressionType.None)
        {
            Password = Password,
            LeaveStreamOpen = false,
        };
        using (var writer = new ZipWriter(output, options))
        using (var source = new MemoryStream(Payload()))
        {
            writer.Write("a", source, Modified);
        }
        Assert.False(output.CanWrite);

        using var input = new MemoryStream(output.ToArray());
        using var archive = ZipArchive.OpenArchive(input, new ReaderOptions { Password = "wrong" });
        Assert.Throws<InvalidFormatException>(() =>
            Read(archive.Entries.Single().OpenEntryStream())
        );
    }

    [Fact]
    public void Zip_Encryption_Rejects_Invalid_Options_Before_Writing()
    {
        using var output = new MemoryStream();
        var options = new ZipWriterOptions(CompressionType.Deflate)
        {
            EncryptionType = ZipEncryptionType.Aes128,
        };
        Assert.Throws<ArgumentException>(() => new ZipWriter(output, options));
        Assert.Throws<ArgumentException>(() =>
            new ZipWriter(output, options with { Password = "" })
        );
        options.Password = Password;
        Assert.DoesNotContain(Password, options.ToString());
        using var writer = new ZipWriter(output, options);
        Assert.Throws<NotSupportedException>(() =>
            writer.WriteToStream(
                "a",
                new ZipWriterEntryOptions
                {
                    CompressionType = CompressionType.LZMA,
                    CompressionLevel = 0,
                }
            )
        );
        Assert.Equal(0, output.Length);
    }

    private static byte[] Read(Stream stream)
    {
        using (stream)
        {
            using var result = new MemoryStream();
            stream.CopyTo(result);
            return result.ToArray();
        }
    }
}
