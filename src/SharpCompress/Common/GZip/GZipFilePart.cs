using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.IO;
using SharpCompress.Providers;
using SharpCompress.Providers.System;

namespace SharpCompress.Common.GZip;

internal sealed partial class GZipFilePart : FilePart
{
    private string? _name;
    private readonly Stream _stream;
    private readonly CompressionProviderRegistry _compressionProviders;
    private readonly bool _canSeekToTrailer;
    private Stream? _decompressor;

    private GZipFilePart(
        Stream stream,
        IArchiveEncoding archiveEncoding,
        CompressionProviderRegistry compressionProviders
    )
        : base(archiveEncoding)
    {
        _stream = SharpCompressStream.Create(stream);
        // A rolling buffer can seek within the probe, but its Length isn't the file length.
        while (stream is SharpCompressStream wrapper)
        {
            stream = wrapper.BaseStream();
        }
        _canSeekToTrailer = stream.CanSeek;
        // System.IO.Compression doesn't expose bytes read past the end of DEFLATE.
        // Forward-only validation needs those bytes to recover the GZip trailer.
        _compressionProviders =
            !_canSeekToTrailer
            && compressionProviders.GetProvider(CompressionType.Deflate)
                is SystemDeflateCompressionProvider
                ? CompressionProviderRegistry.Default
                : compressionProviders;
    }

    internal long EntryStartPosition { get; private set; }

    internal DateTime? DateModified { get; private set; }
    internal uint? Crc { get; private set; }
    internal uint? UncompressedSize { get; private set; }

    internal override string? FilePartName => _name;

    internal override Stream GetCompressedStream()
    {
        //GZip uses Deflate compression, at this point we need a deflate stream
        _decompressor = _compressionProviders.CreateDecompressStream(
            CompressionType.Deflate,
            _stream
        );
        ContinueAfterHeader(_decompressor);
        return _decompressor;
    }

    // A decoder from another provider doesn't tell where its data ends, so only the first member
    // can be read with it.
    private static void ContinueAfterHeader(Stream decompressor) =>
        (decompressor as DeflateStream)?._baseStream.ContinueAfterGzipHeader();

    internal Stream WrapWithChecksumValidation(Stream source, string? entryName)
    {
        if (_decompressor is DeflateStream deflateStream)
        {
            deflateStream._baseStream.ValidateGzipEntry(
                string.IsNullOrEmpty(entryName) ? "Entry" : entryName!
            );
            return source;
        }
        return new GZipChecksumValidationStream(source, _stream, entryName, Crc, UncompressedSize);
    }

    internal override Stream GetRawStream() => _stream;

    private static string DeriveFileName(Stream stream)
    {
        // Unwrap only the wrappers around the source, not streams of an outer archive
        while (stream is SharpCompressStream or SourceStream)
        {
            stream = ((IStreamStack)stream).BaseStream();
        }

        if (stream is FileStream fileStream && !string.IsNullOrEmpty(fileStream.Name))
        {
            var fileName = Path.GetFileName(fileStream.Name);
            if (fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                var stem = fileName.Substring(0, fileName.Length - 3);
                return stem is "" or "." or ".." ? "data" : stem;
            }

            // Extraction beside the source must not target the compressed file itself.
            if (fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
            {
                return Path.ChangeExtension(fileName, ".tar");
            }
            return fileName + ".out";
        }
        // Default name for non-file streams
        return "data";
    }

    private void ReadTrailer()
    {
        // Keep this sync implementation for its stack allocation on the parser hot path.
        // Read and potentially verify the GZIP trailer: CRC32 and  size mod 2^32
        Span<byte> trailer = stackalloc byte[8];
        if (!_stream.ReadFully(trailer))
        {
            throw new ZlibException("Unexpected end-of-file reading GZIP trailer.");
        }

        Crc = BinaryPrimitives.ReadUInt32LittleEndian(trailer);
        UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(trailer.Slice(4));
    }

    private void ReadAndValidateGzipHeader()
    {
        // Keep this sync implementation for stackalloc and ReadByte-based header parsing.
        // read the header on the first read
        Span<byte> header = stackalloc byte[10];
        var n = _stream.Read(header);

        // workitem 8501: handle edge case (decompress empty stream)
        if (n == 0)
        {
            return;
        }

        if (!_stream.ReadFully(header.Slice(n)))
        {
            throw new ZlibException("Not a valid GZIP stream.");
        }

        if (header[0] != 0x1F || header[1] != 0x8B || header[2] != 8)
        {
            throw new ZlibException("Bad GZIP header.");
        }

        var timet = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4));
        DateModified = GZipStream.DecodeMtime(timet);
        if ((header[3] & 0x04) == 0x04)
        {
            // read and discard extra field
            if (!_stream.ReadFully(header.Slice(0, 2)))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }

            var extraLength = header[0] + (header[1] * 256);
            var extra = new byte[extraLength];

            if (!_stream.ReadFully(extra))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            n = extraLength;
        }
        if ((header[3] & 0x08) == 0x08)
        {
            _name = ReadZeroTerminatedString(_stream);
        }
        if ((header[3] & 0x10) == 0x010)
        {
            ReadZeroTerminatedString(_stream);
        }
        if ((header[3] & 0x02) == 0x02)
        {
            Span<byte> headerCrc = stackalloc byte[2];
            if (!_stream.ReadFully(headerCrc))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header CRC.");
            }
        }
    }

    private string ReadZeroTerminatedString(Stream stream)
    {
        // Keep this sync implementation for its one-byte stack allocation.
        Span<byte> buf1 = stackalloc byte[1];
        var list = new List<byte>();
        var done = false;
        do
        {
            // workitem 7740
            var n = stream.Read(buf1);
            if (n != 1)
            {
                throw new ZlibException("Unexpected EOF reading GZIP header.");
            }
            if (buf1[0] == 0)
            {
                done = true;
            }
            else
            {
                list.Add(buf1[0]);
            }
        } while (!done);
        var buffer = list.ToArray();
        return ArchiveEncoding.Decode(buffer);
    }
}
