using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace SharpCompress.Archives.SevenZip;

public partial class SevenZipArchive : AbstractArchive<SevenZipArchiveEntry, SevenZipVolume>
{
    private const int FolderInputBufferSize = 4096;
    private const long MaxFolderWindowBytes = 512L << 20;
    private ArchiveDatabase? _database;

    /// <summary>
    /// Constructor with a SourceStream able to handle FileInfo and Streams.
    /// </summary>
    /// <param name="sourceStream"></param>
    private SevenZipArchive(SourceStream sourceStream)
        : base(ArchiveType.SevenZip, sourceStream) { }

    protected override IEnumerable<SevenZipVolume> LoadVolumes(SourceStream sourceStream)
    {
        sourceStream.NotNull("SourceStream is null").LoadAllParts(); //request all streams
        return new SevenZipVolume(sourceStream, ReaderOptions, 0).AsEnumerable(); //simple single volume or split, multivolume not supported
    }

    internal SevenZipArchive()
        : base(ArchiveType.SevenZip) { }

    protected override IEnumerable<SevenZipArchiveEntry> LoadEntries(
        IEnumerable<SevenZipVolume> volumes
    )
    {
        foreach (var volume in volumes)
        {
            LoadFactory(volume.Stream);
            if (_database is null)
            {
                yield break;
            }
            foreach (var entry in CreateEntries(volume.Stream, _database))
            {
                yield return entry;
            }
        }
    }

    private IEnumerable<SevenZipArchiveEntry> CreateEntries(Stream stream, ArchiveDatabase database)
    {
        CFolder? previousFolder = null;
        var seenEmptyFile = false;
        for (var i = 0; i < database._files.Length; i++)
        {
            var part = new SevenZipFilePart(
                stream,
                database,
                i,
                ReaderOptions.ArchiveEncoding,
                ReaderOptions.EnableParallelism,
                ReaderOptions.CheckCrc
            );
            var entry = new SevenZipArchiveEntry(this, part, ReaderOptions);
            if (!entry.IsDirectory)
            {
                if (part.Folder is { } folder)
                {
                    // Stream-bearing entries are already in folder order.
                    entry.IsSolid = previousFolder == folder;
                    previousFolder = folder;
                }
                else
                {
                    // Keep the old null-folder grouping for files without streams.
                    entry.IsSolid = seenEmptyFile;
                    seenEmptyFile = true;
                }
            }

            yield return entry;
        }
    }

    public override void Dispose()
    {
        _database?.DisposeCachedFolderStream();
        base.Dispose();
    }

    private void LoadFactory(Stream stream)
    {
        if (_database is null)
        {
            stream.Position = 0;
            var reader = new ArchiveReader(
                maxEntries: ReaderOptions.MaxSevenZipEntries,
                maxDecodedMetadataBytes: ReaderOptions.MaxSevenZipDecodedMetadataBytes
            );
            reader.Open(stream, lookForHeader: ReaderOptions.LookForHeader);
            _database = reader.ReadDatabase(new PasswordProvider(ReaderOptions.Password));
            _database.MaxParallelFolderBytes = ReaderOptions.MaxSevenZipParallelFolderBytes;
        }
    }

#if !LEGACY_DOTNET
    /// <summary>
    /// Gets one reader for each folder, in archive order. The readers can be used at the same
    /// time, up to <paramref name="workerCount"/> of them. Returns null if the archive is not one
    /// file or has fewer than two folders.
    /// </summary>
    internal List<Func<SevenZipReader>>? GetFolderReaders(
        IEnumerable<SevenZipArchiveEntry> entries,
        int maxThreads,
        out int workerCount
    )
    {
        workerCount = 0;
        if (!RandomAccessStream.TryGetFile(Volumes.Single().Stream, out var file))
        {
            return null;
        }

        // Entries without data have no folder. They need no decoder and can share one reader.
        var folders = entries
            .Where(entry => !entry.IsDirectory)
            .GroupBy(entry => entry.FilePart.Folder)
            .ToList();
        if (folders.Count(folder => folder.Key is not null) < 2)
        {
            return null;
        }

        // Each decoder keeps a window of up to the folder size. Limit the total, even if the
        // largest folders are open at the same time.
        var windowLimit = Math.Max(DictionarySizeLimits.Lzma, DictionarySizeLimits.Lzma2);
        var windowBytes = 0L;
        var workersInLimit = folders
            .Select(folder => Math.Min(GetSize(folder.Key), windowLimit))
            .OrderDescending()
            .TakeWhile(size => (windowBytes += size) <= MaxFolderWindowBytes)
            .Count();
        workerCount = Math.Clamp(workersInLimit, 1, maxThreads);

        var handle = file.SafeFileHandle;
        var length = file.Length;
        var totalSize = Math.Max(1d, folders.Sum(folder => (double)GetSize(folder.Key)));
        return folders
            .Select(folder =>
                (Func<SevenZipReader>)(
                    () =>
                        new SevenZipReader(
                            this,
                            folder.ToList(),
                            new RandomAccessStream(handle, 0, length, FolderInputBufferSize),
                            // LZMA2 blocks of a large folder can use a share of the threads.
                            (int)Math.Max(1, maxThreads * (GetSize(folder.Key) / totalSize))
                        )
                )
            )
            .ToList();

        static long GetSize(CFolder? folder) => folder?.GetUnpackSize() ?? 0;
    }
#endif

