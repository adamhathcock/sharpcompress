using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.SevenZip;

internal class SevenZipFilePart : FilePart
{
    private CompressionType? _type;
    private readonly Stream _stream;
    private readonly ArchiveDatabase _database;
    private readonly bool _enableParallelism;
    private readonly bool _checkCrc;

    internal SevenZipFilePart(
        Stream stream,
        ArchiveDatabase database,
        int index,
        IArchiveEncoding archiveEncoding,
        bool enableParallelism = false,
        bool checkCrc = true
    )
        : base(archiveEncoding)
    {
        _stream = stream;
        _database = database;
        _enableParallelism = enableParallelism;
        _checkCrc = checkCrc;
        Index = index;
        if (Header.HasStream)
        {
            Folder = database._folders[database._fileIndexToFolderIndexMap[index]];
        }
    }

    internal ref CFileItem Header => ref _database._files[Index];
    internal CFolder? Folder { get; }

    internal override string FilePartName => Header.Name;

    internal override Stream? GetRawStream() => null;

    internal override Stream GetCompressedStream()
    {
        if (!Header.HasStream)
        {
            return Stream.Null;
        }

        var firstFileIndex = _database._folderStartFileIndex[_database._folders.IndexOf(Folder!)];
        var skipCount = Index - firstFileIndex;
        long skipSize = 0;
        for (var i = 0; i < skipCount; i++)
        {
            skipSize += _database._files[firstFileIndex + i].Size;
        }

        return WrapWithCrcCheck(
            _database.GetFolderStream(
                _stream,
                Folder!,
                _database.PasswordProvider,
                skipSize,
                Header.Size,
                _enableParallelism
            )
        );
    }

    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!Header.HasStream)
        {
            return Stream.Null;
        }

        var firstFileIndex = _database._folderStartFileIndex[_database._folders.IndexOf(Folder!)];
        var skipCount = Index - firstFileIndex;
        long skipSize = 0;
        for (var i = 0; i < skipCount; i++)
        {
            skipSize += _database._files[firstFileIndex + i].Size;
        }

        return WrapWithCrcCheck(
            await _database
                .GetFolderStreamAsync(
                    _stream,
                    Folder!,
                    _database.PasswordProvider,
                    skipSize,
                    Header.Size,
                    cancellationToken
                )
                .ConfigureAwait(false)
        );
    }

    /// <summary>
    /// True when this entry's stream checks the stored CRC itself
    /// (<c>ReaderOptions.CheckSevenZipCrc</c>). Extraction then doesn't check it again.
    /// </summary>
    internal bool ChecksCrc => _checkCrc && Header.HasStream && Header.Crc.HasValue;

    /// <summary>
    /// Wraps the decoded data of a stream-bearing entry so that the stored CRC is checked when
    /// the entry is read to its end.
    /// </summary>
    internal Stream WrapWithCrcCheck(Stream entryStream) =>
        ChecksCrc
            ? new SevenZipCrcStream(
                entryStream,
                Header.Crc!.Value,
                Header.Size,
                Header.Name,
                IsEncrypted
            )
            : entryStream;

    public CompressionType CompressionType
    {
        get
        {
            _type ??= GetCompression();
            return _type.Value;
        }
    }

    private const uint K_COPY = 0x0;
    private const uint K_LZMA2 = 0x21;
    private const uint K_LZMA = 0x030101;
    private const uint K_PPMD = 0x030401;
    private const uint K_DEFLATE = 0x040108;
    private const uint K_DEFLATE64 = 0x040109;
    private const uint K_B_ZIP2 = 0x040202;
    private const uint K_ZSTD = 0x4F71101;

    private CompressionType GetCompression()
    {
        // Directories and empty files have no coder.
        if (!Header.HasStream)
        {
            return CompressionType.None;
        }

        // 7zAES is a filter in front of the codec (7-Zip writes it as coder 0), so it says
        // nothing about the compression; report the first real coder instead.
        var coders = Folder.NotNull()._coders;
        // Predicate-based LINQ boxes List's enumerator on older supported runtimes.
        for (var i = 0; i < coders.Count; i++)
        {
            var methodId = coders[i]._methodId._id;
            if (methodId == CMethodId.K_AES_ID)
            {
                continue;
            }
            return methodId switch
            {
                K_COPY => CompressionType.None,
                K_LZMA or K_LZMA2 => CompressionType.LZMA,
                K_PPMD => CompressionType.PPMd,
                K_DEFLATE => CompressionType.Deflate,
                K_DEFLATE64 => CompressionType.Deflate64,
                K_B_ZIP2 => CompressionType.BZip2,
                K_ZSTD => CompressionType.ZStandard,
                _ => CompressionType.Unknown,
            };
        }
        throw new InvalidFormatException();
    }

    internal bool IsEncrypted => !Header.IsDir && Folder?.IsEncrypted() == true;
}
