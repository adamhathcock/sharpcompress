using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common.Rar;
using SharpCompress.Crypto;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Rar;

public class RarArchiveEntryStreamTests : TestBase
{
    [Theory]
    [InlineData("Rar.rar")]
    [InlineData("Rar5.rar")]
    public async Task Failed_Open_Keeps_The_First_Error_And_Disposes_Once(string file)
    {
        using var archive = (RarArchive)
            RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, file));
        var source = archive.Entries.First(x => !x.IsDirectory).Parts.Cast<RarFilePart>().Single();

        var part = new FaultyFilePart(source);
        var entry = new RarArchiveEntry(archive, [part], new ReaderOptions());
        Assert.Throws<EndOfStreamException>(() => entry.OpenEntryStream());
        Assert.Equal(1, part.Transform.DisposeCount);

        part = new FaultyFilePart(source);
        entry = new RarArchiveEntry(archive, [part], new ReaderOptions());
        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
            await entry.OpenEntryStreamAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal(1, part.Transform.DisposeCount);
    }

    private sealed class FaultyFilePart(RarFilePart source)
        : RarFilePart(source.MarkHeader, source.FileHeader, 0, null, new Rar5KeyCache())
    {
        public FaultyTransform Transform { get; } = new();

        internal override string FilePartName => "faulty";

        internal override Stream GetCompressedStream() => new FaultyStream();

        internal override BlockTransformer CreateDecryptor() => new(Transform);
    }

    private sealed class FaultyStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new EndOfStreamException();

#if !LEGACY_DOTNET
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            System.Threading.CancellationToken cancellationToken = default
        ) => throw new EndOfStreamException();
#endif

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            System.Threading.CancellationToken cancellationToken
        ) => throw new EndOfStreamException();
    }

    private sealed class FaultyTransform : ICryptoTransform
    {
        public int DisposeCount { get; private set; }

        public bool CanReuseTransform => false;
        public bool CanTransformMultipleBlocks => true;
        public int InputBlockSize => 16;
        public int OutputBlockSize => 16;

        public int TransformBlock(byte[] input, int offset, int count, byte[] output, int start) =>
            throw new NotSupportedException();

        public byte[] TransformFinalBlock(byte[] input, int offset, int count) =>
            throw new NotSupportedException();

        public void Dispose()
        {
            DisposeCount++;
            throw new ObjectDisposedException(nameof(FaultyTransform));
        }
    }
}
