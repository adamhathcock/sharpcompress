using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.SingleFile;

namespace SharpCompress.Factories;

/// <summary>
/// Opens files that are compressed without an archive format around them, such as .bz2 and .xz.
/// </summary>
internal sealed class SingleFileFactory(
    string name,
    ArchiveType archiveType,
    CompressionType compressionType,
    Func<Stream, bool> isMatch,
    Func<Stream, CancellationToken, ValueTask<bool>> isMatchAsync,
    params string[] extensions
) : Factory, IReaderFactory
{
    private readonly TarFactory tarFactory = new();

    internal static IEnumerable<SingleFileFactory> CreateAll() =>
        [
            new(
                "BZip2",
                ArchiveType.BZip2,
                CompressionType.BZip2,
                BZip2Stream.IsBZip2,
                BZip2Stream.IsBZip2Async,
                "bz2"
            ),
            new(
                "LZip",
                ArchiveType.LZip,
                CompressionType.LZip,
                LZipStream.IsLZipFile,
                LZipStream.IsLZipFileAsync,
                "lz"
            ),
            new(
                "XZ",
                ArchiveType.Xz,
                CompressionType.Xz,
                XZStream.IsXZStream,
                XZStream.IsXZStreamAsync,
                "xz"
            ),
            new(
                "ZStandard",
                ArchiveType.ZStandard,
                CompressionType.ZStandard,
                ZStandardStream.IsZStandard,
                ZStandardStream.IsZStandardAsync,
                "zst",
                "zstd"
            ),
        ];

    internal ArchiveType ArchiveType => archiveType;

    internal CompressionType CompressionType => compressionType;

    internal string[] Extensions => extensions;

    public override string Name => name;

    public override ArchiveType? KnownArchiveType => archiveType;

    public override IEnumerable<string> GetSupportedExtensions() => extensions;

    public override bool IsArchive(Stream stream, ReaderOptions readerOptions) => isMatch(stream);

    public override ValueTask<bool> IsArchiveAsync(
        Stream stream,
        ReaderOptions readerOptions,
        CancellationToken cancellationToken = default
    ) => isMatchAsync(stream, cancellationToken);

    internal override bool TryOpenReader(
        SharpCompressStream stream,
        ReaderOptions options,
        out IReader? reader
    )
    {
        if (HasExtensionHint(options))
        {
            stream.Rewind();
            if (isMatch(stream) && tarFactory.TryOpenReader(stream, options, out reader))
            {
                return true;
            }
        }
        return base.TryOpenReader(stream, options, out reader);
    }

    internal override async ValueTask<IAsyncReader?> TryOpenReaderAsync(
        SharpCompressStream stream,
        ReaderOptions options,
        CancellationToken cancellationToken = default
    )
    {
        if (HasExtensionHint(options))
        {
            stream.Rewind();
            if (
                await isMatchAsync(stream, cancellationToken).ConfigureAwait(false)
                && await tarFactory
                    .TryOpenReaderAsync(stream, options, cancellationToken)
                    .ConfigureAwait(false)
                    is { } tarReader
            )
            {
                return tarReader;
            }
        }
        return await base.TryOpenReaderAsync(stream, options, cancellationToken)
            .ConfigureAwait(false);
    }

    // TarFactory runs before this factory and takes a .tar.bz2, unless a hint such as "bz2"
    // puts this factory first.
    private static bool HasExtensionHint(ReaderOptions options) =>
        !string.IsNullOrWhiteSpace(options.ExtensionHint);

    public IReader OpenReader(Stream stream, ReaderOptions? options) =>
        new SingleFileReader(stream, options ?? ReaderOptions.ForExternalStream, this);

    public ValueTask<IAsyncReader> OpenAsyncReader(
        Stream stream,
        ReaderOptions? options,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IAsyncReader)OpenReader(stream, options));
    }
}
