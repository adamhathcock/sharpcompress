using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal sealed partial class StreamingZipHeaderFactory : ZipHeaderFactory
{
    private IEnumerable<ZipEntry>? _entries;

    internal StreamingZipHeaderFactory(
        string? password,
        IArchiveEncoding archiveEncoding,
        IEnumerable<ZipEntry>? entries,
        bool enableParallelism = false
    )
        : base(StreamingMode.Streaming, password, archiveEncoding)
    {
        _entries = entries;
        _deriveKeysAhead = enableParallelism && Environment.ProcessorCount > 1;
        _lookaheadDepth = _deriveKeysAhead ? Environment.ProcessorCount * 2 : 1;
    }

    internal IEnumerable<ZipHeader> ReadStreamHeader(Stream stream)
    {
        // Use Create to avoid double-wrapping if stream is already a SharpCompressStream,
        // and to preserve seekability for DataDescriptorStream which needs to seek backward
        var sharpCompressStream = SharpCompressStream.Create(stream);
        var reader = new BinaryReader(
            sharpCompressStream,
            System.Text.Encoding.Default,
            leaveOpen: true
        );

        try
        {
            while (true)
            {
                uint headerBytes = 0;
                if (
                    _lastEntryHeader != null
                    && FlagUtility.HasFlag(
                        _lastEntryHeader.Flags,
                        HeaderFlags.UsePostDataDescriptor
                    )
                )
                {
                    if (_lastEntryHeader.Part is null)
                    {
                        continue;
                    }

                    SeekPastResolvedEntry(_lastEntryHeader, sharpCompressStream);

                    var pos = sharpCompressStream.CanSeek
                        ? (long?)sharpCompressStream.Position
                        : null;

                    var crc = reader.ReadUInt32();
                    // Some writers set the descriptor flag but leave the descriptor out; the next
                    // header then follows the data directly. See IsDataDescriptorMissing.
                    if (IsDataDescriptorMissing(_lastEntryHeader, crc))
                    {
                        headerBytes = crc;
                    }
                    else
                    {
                        if (crc == POST_DATA_DESCRIPTOR)
                        {
                            crc = reader.ReadUInt32();
                        }
                        _lastEntryHeader.Crc = crc;
                        _lastEntryHeader.IsCrcAvailable = true;

                        ulong compSize;
                        ulong uncompSize;

                        // A ZIP64 size's low word can equal a header signature. Honor the
                        // declared width rather than mistaking that word for the next header,
                        // even if the record following the descriptor is unrecognized.
                        if (_lastEntryHeader.UsesZip64Sizes)
                        {
                            compSize = reader.ReadUInt64();
                            uncompSize = reader.ReadUInt64();
                            headerBytes = reader.ReadUInt32();
                        }
                        else
                        {
                            // Without ZIP64 metadata, retain compatibility with older writers
                            // that emitted 64-bit descriptors without declaring them locally.
                            compSize = reader.ReadUInt32();
                            uncompSize = reader.ReadUInt32();
                            headerBytes = reader.ReadUInt32();

                            // Keep the legacy probe limited to local/central headers: other
                            // record signatures can be the low word of a 64-bit size.
                            if (
                                headerBytes != ENTRY_HEADER_BYTES
                                && headerBytes != DIRECTORY_START_HEADER_BYTES
                            )
                            {
                                // Descriptor words are size data, including 0xFFFFFFFF; unlike
                                // local headers, descriptors do not contain size sentinels.
                                compSize = (uncompSize << 32) | compSize;
                                // headerBytes holds the low word; the high word follows on the wire.
                                uncompSize = headerBytes | ((ulong)reader.ReadUInt32() << 32);
                                headerBytes = reader.ReadUInt32();
                            }
                        }

                        _lastEntryHeader.CompressedSize = (long)compSize;
                        _lastEntryHeader.UncompressedSize = (long)uncompSize;
                    }

                    if (pos.HasValue)
                    {
                        _lastEntryHeader.DataStartPosition = pos - _lastEntryHeader.CompressedSize;
                    }
                }
                else if (_lastEntryHeader != null && _lastEntryHeader.IsZip64)
                {
                    if (_lastEntryHeader.Part is null)
                    {
                        continue;
                    }

                    var pos = sharpCompressStream.CanSeek
                        ? (long?)sharpCompressStream.Position
                        : null;

                    headerBytes = reader.ReadUInt32();

                    // A Zip64 entry that does not use a post-data descriptor stores its real CRC
                    // and sizes in the local header's Zip64 extra field, so a header signature
                    // (the next local entry, or the central directory) follows the data directly.
                    // In that case the entry's metadata is already correct and must not be
                    // overwritten with bytes read from the following header. We have only consumed
                    // the 4-byte signature, so fall through and parse this header normally.
                    if (headerBytes == 0x04034b50 || headerBytes == 0x02014b50)
                    {
                        if (pos.HasValue)
                        {
                            _lastEntryHeader.DataStartPosition =
                                pos - _lastEntryHeader.CompressedSize;
                        }
                    }
                    else
                    {
                        // A data descriptor follows. Recover the CRC and sizes from it; the
                        // descriptor can carry either 32-bit or 64-bit sizes.
                        _ = reader.ReadUInt16(); // version
                        _ = reader.ReadUInt16(); // flags
                        _ = reader.ReadUInt16(); // compressionMethod
                        _ = reader.ReadUInt16(); // lastModifiedDate
                        _ = reader.ReadUInt16(); // lastModifiedTime

                        var crc = reader.ReadUInt32();

                        if (crc == POST_DATA_DESCRIPTOR)
                        {
                            crc = reader.ReadUInt32();
                        }
                        _lastEntryHeader.Crc = crc;
                        _lastEntryHeader.IsCrcAvailable = true;

                        // The DataDescriptor can be either 64bit or 32bit
                        var compressedSize = reader.ReadUInt32();
                        var uncompressedSize = reader.ReadUInt32();

                        var test64Bit = ((long)uncompressedSize << 32) | compressedSize;
                        if (test64Bit == _lastEntryHeader.CompressedSize)
                        {
                            _lastEntryHeader.UncompressedSize =
                                ((long)reader.ReadUInt32() << 32) | headerBytes;
                            headerBytes = reader.ReadUInt32();
                        }
                        else
                        {
                            _lastEntryHeader.UncompressedSize = uncompressedSize;
                        }

                        if (pos.HasValue)
                        {
                            _lastEntryHeader.DataStartPosition =
                                pos - _lastEntryHeader.CompressedSize;

                            // 4 = First 4 bytes of the entry header (i.e. 50 4B 03 04)
                            sharpCompressStream.Position = pos.Value + 4;
                        }
                    }
                }
                else
                {
                    try
                    {
                        headerBytes = reader.ReadUInt32();
                    }
                    catch (EndOfStreamException ex)
                    {
                        throw new InvalidFormatException(
                            "Unexpected end of stream while reading ZIP archive",
                            ex
                        );
                    }
                }

                _lastEntryHeader = null;
                var header = ReadHeader(headerBytes, reader);
                if (header is null)
                {
                    yield break;
                }

                //entry could be zero bytes so we need to know that.
                if (header.ZipHeaderType == ZipHeaderType.LocalEntry)
                {
                    var localHeader = (LocalEntryHeader)header;
                    var dirHeader = _entries?.FirstOrDefault(entry =>
                        entry.Key == localHeader.Name
                        && localHeader.CompressedSize == 0
                        && localHeader.UncompressedSize == 0
                        && localHeader.Crc == 0
                        && localHeader.IsDirectory == false
                    );

                    if (dirHeader is not null)
                    {
                        localHeader.UncompressedSize = dirHeader.Size;
                        localHeader.CompressedSize = dirHeader.CompressedSize;
                        var crc = dirHeader.Crc;
                        localHeader.Crc = crc.GetValueOrDefault();
                        localHeader.IsCrcAvailable = crc.HasValue;
                    }

                    if (IsDirectoryWithoutData(localHeader))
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
                        var nextHeaderBytes = reader.ReadUInt32();
                        if (
                            !localHeader.IsDirectory
                            && localHeader.CompressionMethod == ZipCompressionMethod.None
                        )
                        {
                            // Stored entries (e.g., nested ZIP files) can begin with PK\x03\x04
                            // or other header signatures. Treat the entry as empty only when
                            // an actual zero-length signed data descriptor follows immediately.
                            header.HasData = !IsEmptySignedDataDescriptor(
                                nextHeaderBytes,
                                localHeader.UsesZip64Sizes,
                                sharpCompressStream
                            );
                        }
                        else
                        {
                            sharpCompressStream.RewindBytes(sizeof(uint));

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
                yield return header;
            }
        }
        finally
        {
            reader.Dispose();
        }
    }

    /// <summary>
    /// Bandizip sets the data descriptor flag on ZipCrypto entries, the Info-ZIP convention for
    /// using the DOS time as the password verifier, but writes the CRC and sizes in the local header
    /// and no descriptor after the data. When the entry's end came from a known compressed size, a
    /// local or central directory header signature right after the data means the descriptor is
    /// missing. A descriptor without its optional signature starts with the CRC, so a CRC equal to
    /// that signature is still read as a descriptor.
    /// </summary>
    private static bool IsDataDescriptorMissing(LocalEntryHeader entryHeader, uint nextBytes) =>
        entryHeader.CompressedSize > 0
        && (nextBytes == ENTRY_HEADER_BYTES || nextBytes == DIRECTORY_START_HEADER_BYTES)
        && nextBytes != entryHeader.Crc;

    private bool IsDirectoryWithoutData(LocalEntryHeader localHeader) =>
        IsResolvedDirectory(localHeader)
        // Stored directories have no compressed payload. An unsigned descriptor starts
        // with a zero CRC, which the generic header peek would otherwise mistake for data.
        || (
            localHeader.IsDirectory
            && localHeader.CompressionMethod == ZipCompressionMethod.None
            && localHeader.CompressedSize == 0
            && !localHeader.Flags.HasFlag(HeaderFlags.Encrypted)
        );
}
