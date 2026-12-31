using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pure.DI;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Factories;
using SharpCompress.Writers;

namespace SharpCompress.Services;

[GenerateInterface(asInternal: true)]
internal sealed class WriterService(IFactoryCatalog catalog) : IWriterService
{
    public IWriter OpenWriter(
        string filePath,
        ArchiveType archiveType,
        IWriterOptions writerOptions
    )
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenWriter(new FileInfo(filePath), archiveType, writerOptions);
    }

    public IWriter OpenWriter(
        FileInfo fileInfo,
        ArchiveType archiveType,
        IWriterOptions writerOptions
    )
    {
        fileInfo.NotNull(nameof(fileInfo));
        var factory = GetFactory(archiveType);
        var options = writerOptions.WithLeaveStreamOpen(false);
        return ArchiveFile.Transfer(ArchiveFile.OpenWrite(fileInfo, options), stream =>
            factory.OpenWriter(stream, options)
        );
    }

    public async ValueTask<IAsyncWriter> OpenAsyncWriter(
        string filePath,
        ArchiveType archiveType,
        IWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return await OpenAsyncWriter(
                new FileInfo(filePath),
                archiveType,
                writerOptions,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    public async ValueTask<IAsyncWriter> OpenAsyncWriter(
        FileInfo fileInfo,
        ArchiveType archiveType,
        IWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        fileInfo.NotNull(nameof(fileInfo));
        cancellationToken.ThrowIfCancellationRequested();
        var factory = GetFactory(archiveType);
        var options = writerOptions.WithLeaveStreamOpen(false);
        return await ArchiveFile
            .TransferAsync(
                ArchiveFile.OpenWrite(fileInfo, options, asynchronous: true),
                (stream, ct) => factory.OpenAsyncWriter(stream, options, ct),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    public IWriter OpenWriter(Stream stream, ArchiveType archiveType, IWriterOptions writerOptions)
    {
        stream.RequireWritable();

        return GetFactory(archiveType).OpenWriter(stream, writerOptions);
    }

    private IWriterFactory GetFactory(ArchiveType archiveType)
    {
        return catalog
            .Factories.OfType<IWriterFactory>()
            .FirstOrDefault(item => item.KnownArchiveType == archiveType)
            ?? throw new NotSupportedException(
                "Archive Type does not have a Writer: " + archiveType
            );
    }

    /// <summary>
    /// Opens a Writer asynchronously.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="archiveType">The archive type.</param>
    /// <param name="writerOptions">Writer options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A <see cref="ValueTask{TResult}"/> containing the async writer.</returns>
    public async ValueTask<IAsyncWriter> OpenAsyncWriter(
        Stream stream,
        ArchiveType archiveType,
        IWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        stream.RequireWritable();

        return await GetFactory(archiveType)
            .OpenAsyncWriter(stream, writerOptions, cancellationToken)
            .ConfigureAwait(false);
    }
}
