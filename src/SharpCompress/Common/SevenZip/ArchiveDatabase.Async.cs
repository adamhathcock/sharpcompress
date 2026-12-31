using System;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.IO;

namespace SharpCompress.Common.SevenZip;

internal sealed partial class ArchiveDatabase
{
    internal async ValueTask<Stream> GetFolderStreamAsync(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        CancellationToken cancellationToken,
        bool enableParallelism = false,
        OutWindow? reusableWindow = null
    )
    {
#if !LEGACY_DOTNET
        if (
            enableParallelism
            && await TryDecodeFolderInParallelAsync(stream, folder, cancellationToken)
                .ConfigureAwait(false)
                is { } parallelStream
        )
        {
            return parallelStream;
        }
#endif

        var folderStartPackPos = GetFolderStreamPos(folder, 0);
        return await DecoderStreamHelper
            .CreateDecoderStreamAsync(
                stream,
                folderStartPackPos,
                _packSizes,
                folder,
                pw,
                cancellationToken,
                packSizeIndex: folder._firstPackStreamId,
                reusableWindow: reusableWindow
            )
            .ConfigureAwait(false);
    }

#if !LEGACY_DOTNET
    /// <summary>
    /// Attempts to decode <paramref name="folder"/> entirely up front using
    /// <see cref="Lzma2ParallelDecoder"/>, writing the result to a temp file and returning a
    /// stream over it. Returns null whenever the folder's shape, the host stream, or the current
    /// hardware make parallel decoding inapplicable or not worthwhile -- callers must fall back to
    /// sequential decoding.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<Stream?> TryDecodeFolderInParallelAsync(
        Stream stream,
        CFolder folder,
        CancellationToken cancellationToken
    )
    {
        // Matches 7-Zip's own behavior: with a single available core there is nothing to gain
        // from splitting work across threads, so skip straight to the sequential path.
        if (Environment.ProcessorCount <= 1)
        {
            return null;
        }

        if (!folder.IsPlainLzma2)
        {
            return null;
        }

        // packStart is an offset in the logical byte sequence of this stream, so positional I/O
        // needs that sequence to be exactly one file.
        if (!RandomAccessStream.TryGetFile(stream, out var inputFile))
        {
            return null;
        }

        var packStart = GetFolderStreamPos(folder, 0);
        var packSize = _packSizes[folder._firstPackStreamId];
        var unpackSize = folder.GetUnpackSize();

        var blocks = await Lzma2ParallelDecoder
            .TryScanBlocksAsync(stream, packStart, packSize, unpackSize, cancellationToken)
            .ConfigureAwait(false);
        if (blocks is null || blocks.Count <= 1)
        {
            return null;
        }

        var tempFile = new FileStream(
            Path.GetTempFileName(),
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            4096,
            FileOptions.DeleteOnClose
        );

        try
        {
            tempFile.SetLength(unpackSize);
            await Lzma2ParallelDecoder
                .DecodeBlocksParallelAsync(
                    inputFile.SafeFileHandle,
                    folder._coders[0]._props.NotNull(),
                    packStart,
                    blocks,
                    tempFile.SafeFileHandle,
                    Math.Min(Environment.ProcessorCount, Lzma2ParallelDecoder.MaxThreads),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await tempFile.DisposeAsync().ConfigureAwait(false);
            // History limits are checked during decoding. Keep the same format error as
            // sequential extraction when every failed worker reports a format error.
            if (
                exception is AggregateException aggregate
                && aggregate.InnerExceptions.Count > 0
                && aggregate.InnerExceptions.All(error => error is InvalidFormatException)
            )
            {
                ExceptionDispatchInfo.Capture(aggregate.InnerExceptions[0]).Throw();
            }
            throw;
        }

        tempFile.Position = 0;
        return tempFile;
    }
#endif

    /// <summary>
    /// Async counterpart of the caching <c>GetFolderStream</c> overload. Reuses a cached decoder
    /// stream for the folder when possible instead of recreating and re-decoding from the start.
    /// </summary>
    internal async ValueTask<ReadOnlySubStream> GetFolderStreamAsync(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        long skipSize,
        long entrySize,
        CancellationToken cancellationToken,
        bool enableParallelism = false
    )
    {
        if (
            _cachedFolder == folder
            && _cachedFolderStream is { } cached
            && _cachedEntryStream is { IsFullyRead: true }
            && skipSize >= _cachedFolderStreamPosition
        )
        {
            _cachedEntryStream = null; // SkipAsync can fail or be canceled
            var delta = skipSize - _cachedFolderStreamPosition;
            if (delta > 0)
            {
                await cached.SkipAsync(delta, cancellationToken).ConfigureAwait(false);
            }
            return CacheEntryStream(cached, skipSize, entrySize);
        }

        // A different folder or a backwards read needs a new decoder stream.
        var previous = _cachedFolderStream as LzmaStream;
        await DisposeCachedFolderStreamAsync().ConfigureAwait(false);
        var newStream = await GetFolderStreamAsync(
                stream,
                folder,
                pw,
                cancellationToken,
                enableParallelism,
                previous?.ReusableLzma2Window
            )
            .ConfigureAwait(false);
        if (skipSize > 0)
        {
            await newStream.SkipAsync(skipSize, cancellationToken).ConfigureAwait(false);
        }

        _cachedFolder = folder;
        _cachedFolderStream = newStream;
        return CacheEntryStream(newStream, skipSize, entrySize);
    }

    internal async ValueTask DisposeCachedFolderStreamAsync()
    {
        var stream = _cachedFolderStream;
        _cachedFolderStream = null;
        _cachedFolder = null;
        _cachedFolderStreamPosition = 0;
        _cachedEntryStream = null;
        if (stream is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
#pragma warning disable VSTHRD103 // Fallback for streams that do not support async disposal.
            stream?.Dispose();
#pragma warning restore VSTHRD103
        }
    }
}
