using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.Compressors.LZMA.Utilities;

namespace SharpCompress.Common.SevenZip;

internal sealed partial class ArchiveDatabase
{
    internal async ValueTask<Stream> GetFolderStreamAsync(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        CancellationToken cancellationToken,
        OutWindow? reusableWindow = null
    )
    {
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

    /// <summary>
    /// Async counterpart of the caching <c>GetFolderStream</c> overload. Reuses a cached decoder
    /// stream for the folder when possible instead of recreating and re-decoding from the start.
    /// </summary>
    internal async ValueTask<Stream> GetFolderStreamAsync(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        long skipSize,
        long entrySize,
        CancellationToken cancellationToken
    )
    {
        if (
            _cachedFolder == folder
            && _cachedFolderStream is { } cached
            && skipSize >= _cachedFolderStreamPosition
        )
        {
            var delta = skipSize - _cachedFolderStreamPosition;
            if (delta > 0)
            {
                await cached.SkipAsync(delta, cancellationToken).ConfigureAwait(false);
            }
            // Assume the caller will fully consume this entry before opening another one.
            _cachedFolderStreamPosition = skipSize + entrySize;
            return cached;
        }

        // A different folder or a backwards read needs a new decoder stream.
        var previous = _cachedFolderStream as LzmaStream;
        await DisposeCachedFolderStreamAsync().ConfigureAwait(false);
        var newStream = await GetFolderStreamAsync(
                stream,
                folder,
                pw,
                cancellationToken,
                previous?.ReusableLzma2Window
            )
            .ConfigureAwait(false);
        if (skipSize > 0)
        {
            await newStream.SkipAsync(skipSize, cancellationToken).ConfigureAwait(false);
        }

        _cachedFolder = folder;
        _cachedFolderStream = newStream;
        _cachedFolderStreamPosition = skipSize + entrySize;
        return newStream;
    }

    internal async ValueTask DisposeCachedFolderStreamAsync()
    {
        var stream = _cachedFolderStream;
        _cachedFolderStream = null;
        _cachedFolder = null;
        _cachedFolderStreamPosition = 0;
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
