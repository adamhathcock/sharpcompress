using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal sealed partial class StreamingZipHeaderFactory
{
    /// <summary>
    /// Reads ZIP headers asynchronously for streams that do not support synchronous reads.
    /// </summary>
    internal IAsyncEnumerable<ZipHeader> ReadStreamHeaderAsync(Stream stream) =>
        new StreamHeaderAsyncEnumerable(this, stream);

    /// <summary>
    /// Invokes the shared async header parsing logic on the base factory.
    /// </summary>
    private ValueTask<ZipHeader?> ReadHeaderAsyncInternal(
        uint headerBytes,
        AsyncBinaryReader reader
    ) => ReadHeader(headerBytes, reader);

    /// <summary>
    /// Exposes the last parsed local entry header to the async enumerator so it can handle streaming data descriptors.
    /// </summary>
    private LocalEntryHeader? LastEntryHeader
    {
        get => _lastEntryHeader;
        set => _lastEntryHeader = value;
    }

    /// <summary>
    /// Produces an async enumerator for streaming ZIP headers.
    /// </summary>
    private sealed class StreamHeaderAsyncEnumerable : IAsyncEnumerable<ZipHeader>
    {
        private readonly StreamingZipHeaderFactory _headerFactory;
        private readonly Stream _stream;

        public StreamHeaderAsyncEnumerable(StreamingZipHeaderFactory headerFactory, Stream stream)
        {
            _headerFactory = headerFactory;
            _stream = stream;
        }

        public IAsyncEnumerator<ZipHeader> GetAsyncEnumerator(
            CancellationToken cancellationToken = default
        ) => new StreamHeaderAsyncEnumerator(_headerFactory, _stream, cancellationToken);
    }

    /// <summary>
    /// Async implementation of reading stream headers using <see cref="AsyncBinaryReader"/> to avoid sync reads.
    /// </summary>
    private sealed class StreamHeaderAsyncEnumerator : IAsyncEnumerator<ZipHeader>, IDisposable
    {
        private readonly StreamingZipHeaderFactory _headerFactory;
        private readonly SharpCompressStream _sharpCompressStream;
        private readonly AsyncBinaryReader _reader;
        private readonly CancellationToken _cancellationToken;
        private bool _completed;

        public StreamHeaderAsyncEnumerator(
            StreamingZipHeaderFactory headerFactory,
            Stream stream,
            CancellationToken cancellationToken
        )
        {
            _headerFactory = headerFactory;
            // Use Create to avoid double-wrapping if stream is already a SharpCompressStream,
            // and to preserve seekability for DataDescriptorStream which needs to seek backward
            _sharpCompressStream = SharpCompressStream.Create(stream);
            _reader = new AsyncBinaryReader(_sharpCompressStream, leaveOpen: true);
            _cancellationToken = cancellationToken;
        }

        private ZipHeader? _current;

        public ZipHeader Current =>
            _current ?? throw new ArchiveOperationException("No current header is available.");

        /// <summary>
        /// Advances to the next ZIP header in the stream, honoring streaming data descriptors where applicable.
        /// </summary>
        public async ValueTask<bool> MoveNextAsync()
        {
            if (_completed)
            {
                return false;
            }

            while (true)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                uint headerBytes;
                var lastEntryHeader = _headerFactory.LastEntryHeader;
                if (
                    lastEntryHeader != null
                    && FlagUtility.HasFlag(lastEntryHeader.Flags, HeaderFlags.UsePostDataDescriptor)
                )
                {
                    if (lastEntryHeader.Part is null)
                    {
                        continue;
                    }

                    _headerFactory.SeekPastResolvedEntry(lastEntryHeader, _sharpCompressStream);

                    var pos = _sharpCompressStream.CanSeek
                        ? (long?)_sharpCompressStream.Position
                        : null;

                    var crc = await _reader
                        .ReadUInt32Async(_cancellationToken)
                        .ConfigureAwait(false);
                    // Some writers set the descriptor flag but leave the descriptor out; the next
                    // header then follows the data directly. See IsDataDescriptorMissing.
                    if (IsDataDescriptorMissing(lastEntryHeader, crc))
                    {
                        headerBytes = crc;
                    }
                    else
                    {
                        if (crc == POST_DATA_DESCRIPTOR)
                        {
                            crc = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                        }
                        lastEntryHeader.Crc = crc;
                        lastEntryHeader.IsCrcAvailable = true;

                        ulong compressedSize;
                        ulong uncompressedSize;

                        // A ZIP64 size's low word can equal a header signature. Honor the
                        // declared width rather than mistaking that word for the next header,
                        // even if the record following the descriptor is unrecognized.
                        if (lastEntryHeader.UsesZip64Sizes)
                        {
                            compressedSize = await _reader
                                .ReadUInt64Async(_cancellationToken)
                                .ConfigureAwait(false);
                            uncompressedSize = await _reader
                                .ReadUInt64Async(_cancellationToken)
                                .ConfigureAwait(false);
                            headerBytes = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            // Without ZIP64 metadata, retain compatibility with older writers
                            // that emitted 64-bit descriptors without declaring them locally.
                            compressedSize = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                            uncompressedSize = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                            headerBytes = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);

                            // Keep the legacy probe limited to local/central headers: other
                            // record signatures can be the low word of a 64-bit size.
                            if (
                                headerBytes != ENTRY_HEADER_BYTES
                                && headerBytes != DIRECTORY_START_HEADER_BYTES
                            )
                            {
                                // Descriptor words are size data, including 0xFFFFFFFF; unlike
                                // local headers, descriptors do not contain size sentinels.
                                compressedSize = (uncompressedSize << 32) | compressedSize;
                                // headerBytes holds the low word; the high word follows on the wire.
                                var highUncompressedSize = await _reader
                                    .ReadUInt32Async(_cancellationToken)
                                    .ConfigureAwait(false);
                                uncompressedSize =
                                    headerBytes | ((ulong)highUncompressedSize << 32);
                                headerBytes = await _reader
                                    .ReadUInt32Async(_cancellationToken)
                                    .ConfigureAwait(false);
                            }
                        }

                        lastEntryHeader.CompressedSize = (long)compressedSize;
                        lastEntryHeader.UncompressedSize = (long)uncompressedSize;
                    }

                    if (pos.HasValue)
                    {
                        lastEntryHeader.DataStartPosition = pos - lastEntryHeader.CompressedSize;
                    }
                }
                else if (lastEntryHeader != null && lastEntryHeader.IsZip64)
                {
                    if (lastEntryHeader.Part is null)
                    {
                        continue;
                    }

                    var pos = _sharpCompressStream.CanSeek
                        ? (long?)_sharpCompressStream.Position
                        : null;

                    headerBytes = await _reader
                        .ReadUInt32Async(_cancellationToken)
                        .ConfigureAwait(false);

                    // A Zip64 entry that does not use a post-data descriptor stores its real CRC
                    // and sizes in the local header's Zip64 extra field, so a header signature
                    // (the next local entry, or the central directory) follows the data directly.
                    // In that case the entry's metadata is already correct and must not be
                    // overwritten with bytes read from the following header. We have only consumed
                    // the 4-byte signature, so fall through and parse this header normally. Because
                    // no seek-back is required here, this also works for non-seekable streams.
                    if (headerBytes == 0x04034b50 || headerBytes == 0x02014b50)
                    {
                        if (pos.HasValue)
                        {
                            lastEntryHeader.DataStartPosition =
                                pos - lastEntryHeader.CompressedSize;
                        }
                    }
                    else
                    {
                        // A data descriptor follows. Recover the CRC and sizes from it; the
                        // descriptor can carry either 32-bit or 64-bit sizes.
                        _ = await _reader.ReadUInt16Async(_cancellationToken).ConfigureAwait(false); // version
                        _ = await _reader.ReadUInt16Async(_cancellationToken).ConfigureAwait(false); // flags
                        _ = await _reader.ReadUInt16Async(_cancellationToken).ConfigureAwait(false); // compressionMethod
                        _ = await _reader.ReadUInt16Async(_cancellationToken).ConfigureAwait(false); // lastModifiedDate
                        _ = await _reader.ReadUInt16Async(_cancellationToken).ConfigureAwait(false); // lastModifiedTime

                        var crc = await _reader
                            .ReadUInt32Async(_cancellationToken)
                            .ConfigureAwait(false);

                        if (crc == POST_DATA_DESCRIPTOR)
                        {
                            crc = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                        }
                        lastEntryHeader.Crc = crc;
                        lastEntryHeader.IsCrcAvailable = true;

                        // The DataDescriptor can be either 64bit or 32bit
                        var compressedSize = await _reader
                            .ReadUInt32Async(_cancellationToken)
                            .ConfigureAwait(false);
                        var uncompressedSize = await _reader
                            .ReadUInt32Async(_cancellationToken)
                            .ConfigureAwait(false);

                        var test64Bit = ((long)uncompressedSize << 32) | compressedSize;
                        if (test64Bit == lastEntryHeader.CompressedSize)
                        {
                            lastEntryHeader.UncompressedSize =
                                (
                                    (long)
                                        await _reader
                                            .ReadUInt32Async(_cancellationToken)
                                            .ConfigureAwait(false) << 32
                                ) | headerBytes;
                            headerBytes = await _reader
                                .ReadUInt32Async(_cancellationToken)
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            lastEntryHeader.UncompressedSize = uncompressedSize;
                        }

                        if (pos.HasValue)
                        {
                            lastEntryHeader.DataStartPosition =
                                pos - lastEntryHeader.CompressedSize;

                            // 4 = First 4 bytes of the entry header (i.e. 50 4B 03 04)
                            _sharpCompressStream.Position = pos.Value + 4;
                        }
                    }
                }
                else
                {
                    headerBytes = await _reader
                        .ReadUInt32Async(_cancellationToken)
                        .ConfigureAwait(false);
                }

                _headerFactory.LastEntryHeader = null;
                var header = await _headerFactory
                    .ReadHeaderAsyncInternal(headerBytes, _reader)
                    .ConfigureAwait(false);
                if (header is null)
                {
                    _completed = true;
                    return false;
                }

                //entry could be zero bytes so we need to know that.
                if (header.ZipHeaderType == ZipHeaderType.LocalEntry)
                {
                    var localHeader = (LocalEntryHeader)header;
                    var directoryHeader = _headerFactory._entries?.FirstOrDefault(entry =>
                        entry.Key == localHeader.Name
                        && localHeader.CompressedSize == 0
                        && localHeader.UncompressedSize == 0
                        && localHeader.Crc == 0
                        && localHeader.IsDirectory == false
                    );

                    if (directoryHeader is not null)
                    {
                        localHeader.UncompressedSize = directoryHeader.Size;
                        localHeader.CompressedSize = directoryHeader.CompressedSize;
                        var crc = directoryHeader.Crc;
                        localHeader.Crc = crc.GetValueOrDefault();
                        localHeader.IsCrcAvailable = crc.HasValue;
                    }

                    if (_headerFactory.IsDirectoryWithoutData(localHeader))
                    {
                        header.HasData = false;
                    }
                    // If we have CompressedSize, there is data to be read
                    else if (localHeader.CompressedSize > 0)
                    {
                        header.HasData = true;
                    } // Check if zip is streaming ( Length is 0 and is declared in PostDataDescriptor )
                    else if (localHeader.Flags.HasFlag(HeaderFlags.UsePostDataDescriptor))
                    {
                        // Peek ahead to check if next data is a header or file data.
                        // Use the IStreamStack.Rewind mechanism to give back the peeked bytes.
                        var nextHeaderBytes = await _reader
                            .ReadUInt32Async(_cancellationToken)
                            .ConfigureAwait(false);
                        if (
                            !localHeader.IsDirectory
                            && localHeader.CompressionMethod == ZipCompressionMethod.None
                        )
                        {
                            // Stored entries (e.g., nested ZIP files) can begin with PK\x03\x04
                            // or other header signatures. Treat the entry as empty only when
                            // an actual zero-length signed data descriptor follows immediately.
                            header.HasData = !await IsEmptySignedDataDescriptorAsync(
                                    nextHeaderBytes,
                                    localHeader.UsesZip64Sizes,
                                    _sharpCompressStream,
                                    _cancellationToken
                                )
                                .ConfigureAwait(false);
                        }
                        else
                        {
                            _sharpCompressStream.RewindBytes(sizeof(uint));

                            // Check if next data is PostDataDescriptor, streamed file with 0 length
                            header.HasData = !IsHeader(nextHeaderBytes);
                        }
                        ThrowIfUnreadableEncryptedDirectory(localHeader, header.HasData);
                    }
                    else // We are not streaming and compressed size is 0, we have no data
                    {
                        header.HasData = false;
                    }
                }

                _current = header;
                return true;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return default;
        }

        /// <summary>
        /// Disposes the underlying reader (without closing the archive stream).
        /// </summary>
        public void Dispose()
        {
            _reader.Dispose();
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<bool> IsEmptySignedDataDescriptorAsync(
        uint signature,
        bool usesZip64Sizes,
        SharpCompressStream stream,
        CancellationToken cancellationToken
    )
    {
        if (signature != POST_DATA_DESCRIPTOR)
        {
            stream.RewindBytes(sizeof(uint));
            return false;
        }

        // CRC (4) plus compressed/uncompressed sizes (4+4, or 8+8 for ZIP64).
        var remaining = usesZip64Sizes ? 20 : 12;
        var rest = new byte[remaining];
        var bytesRead = 0;
        while (bytesRead < remaining)
        {
            var read = await stream
                .ReadAsync(rest, bytesRead, remaining - bytesRead, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }
            bytesRead += read;
        }

        stream.RewindBytes(sizeof(uint) + bytesRead);
        if (bytesRead != remaining)
        {
            return false;
        }

        for (var i = 0; i < remaining; i++)
        {
            if (rest[i] != 0)
            {
                return false;
            }
        }
        return true;
    }
}
