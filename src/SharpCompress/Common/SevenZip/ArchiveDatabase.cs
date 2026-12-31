using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.LZ;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.IO;

namespace SharpCompress.Common.SevenZip;

internal partial class ArchiveDatabase
{
    internal byte _majorVersion;
    internal byte _minorVersion;
    internal long _startPositionAfterHeader;
    internal long _dataStartPosition;

    internal List<long> _packSizes = new();
    internal List<uint?> _packCrCs = new();
    internal List<CFolder> _folders = new();
    internal List<int> _numUnpackStreamsVector = null!;
    internal CFileItem[] _files = [];

    internal List<long> _packStreamStartPositions = new();
    internal List<int> _folderStartFileIndex = new();
    internal List<int> _fileIndexToFolderIndexMap = new();

    internal IPasswordProvider PasswordProvider { get; }
    internal long MaxParallelFolderBytes { get; set; }

    public ArchiveDatabase(IPasswordProvider passwordProvider) =>
        PasswordProvider = passwordProvider;

    internal void Clear()
    {
        _packSizes.Clear();
        _packCrCs.Clear();
        _folders.Clear();
        _numUnpackStreamsVector = null!;
        _files = [];

        _packStreamStartPositions.Clear();
        _folderStartFileIndex.Clear();
        _fileIndexToFolderIndexMap.Clear();
    }

    internal bool IsEmpty() =>
        _packSizes.Count == 0
        && _packCrCs.Count == 0
        && _folders.Count == 0
        && _numUnpackStreamsVector.Count == 0
        && _files.Length == 0;

    private void FillStartPos()
    {
        _packStreamStartPositions.Clear();

        long startPos = 0;
        for (var i = 0; i < _packSizes.Count; i++)
        {
            _packStreamStartPositions.Add(startPos);
            startPos += _packSizes[i];
        }
    }

    private void FillFolderStartFileIndex()
    {
        _folderStartFileIndex.Clear();
        _fileIndexToFolderIndexMap.Clear();

        if (_fileIndexToFolderIndexMap.Capacity < _files.Length)
        {
            _fileIndexToFolderIndexMap.Capacity = _files.Length;
        }
        var folderIndex = 0;
        var indexInFolder = 0;
        long offset = 0;
        for (var i = 0; i < _files.Length; i++)
        {
            ref var file = ref _files[i];
            // Substream sizes are bounded by the folder's unpack size during parsing.
            // Cache their prefix sum here so each entry open takes constant lookup time.
            file.OffsetInFolder = offset;

            var emptyStream = !file.HasStream;

            if (emptyStream && indexInFolder == 0)
            {
                _fileIndexToFolderIndexMap.Add(-1);
                continue;
            }

            if (indexInFolder == 0)
            {
                // v3.13 incorrectly worked with empty folders
                // v4.07: Loop for skipping empty folders
                for (; ; )
                {
                    if (folderIndex >= _folders.Count)
                    {
                        throw new ArchiveOperationException();
                    }

                    _folderStartFileIndex.Add(i); // check it

                    if (_numUnpackStreamsVector![folderIndex] != 0)
                    {
                        break;
                    }

                    folderIndex++;
                }
            }

            _fileIndexToFolderIndexMap.Add(folderIndex);

            if (emptyStream)
            {
                continue;
            }

            offset += file.Size;
            indexInFolder++;

            if (indexInFolder >= _numUnpackStreamsVector![folderIndex])
            {
                folderIndex++;
                indexInFolder = 0;
                offset = 0;
            }
        }
    }

    public void Fill()
    {
        FillStartPos();
        FillFolderStartFileIndex();
    }

    internal long GetFolderStreamPos(CFolder folder, int indexInFolder)
    {
        var index = folder._firstPackStreamId + indexInFolder;
        return _dataStartPosition + _packStreamStartPositions[index];
    }

