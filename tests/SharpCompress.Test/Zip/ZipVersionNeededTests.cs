using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipVersionNeededTests
{
    // APPNOTE 4.4.3.2: 2.0 for deflate, 4.5 for ZIP64, 4.6 for BZip2, 5.1 for AES
    // and 6.3 for LZMA and PPMd. Info-ZIP unzip skips entries that ask for more than 4.6.
    [Theory]
    [InlineData(CompressionType.Deflate, false, null, 20)]
    [InlineData(CompressionType.Deflate, true, null, 45)]
    [InlineData(CompressionType.BZip2, false, null, 46)]
    [InlineData(CompressionType.BZip2, true, null, 46)]
    [InlineData(CompressionType.BZip2, false, "password", 51)]
    [InlineData(CompressionType.LZMA, false, null, 63)]
    [InlineData(CompressionType.PPMd, false, null, 63)]
    [InlineData(CompressionType.ZStandard, false, null, 63)]
    public async Task Headers_Declare_Version_Needed_To_Extract(
        CompressionType compressionType,
        bool useZip64,
        string? password,
        int expected
    )
    {
        foreach (var seekable in new[] { true, false })
        {
            using var buffer = new MemoryStream();
            Stream destination = seekable ? buffer : new ForwardOnlyStream(buffer);
            var options = new ZipWriterOptions(compressionType)
            {
                LeaveStreamOpen = true,
                UseZip64 = useZip64,
                Password = password,
                EncryptionType = password is null
                    ? ZipEncryptionType.None
                    : ZipEncryptionType.Aes256,
            };
            await using (var writer = new ZipWriter(destination, options))
            {
                await writer.WriteAsync("a.txt", new MemoryStream(new byte[100]), (DateTime?)null);
            }

            var zip = buffer.ToArray();
            var centralDirectory = zip.AsSpan().IndexOf("PK\u0001\u0002"u8);
            Assert.Equal(expected, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(4)));
            Assert.Equal(
                expected,
                BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(centralDirectory + 6))
            );
        }
    }
}
