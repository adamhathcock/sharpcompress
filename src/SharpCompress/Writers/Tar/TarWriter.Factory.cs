#if NET8_0_OR_GREATER
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Writers.Tar;

public partial class TarWriter : IWriterOpenable<TarWriterOptions>
{
    public static IWriter OpenWriter(string filePath, TarWriterOptions writerOptions)
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenWriter(new FileInfo(filePath), writerOptions);
    }

    public static IWriter OpenWriter(FileInfo fileInfo, TarWriterOptions writerOptions)
    {
        fileInfo.NotNull(nameof(fileInfo));
        return ArchiveFile.Transfer(
            ArchiveFile.OpenWrite(fileInfo, writerOptions),
            stream => new TarWriter(stream, writerOptions with { LeaveStreamOpen = false })
        );
    }

    public static IWriter OpenWriter(Stream stream, TarWriterOptions writerOptions)
    {
        stream.RequireWritable();
        return new TarWriter(stream, writerOptions);
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        string filePath,
        TarWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenAsyncWriter(new FileInfo(filePath), writerOptions, cancellationToken);
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        Stream stream,
        TarWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IAsyncWriter)OpenWriter(stream, writerOptions));
    }

    public static ValueTask<IAsyncWriter> OpenAsyncWriter(
        FileInfo fileInfo,
        TarWriterOptions writerOptions,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        fileInfo.NotNull(nameof(fileInfo));
        return new(
            ArchiveFile.Transfer(
                ArchiveFile.OpenWrite(fileInfo, writerOptions, asynchronous: true),
                stream => new TarWriter(stream, writerOptions with { LeaveStreamOpen = false })
            )
        );
    }
}
#endif
