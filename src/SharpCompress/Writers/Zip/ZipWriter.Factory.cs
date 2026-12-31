#if NET8_0_OR_GREATER
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Writers.Zip;

public partial class ZipWriter : IWriterOpenable<ZipWriterOptions>
{
    public static IWriter OpenWriter(string filePath, ZipWriterOptions writerOptions)
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenWriter(new FileInfo(filePath), writerOptions);
    }

    public static IWriter OpenWriter(FileInfo fileInfo, ZipWriterOptions writerOptions)
    {
        fileInfo.NotNull(nameof(fileInfo));
        return ArchiveFile.Transfer(
            ArchiveFile.OpenWrite(fileInfo, writerOptions),
            stream => new ZipWriter(stream, writerOptions with { LeaveStreamOpen = false })
        );
    }

    public static IWriter OpenWriter(Stream stream, ZipWriterOptions writerOptions)
    {
        stream.RequireWritable();
        return new ZipWriter(stream, writerOptions);
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        string filePath,
        ZipWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenAsyncWriter(new FileInfo(filePath), writerOptions, cancellationToken);
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        Stream stream,
        ZipWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IAsyncWriter)OpenWriter(stream, writerOptions));
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        FileInfo fileInfo,
        ZipWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        fileInfo.NotNull(nameof(fileInfo));
        return new(
            ArchiveFile.Transfer(
                ArchiveFile.OpenWrite(fileInfo, writerOptions, asynchronous: true),
                stream => new ZipWriter(stream, writerOptions with { LeaveStreamOpen = false })
            )
        );
    }
}
#endif