    protected override IReader CreateReaderForSolidExtraction() =>
        new SevenZipReader(ReaderOptions, this);

    public override bool IsSolid =>
        Entries
            .Where(x => !x.IsDirectory)
            .GroupBy(x => x.FilePart.Folder)
            .Any(folder => folder.Skip(1).Any());

    public override bool IsEncrypted => Entries.Any(x => x.IsEncrypted);

    public override long TotalSize =>
        _database?._packSizes.Aggregate(0L, (total, packSize) => total + packSize) ?? 0;

    internal sealed class SevenZipReader : AbstractReader<SevenZipEntry, SevenZipVolume>
    {
        private readonly SevenZipArchive _archive;
        private SevenZipEntry? _currentEntry;
        private Stream? _currentFolderStream;
        private CFolder? _currentFolder;

        /// <summary>
        /// Enables internal diagnostics for tests.
        /// When disabled (default), diagnostics properties return null to avoid exposing internal state.
        /// </summary>
        internal bool DiagnosticsEnabled { get; set; }

        /// <summary>
        /// Current folder instance used to decide whether the solid folder stream should be reused.
        /// Only available when <see cref="DiagnosticsEnabled"/> is true.
        /// </summary>
        internal object? DiagnosticsCurrentFolder => DiagnosticsEnabled ? _currentFolder : null;

        /// <summary>
        /// Current shared folder stream instance.
        /// Only available when <see cref="DiagnosticsEnabled"/> is true.
        /// </summary>
        internal Stream? DiagnosticsCurrentFolderStream =>
            DiagnosticsEnabled ? _currentFolderStream : null;

        // Set for a reader of one folder, which must not use the state that readers share.
        private readonly IReadOnlyList<SevenZipEntry>? _folderEntries;
        private readonly Stream? _folderInput;
        private readonly int _maxThreads;

        internal SevenZipReader(ReaderOptions readerOptions, SevenZipArchive archive)
            : base(readerOptions, ArchiveType.SevenZip, false)
        {
            _archive = archive;
            _maxThreads = Lzma2ParallelDecoder.GetThreads(readerOptions.EnableParallelism);
        }

        internal SevenZipReader(
            SevenZipArchive archive,
            IReadOnlyList<SevenZipEntry> folderEntries,
            Stream folderInput,
            int maxThreads
        )
            : base(archive.ReaderOptions, ArchiveType.SevenZip, false)
        {
            _archive = archive;
            _folderEntries = folderEntries;
            _folderInput = folderInput;
            _maxThreads = maxThreads;
        }

        public override SevenZipVolume Volume => _archive.Volumes.Single();

        protected override IEnumerable<SevenZipEntry> GetEntries(Stream stream)
        {
            if (_folderEntries is not null)
            {
                foreach (var entry in _folderEntries)
                {
                    _currentEntry = entry;
                    yield return entry;
                }
                yield break;
            }

            var entries = _archive.Entries.ToList();
            stream.Position = 0;
            foreach (var dir in entries.Where(x => x.IsDirectory))
            {
                _currentEntry = dir;
                yield return dir;
            }
            // For solid archives (entries in the same folder share a compressed stream),
            // we must iterate entries sequentially and maintain the folder stream state
            // across entries in the same folder to avoid recreating the decompression
            // stream for each file, which breaks contiguous streaming.
            foreach (var entry in entries.Where(x => !x.IsDirectory))
            {
                _currentEntry = entry;
                yield return entry;
            }
        }

        protected override EntryStream GetEntryStream()
        {
            var entry = _currentEntry.NotNull("currentEntry is not null");
            if (entry.IsDirectory)
            {
                return CreateEntryStream(Stream.Null);
            }

            var folder = entry.FilePart.Folder;

            // If folder is null (empty stream entry), return empty stream
            if (folder is null)
            {
                return CreateEntryStream(Stream.Null);
            }

            // Check if we're starting a new folder - dispose old folder stream if needed
            if (folder != _currentFolder)
            {
                _currentFolderStream?.Dispose();
                _currentFolderStream = null;
                _currentFolder = folder;
            }

            // Create the folder stream once per folder
            if (_currentFolderStream is null)
            {
                _currentFolderStream = _archive._database!.GetFolderStream(
                    _folderInput ?? _archive.Volumes.Single().Stream,
                    folder!,
                    _archive._database.PasswordProvider,
                    _maxThreads
                );
            }

            return CreateFolderEntryStream(_currentFolderStream, entry);
        }

