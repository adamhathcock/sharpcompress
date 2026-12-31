using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Readers.Ace;

public partial class AceReader
#if NET8_0_OR_GREATER
    : IReaderOpenable
#endif
{
    /// <summary>
    /// Opens an AceReader for non-seeking usage with a single volume.
    /// </summary>
    /// <param name="stream">The stream containing the ACE archive.</param>
    /// <param name="readerOptions">Reader options.</param>
    /// <returns>An AceReader instance.</returns>
    public static IReader OpenReader(Stream stream, ReaderOptions? readerOptions = null)
    {
        stream.RequireReadable();
        return new SingleVolumeAceReader(stream, readerOptions ?? ReaderOptions.ForExternalStream);
    }

    /// <summary>
    /// Opens an AceReader for Non-seeking usage with multiple volumes
    /// </summary>
    /// <param name="streams"></param>
    /// <param name="options"></param>
    /// <returns></returns>
    public static IReader OpenReader(IEnumerable<Stream> streams, ReaderOptions? options = null)
    {
        var streamArray = streams.RequireReadable();
        return new MultiVolumeAceReader(streamArray, options ?? ReaderOptions.ForExternalStream);
    }

    public static ValueTask<IAsyncReader> OpenAsyncReader(
        string filePath,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        filePath.NotNullOrEmpty(nameof(filePath));
        return OpenAsyncReader(new FileInfo(filePath), readerOptions, cancellationToken);
    }

    public static ValueTask<IAsyncReader> OpenAsyncReader(
        Stream stream,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IAsyncReader)OpenReader(stream, readerOptions));
    }

    public static IAsyncReader OpenAsyncReader(
        IEnumerable<Stream> streams,
        ReaderOptions? options = null
    )
    {
        var streamArray = streams.RequireReadable();
        return new MultiVolumeAceReader(streamArray, options ?? ReaderOptions.ForExternalStream);
    }

    public static ValueTask<IAsyncReader> OpenAsyncReader(
        FileInfo fileInfo,
        ReaderOptions? readerOptions = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new((IAsyncReader)OpenReader(fileInfo, ArchiveFile.ForAsyncRead(readerOptions)));
    }

    public static IReader OpenReader(string filePath, ReaderOptions? readerOptions = null)
    {
        filePath.NotNullOrEmpty(nameof(filePath));
        return ArchiveFile.OpenReader(filePath, readerOptions, OpenReader);
    }

    public static IReader OpenReader(FileInfo fileInfo, ReaderOptions? readerOptions = null)
    {
        fileInfo.NotNull(nameof(fileInfo));
        return ArchiveFile.OpenReader(fileInfo, readerOptions, OpenReader);
    }
}
