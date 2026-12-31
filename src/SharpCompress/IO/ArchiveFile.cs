using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Readers;
using SharpCompress.Writers;

namespace SharpCompress;

internal static class ArchiveFile
{
    internal static IReader OpenReader(
        string path,
        ReaderOptions? options,
        Func<Stream, ReaderOptions, IReader> create
    ) => OpenReader(new FileInfo(path), options, create);

    internal static IReader OpenReader(
        FileInfo file,
        ReaderOptions? options,
        Func<Stream, ReaderOptions, IReader> create
    )
    {
        options ??= ReaderOptions.ForFilePath;
        if (options.LeaveStreamOpen)
        {
            options = options with { LeaveStreamOpen = false };
        }
        return Transfer(OpenRead(file, options), stream => create(stream, options));
    }

    internal static ReaderOptions ForAsyncRead(ReaderOptions? options)
    {
        options ??= ReaderOptions.ForFilePath;
        var file = options.FileOpenOptions;
        return options with
        {
            FileOpenOptions = file with { Options = file.Options | FileOptions.Asynchronous },
        };
    }

    internal static FileStream OpenRead(
        string path,
        ReaderOptions? options = null,
        bool asynchronous = false
    ) => OpenRead(new FileInfo(path), options, asynchronous);

    internal static FileStream OpenRead(
        FileInfo file,
        ReaderOptions? options = null,
        bool asynchronous = false
    )
    {
        file.NotNull(nameof(file));
        var settings = options?.FileOpenOptions ?? FileOpenOptions.ForReading;
        var flags = settings.Options;
        if (
            settings.Mode != FileMode.Open
            || settings.Access is not (FileAccess.Read or FileAccess.ReadWrite)
            || (flags & FileOptions.DeleteOnClose) != 0
        )
        {
            throw new ArgumentException(
                "Archive inputs must open an existing readable file without deleting it.",
                nameof(options)
            );
        }
        return new FileStream(
            file.FullName,
            FileMode.Open,
            settings.Access,
            settings.Share,
            settings.BufferSize,
            asynchronous ? flags | FileOptions.Asynchronous : flags
        );
    }

    internal static FileStream OpenWrite(
        string path,
        IWriterOptions? options = null,
        bool asynchronous = false
    ) => OpenWrite(new FileInfo(path), options, asynchronous);

    internal static FileStream OpenWrite(
        FileInfo file,
        IWriterOptions? options = null,
        bool asynchronous = false
    ) =>
        OpenOutput(
            file.FullName,
            options?.GetFileOpenOptions() ?? FileOpenOptions.ForWriting,
            null,
            asynchronous
        );

    internal static FileStream OpenExtraction(
        string path,
        ExtractionOptions options,
        FileMode mode,
        bool asynchronous = false
    ) => OpenExtraction(new FileInfo(path), options, mode, asynchronous);

    internal static FileStream OpenExtraction(
        FileInfo file,
        ExtractionOptions options,
        FileMode mode,
        bool asynchronous = false
    ) => OpenOutput(file.FullName, options.FileOpenOptions, mode, asynchronous);

    private static FileStream OpenOutput(
        string path,
        FileOpenOptions settings,
        FileMode? extractionMode,
        bool asynchronous
    )
    {
        var mode = extractionMode ?? settings.Mode;
        if (
            mode is not (FileMode.Create or FileMode.CreateNew or FileMode.Truncate)
            || settings.Access is not (FileAccess.Write or FileAccess.ReadWrite)
        )
        {
            throw new ArgumentException(
                "Archive outputs require write access and Create, CreateNew or Truncate.",
                nameof(settings)
            );
        }
        var flags = settings.Options;
        if (asynchronous)
        {
            flags |= FileOptions.Asynchronous;
        }
        return new FileStream(
            path,
            mode,
            settings.Access,
            settings.Share,
            settings.BufferSize,
            flags
        );
    }

    // Ownership passes to the reader or writer only after construction succeeds.
    internal static T Transfer<T>(Stream stream, Func<Stream, T> create)
    {
        try
        {
            return create(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static async ValueTask<T> TransferAsync<T>(
        Stream stream,
        Func<Stream, CancellationToken, ValueTask<T>> create,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await create(stream, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await using var scope = stream.DisposeAsyncScope().ConfigureAwait(false);
            throw;
        }
    }
}