        protected override async ValueTask<EntryStream> GetEntryStreamAsync(
            CancellationToken cancellationToken = default
        )
        {
            var entry = _currentEntry.NotNull("currentEntry is not null");
            if (entry.IsDirectory)
            {
                return CreateEntryStream(Stream.Null);
            }

            var folder = entry.FilePart.Folder;

            // If folder is null (empty stream entry), return empty stream
            if (folder is null)
            {
                return CreateEntryStream(Stream.Null);
            }

            // Check if we're starting a new folder - dispose old folder stream if needed
            if (folder != _currentFolder)
            {
                if (_currentFolderStream is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    _currentFolderStream?.Dispose();
                }
                _currentFolderStream = null;
                _currentFolder = folder;
            }

            // Create the folder stream once per folder. LZMA, PPMd and BZip2 read their first
            // input bytes here, so this uses the async decoders.
            if (_currentFolderStream is null)
            {
                _currentFolderStream = await _archive
                    ._database!.GetFolderStreamAsync(
                        _folderInput ?? _archive.Volumes.Single().Stream,
                        folder,
                        _archive._database.PasswordProvider,
                        cancellationToken,
                        _maxThreads
                    )
                    .ConfigureAwait(false);
            }

            return CreateFolderEntryStream(_currentFolderStream, entry);
        }

        // Entry boundaries do not end a solid folder's decoder. Its buffered input must
        // remain intact until the reader advances to another folder or is disposed.
        private EntryStream CreateFolderEntryStream(Stream folderStream, SevenZipEntry entry) =>
            new(
                this,
                entry.FilePart.WrapWithCrcCheck(
                    new ReadOnlySubStream(folderStream, entry.Size, leaveOpen: true)
                    {
                        ThrowOnEarlyEnd = true,
                    }
                ),
                rewindDecoderOnDispose: false
            );

        public override void Dispose()
        {
            var stream = _currentFolderStream;
            _currentFolderStream = null;
            _currentFolder = null;
            try
            {
                stream?.Dispose();
            }
            finally
            {
                _folderInput?.Dispose();
                base.Dispose();
            }
        }

        public override async ValueTask DisposeAsync()
        {
            var stream = _currentFolderStream;
            _currentFolderStream = null;
            _currentFolder = null;
            try
            {
                if (stream is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    stream?.Dispose();
                }
            }
            finally
            {
                _folderInput?.Dispose();
                await base.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// WORKAROUND: Forces async operations to use synchronous equivalents.
    /// This is necessary because the LZMA decoder has bugs in its async implementation
    /// that cause state corruption (IndexOutOfRangeException, DataErrorException).
    ///
    /// The proper fix would be to repair the LZMA decoder's async methods
    /// (LzmaStream.ReadAsync, Decoder.CodeAsync, OutWindow async operations),
    /// but that requires deep changes to the decoder state machine.
    /// </summary>
    private sealed class SyncOnlyStream : Stream
    {
        private readonly Stream _baseStream;

        public SyncOnlyStream(Stream baseStream) => _baseStream = baseStream;

        private byte[]? _singleByte;

        public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

        public override bool CanRead => _baseStream.CanRead;
        public override bool CanSeek => _baseStream.CanSeek;
        public override bool CanWrite => _baseStream.CanWrite;
        public override long Length => _baseStream.Length;
        public override long Position
        {
            get => _baseStream.Position;
            set => _baseStream.Position = value;
        }

        public override void Flush() => _baseStream.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            _baseStream.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) =>
            _baseStream.Seek(offset, origin);

        public override void SetLength(long value) => _baseStream.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) =>
            _baseStream.Write(buffer, offset, count);

        // Force async operations to use sync equivalents to avoid LZMA decoder bugs
        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_baseStream.Read(buffer, offset, count));
        }

        public override Task WriteAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            _baseStream.Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _baseStream.Flush();
            return Task.CompletedTask;
        }

#if !LEGACY_DOTNET
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<int>(_baseStream.Read(buffer.Span));
        }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            _baseStream.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
#endif

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _baseStream.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private class PasswordProvider : IPasswordProvider
    {
        private readonly string? _password;

        public PasswordProvider(string? password) => _password = password;

        public string? CryptoGetTextPassword() => _password;
    }
}
