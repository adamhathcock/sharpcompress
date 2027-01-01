using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Factories;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Archives.Zip;

public partial class ZipArchive
#if NET8_0_OR_GREATER
    : IWritableArchiveOpenable<ZipWriterOptions>,
        IMultiArchiveOpenable<
            IWritableArchive<ZipWriterOptions>,
            IWritableAsyncArchive<ZipWriterOptions>
        >
#endif
{
    public static IWritableArchive<ZipWriterOptions> OpenArchive(
        string filePath,
        ReaderOptions? readerOptions = null
    )
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenArchive(new FileInfo(filePath), readerOptions);
    }

    public static IWritableArchive<ZipWriterOptions> OpenArchive(
        FileInfo fileInfo,
        ReaderOptions? readerOptions = null
    )
    {
        fileInfo.NotNull(nameof(fileInfo));
        return new ZipArchive(
            new SourceStream(
                fileInfo,
                i => ZipArchiveVolumeFactory.GetFilePart(i, fileInfo),
                readerOptions ?? ReaderOptions.ForFilePath
            )
        );
    }

    public static IWritableArchive<ZipWriterOptions> OpenArchive(
        IReadOnlyList<FileInfo> fileInfos,
        ReaderOptions? readerOptions = null
    )
    {
        fileInfos.NotNull(nameof(fileInfos));
        var files = fileInfos;
        return new ZipArchive(
            new SourceStream(
                files[0],
                i => i < files.Count ? files[i] : null,
                readerOptions ?? ReaderOptions.ForFilePath
            )
        );
    }

    public static IWritableArchive<ZipWriterOptions> OpenArchive(
        IReadOnlyList<Stream> streams,
        ReaderOptions? readerOptions = null
    )
    {
        var strms = streams.RequireReadable().RequireSeekable().ToList();
        return new ZipArchive(
            new SourceStream(
                strms[0],
                i => i < strms.Count ? strms[i] : null,
                readerOptions ?? ReaderOptions.ForExternalStream
            )
        );
    }

    public static IWritableArchive<ZipWriterOptions> OpenArchive(
        Stream stream,
        ReaderOptions? readerOptions = null
    )
    {
        stream.RequireReadable();
        stream.RequireSeekable();

        return new ZipArchive(
            new SourceStream(stream, i => null, readerOptions ?? ReaderOptions.ForExternalStream)
        );
    }

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> OpenAsyncArchive(
        string filePath,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IWritableAsyncArchive<ZipWriterOptions>)OpenArchive(filePath, readerOptions));
    }

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> OpenAsyncArchive(
        Stream stream,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IWritableAsyncArchive<ZipWriterOptions>)OpenArchive(stream, readerOptions));
    }

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> OpenAsyncArchive(
        FileInfo fileInfo,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IWritableAsyncArchive<ZipWriterOptions>)OpenArchive(fileInfo, readerOptions));
    }

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> OpenAsyncArchive(
        IReadOnlyList<Stream> streams,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IWritableAsyncArchive<ZipWriterOptions>)OpenArchive(streams, readerOptions));
    }

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> OpenAsyncArchive(
        IReadOnlyList<FileInfo> fileInfos,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IWritableAsyncArchive<ZipWriterOptions>)OpenArchive(fileInfos, readerOptions));
    }

    public static bool IsZipFile(string filePath, string? password = null) =>
        IsZipFile(new FileInfo(filePath), password);

    public static bool IsZipFile(FileInfo fileInfo, string? password = null)
    {
        if (!fileInfo.Exists)
        {
            return false;
        }
        using Stream stream = fileInfo.OpenRead();
        return IsZipFile(stream, password);
    }

    /// <summary>
    /// Checks for a zip archive the way <see cref="ArchiveFactory"/> does: a local header at the
    /// current position, or, when the stream is seekable, a central directory (which also covers
    /// archives with data in front of them, unless that data identifies another archive).
    /// </summary>
    public static bool IsZipFile(Stream stream, string? password = null) =>
        IsZipMulti(stream, password);

    internal static bool HasLocalHeader(Stream stream, string? password = null)
    {
        var headerFactory = new StreamingZipHeaderFactory(password, new ArchiveEncoding(), null);
        try
        {
            var header = headerFactory
                .ReadStreamHeader(stream)
                .FirstOrDefault(x => x.ZipHeaderType != ZipHeaderType.Split);
            if (header is null)
            {
                return false;
            }
            return IsDefined(header.ZipHeaderType);
        }
        catch (CryptographicException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsZipMulti(Stream stream, string? password = null) =>
        Probe(stream, new ReaderOptions { Password = password });

    /// <inheritdoc cref="IsZipFile(Stream, string?)"/>
    public static ValueTask<bool> IsZipFileAsync(
        Stream stream,
        string? password = null,
        CancellationToken cancellationToken = default
    ) => IsZipMultiAsync(stream, password, cancellationToken);

    public static IWritableArchive<ZipWriterOptions> CreateArchive() => new ZipArchive();

    public static ValueTask<IWritableAsyncArchive<ZipWriterOptions>> CreateAsyncArchive() =>
        new(new ZipArchive());

    public static ValueTask<bool> IsZipMultiAsync(
        Stream stream,
        string? password = null,
        CancellationToken cancellationToken = default
    ) => ProbeAsync(stream, new ReaderOptions { Password = password }, cancellationToken);

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal static async ValueTask<bool> ProbeAsync(
        Stream stream,
        ReaderOptions options,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = stream.CanSeek ? stream.Position : -1;
        var headerFactory = new StreamingZipHeaderFactory(
            options.Password,
            new ArchiveEncoding(),
            null
        );
        try
        {
            await foreach (
                var header in headerFactory
                    .ReadStreamHeaderAsync(stream)
                    .WithCancellation(cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                if (header.ZipHeaderType != ZipHeaderType.Split)
                {
                    return IsDefined(header.ZipHeaderType);
                }
            }
            if (start < 0)
            {
                return false;
            }

            var directory = new SeekableZipHeaderFactory(options.Password, new ArchiveEncoding());
            ZipHeader? first = null;
            await foreach (
                var header in directory
                    .ReadSeekableHeaderAsync(stream)
                    .WithCancellation(cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                first = header;
                break;
            }
            if (first?.ZipHeaderType != ZipHeaderType.DirectoryEntry)
            {
                return false;
            }

            // A stored ZIP near the end of another archive also has a valid central
            // directory. Only reconsider the format when we had to shift its offsets.
            if (directory.PrefixLength > start)
            {
                var directoryPosition = stream.Position;
                foreach (var factory in Factory.BuiltInFactories)
                {
                    if (factory is ZipFactory)
                    {
                        continue;
                    }
                    stream.Position = start;
                    // LookForHeader may have found a signature inside the ZIP itself.
                    if (
                        await factory
                            .IsArchiveAsync(stream, options, cancellationToken)
                            .ConfigureAwait(false)
                        && stream.Position <= directory.PrefixLength
                    )
                    {
                        return false;
                    }
                }
                stream.Position = directoryPosition;
            }
            return true;
        }
        catch (CryptographicException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDefined(ZipHeaderType value)
    {
#if LEGACY_DOTNET
        return Enum.IsDefined(typeof(ZipHeaderType), value);
#else
        return Enum.IsDefined(value);
#endif
    }
}
