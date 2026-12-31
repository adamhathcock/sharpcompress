using System;
using System.IO;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Providers;

namespace SharpCompress.Common.Zip;

internal partial class SeekableZipFilePart : ZipFilePart
{
    private const int LocalHeaderAllowance = 512;
    private const int MinInputBufferSize = 4096;
    private const int MaxInputBufferSize = 1 << 16;

    private bool _isLocalHeaderLoaded;
    private readonly SeekableZipHeaderFactory _headerFactory;
    private readonly DirectoryEntryHeader _directoryEntryHeader;
    private readonly Func<int, Stream>? _openIndependentInput;

    /// <param name="openIndependentInput">
    /// Opens a stream over the archive with its own position and a buffer of the given size.
    /// Null if all entries must share <paramref name="stream"/>.
    /// </param>
    internal SeekableZipFilePart(
        SeekableZipHeaderFactory headerFactory,
        DirectoryEntryHeader header,
        Stream stream,
        CompressionProviderRegistry compressionProviders,
        Func<int, Stream>? openIndependentInput
    )
        : base(header, stream, compressionProviders)
    {
        _headerFactory = headerFactory;
        _directoryEntryHeader = header;
        _openIndependentInput = openIndependentInput;
    }

    // Header is replaced by the local header once the entry is opened.
    internal DirectoryEntryHeader DirectoryEntryHeader => _directoryEntryHeader;

    internal bool HasDeferredSizes => _directoryEntryHeader.UsesDataDescriptor;

    internal bool HasIndependentInput => _openIndependentInput is not null;

    protected override Stream CreateBaseStream()
    {
        BaseStream.Position = Header.DataStartPosition.NotNull();

        return BaseStream;
    }

    // One read gets the local header and all data of a small entry.
    private int GetInputBufferSize()
    {
        var dataSize = Math.Min(_directoryEntryHeader.CompressedSize, MaxInputBufferSize);
        return (int)
            Math.Min(
                Math.Max(dataSize + LocalHeaderAllowance, MinInputBufferSize),
                MaxInputBufferSize
            );
    }
}