    internal Stream GetFolderStream(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        int maxThreads = 1,
        OutWindow? reusableWindow = null
    )
    {
#if !LEGACY_DOTNET
        // Opportunistically decode the whole folder concurrently when it's a single, unchained,
        // unencrypted LZMA2 stream backed by a real (seekable, positional-I/O-capable) file -- the
        // only shape where independent per-block decoding is possible and worth the temp-file
        // round-trip. Opt-in only (via ReaderOptions.EnableParallelism): any other shape
        // (multi-coder chains, BCJ/delta filters, encryption, a non-file stream, a single-core
        // machine, or too few independent restart points to make parallelizing worthwhile) safely
        // falls back to the existing sequential decode below.
        if (
            maxThreads > 1
            && TryDecodeFolderInParallel(stream, folder, maxThreads) is { } parallelStream
        )
        {
            return parallelStream;
        }
#endif

        var folderStartPackPos = GetFolderStreamPos(folder, 0);
        return DecoderStreamHelper.CreateDecoderStream(
            stream,
            folderStartPackPos,
            _packSizes,
            folder,
            pw,
            packSizeIndex: folder._firstPackStreamId,
            reusableWindow: reusableWindow
        );
    }

    // Cache used to avoid re-decoding a solid folder from scratch for every file it contains.
    // Without this, extracting N files from the same solid folder decodes O(N^2) bytes since each
    // file's stream was previously created fresh from the folder start and skipped forward.
    private CFolder? _cachedFolder;
    private Stream? _cachedFolderStream;
    private long _cachedFolderStreamPosition;
    private ReadOnlySubStream? _cachedEntryStream;

    /// <summary>
    /// Returns a stream over the <paramref name="entrySize"/> bytes at <paramref name="skipSize"/>
    /// in the decompressed contents of <paramref name="folder"/>. Reuses a cached decoder stream for
    /// the folder when possible instead of recreating and re-decoding from the start. That needs the
    /// previous entry to be read to its end, otherwise the position of the decoder is not known.
    /// </summary>
    internal ReadOnlySubStream GetFolderStream(
        Stream stream,
        CFolder folder,
        IPasswordProvider pw,
        long skipSize,
        long entrySize,
        int maxThreads = 1
    )
    {
        if (
            _cachedFolder == folder
            && _cachedFolderStream is { } cached
            && _cachedEntryStream is { IsFullyRead: true }
            && skipSize >= _cachedFolderStreamPosition
        )
        {
            _cachedEntryStream = null; // Skip can fail
            var delta = skipSize - _cachedFolderStreamPosition;
            if (delta > 0)
            {
                cached.Skip(delta);
            }
            return CacheEntryStream(cached, skipSize, entrySize);
        }

        // A different folder or a backwards read needs a new decoder stream.
        var previous = _cachedFolderStream as LzmaStream;
        DisposeCachedFolderStream();
        var newStream = GetFolderStream(
            stream,
            folder,
            pw,
            maxThreads,
            previous?.ReusableLzma2Window
        );
        if (skipSize > 0)
        {
            newStream.Skip(skipSize);
        }

        _cachedFolder = folder;
        _cachedFolderStream = newStream;
        return CacheEntryStream(newStream, skipSize, entrySize);
    }

    private ReadOnlySubStream CacheEntryStream(Stream folderStream, long skipSize, long entrySize)
    {
        _cachedFolderStreamPosition = skipSize + entrySize;
        // A folder decoder that stops early (Copy, BZip2, Deflate, zstd, PPMd) must not make
        // the entry look complete: OpenEntryStream checks the CRC only if CheckCrc is on.
        var entryStream = new ReadOnlySubStream(folderStream, entrySize, leaveOpen: true)
        {
            ThrowOnEarlyEnd = true,
        };
        _cachedEntryStream = entryStream;
        return entryStream;
    }

    internal void DisposeCachedFolderStream()
    {
        _cachedFolderStream?.Dispose();
        _cachedFolderStream = null;
        _cachedFolder = null;
        _cachedFolderStreamPosition = 0;
        _cachedEntryStream = null;
    }
}
