using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using Xunit;

namespace SharpCompress.Test.Streams;

public class ZipCryptoBufferTests
{
    [Fact]
    public async Task ZipCrypto_Reuses_Scratch_And_Decrypts_Only_The_Bytes_Read()
    {
        var pool = new DirtyPool();
        var encoding = new ArchiveEncoding();
        var keys = PkwareTraditionalEncryptionData.ForWrite("test", encoding, 0, out var header);
        var data = new byte[16391];
        new Random(42).NextBytes(data);
        using var output = new MemoryStream();
        using var writer = new PkwareTraditionalCryptoStream(
            output,
            keys,
            CryptoMode.Encrypt,
            pool
        );
        writer.Write(data, 0, 5);
        await writer.WriteAsync(data, 5, data.Length - 5, CancellationToken.None);
        writer.Dispose();
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.Write(data, 0, 1));
        Assert.Equal(1, pool.Rents);
        Assert.Empty(pool.Outstanding);

        var readKeys = PkwareTraditionalEncryptionData.ForRead(
            "test",
            new LocalEntryHeader(encoding),
            header
        );
        using var input = new MemoryStream(output.ToArray());
        using var reader = new PkwareTraditionalCryptoStream(
            input,
            readKeys,
            CryptoMode.Decrypt,
            pool
        );
        var result = new byte[data.Length + 2];
        result[0] = result[result.Length - 1] = 0xCC;
        Assert.Equal(7, reader.Read(result, 1, 7));
        Assert.Equal(
            data.Length - 7,
            await reader.ReadAsync(result, 8, result.Length - 8, CancellationToken.None)
        );
        Assert.Equal(0xCC, result[0]);
        Assert.Equal(0xCC, result[result.Length - 1]);
        Assert.Equal(data, result.AsSpan(1, data.Length).ToArray());
        Assert.Equal(1, pool.Rents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Aes_Returns_Scratch_Even_When_Authentication_Fails(bool asyncDispose)
    {
        var pool = new DirtyPool();
        var keys = WinzipAesEncryptionData.ForWrite(WinzipAesKeySize.KeySize256, "test", out _);
        var data = new byte[8193];
        new Random(42).NextBytes(data);
        using var output = new MemoryStream();
        using var writer = new WinzipAesCryptoStream(output, keys, pool);
        writer.Write(data, 0, 3);
        await writer.WriteAsync(data, 3, data.Length - 3, CancellationToken.None);
        await writer.DisposeAsync();
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.Write(data, 0, 1));
        Assert.Equal(2, pool.Rents);
        Assert.Empty(pool.Outstanding);

        var bytes = output.ToArray();
        bytes[bytes.Length - 1] ^= 1;
        using var input = new MemoryStream(bytes);
        using var reader = new WinzipAesCryptoStream(input, keys, data.Length, pool);
        Assert.Equal(data[0], reader.ReadByte());
        if (asyncDispose)
        {
            await Assert.ThrowsAsync<InvalidFormatException>(async () =>
                await reader.DisposeAsync()
            );
        }
        else
        {
            Assert.Throws<InvalidFormatException>(() => reader.Dispose());
        }
        reader.Dispose();
        Assert.Empty(pool.Outstanding);
    }

    private sealed class DirtyPool : ArrayPool<byte>
    {
        public HashSet<byte[]> Outstanding { get; } = new();
        public int Rents { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            // Different stale bytes for encryption and decryption expose uninitialized counters.
            var buffer = new byte[minimumLength + 37];
            buffer.AsSpan().Fill((byte)++Rents);
            Outstanding.Add(buffer);
            return buffer;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            Assert.True(clearArray);
            Assert.True(Outstanding.Remove(array));
        }
    }
}
