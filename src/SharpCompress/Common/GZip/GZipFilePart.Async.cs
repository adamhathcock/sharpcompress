using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Providers;

namespace SharpCompress.Common.GZip;

internal sealed partial class GZipFilePart
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal static async ValueTask<GZipFilePart> CreateAsync(
        Stream stream,
        IArchiveEncoding archiveEncoding,
        CompressionProviderRegistry compressionProviders,
        CancellationToken cancellationToken = default
    )
    {
        var part = new GZipFilePart(stream, archiveEncoding, compressionProviders);

        await part.ReadAndValidateGzipHeaderAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(part._name))
        {
            part._name = CompressedFileName.Derive(stream, "gz");
        }
        if (part._canSeekToTrailer)
        {
            var position = stream.Position;
            stream.Position = stream.Length - 8;
            await part.ReadTrailerAsync(cancellationToken).ConfigureAwait(false);
            stream.Position = position;
            part.EntryStartPosition = position;
        }
        else
        {
            // For non-seekable streams, we can't read the trailer or track position.
            // Set to 0 since the stream will be read sequentially from its current position.
            part.EntryStartPosition = 0;
        }
        return part;
    }

    private async ValueTask ReadTrailerAsync(CancellationToken cancellationToken = default)
    {
        // Read and potentially verify the GZIP trailer: CRC32 and  size mod 2^32
        var trailer = new byte[8];
        if (!await _stream.ReadFullyAsync(trailer, cancellationToken).ConfigureAwait(false))
        {
            throw new ZlibException("Unexpected end-of-file reading GZIP trailer.");
        }

        Crc = BinaryPrimitives.ReadUInt32LittleEndian(trailer);
        UncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(trailer.AsSpan().Slice(4));
    }

    private async ValueTask ReadAndValidateGzipHeaderAsync(
        CancellationToken cancellationToken = default
    )
    {
        // read the header on the first read
        var header = new byte[10];
        var n = await _stream.ReadAsync(header, 0, 10, cancellationToken).ConfigureAwait(false);

        // workitem 8501: handle edge case (decompress empty stream)
        if (n == 0)
        {
            return;
        }

        if (
            !await _stream
                .ReadFullyAsync(header, n, header.Length - n, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            throw new ZlibException("Not a valid GZIP stream.");
        }

        if (header[0] != 0x1F || header[1] != 0x8B || header[2] != 8)
        {
            throw new ZlibException("Bad GZIP header.");
        }

        var timet = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan().Slice(4));
        DateModified = GZipStream.DecodeMtime(timet);
        if ((header[3] & 0x04) == 0x04)
        {
            // read and discard extra field
            var lengthField = new byte[2];
            if (!await _stream.ReadFullyAsync(lengthField, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }

            var extraLength = lengthField[0] + (lengthField[1] * 256);
            var extra = new byte[extraLength];

            if (!await _stream.ReadFullyAsync(extra, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
        }
        if ((header[3] & 0x08) == 0x08)
        {
            _name = await ReadZeroTerminatedStringAsync(_stream, cancellationToken)
                .ConfigureAwait(false);
        }
        if ((header[3] & 0x10) == 0x010)
        {
            await ReadZeroTerminatedStringAsync(_stream, cancellationToken).ConfigureAwait(false);
        }
        if ((header[3] & 0x02) == 0x02)
        {
            var headerCrc = new byte[2];
            if (!await _stream.ReadFullyAsync(headerCrc, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header CRC.");
            }
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<string> ReadZeroTerminatedStringAsync(
        Stream stream,
        CancellationToken cancellationToken = default
    )
    {
        const int chunkSize = 256;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        MemoryStream? prefix = null;
        var length = 0;
        try
        {
            while (true)
            {
                if (length == chunkSize)
                {
                    // Keep the rental bounded even for unusually long names and comments.
                    prefix ??= new MemoryStream();
                    await prefix
                        .WriteAsync(buffer, 0, length, cancellationToken)
                        .ConfigureAwait(false);
                    length = 0;
                }
                // A rolling probe can report CanSeek without supporting arbitrary rewinds.
                var count = _canSeekToTrailer ? chunkSize - length : 1;
                var n = await stream
                    .ReadAsync(buffer, length, count, cancellationToken)
                    .ConfigureAwait(false);
                if (n == 0)
                {
                    throw new ZlibException("Unexpected EOF reading GZIP header.");
                }
                var zero = buffer.AsSpan(length, n).IndexOf((byte)0);
                if (zero >= 0)
                {
                    var extra = n - zero - 1;
                    if (extra > 0)
                    {
                        stream.Position -= extra;
                    }
                    length += zero;
                    var data = buffer;
                    if (prefix is not null)
                    {
                        await prefix
                            .WriteAsync(buffer, 0, length, cancellationToken)
                            .ConfigureAwait(false);
                        data = prefix.GetBuffer();
                        length = (int)prefix.Length;
                    }
                    // A custom decoder can retain the array. Never expose a rental to it.
                    return ArchiveEncoding.CustomDecoder is null
                        ? ArchiveEncoding.GetEncoding().GetString(data, 0, length)
                        : ArchiveEncoding.Decode(data.AsSpan(0, length).ToArray());
                }
                length += n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            prefix?.Dispose();
        }
    }

    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        // GZip uses Deflate compression
        _decompressor = await _compressionProviders
            .CreateDecompressStreamAsync(CompressionType.Deflate, _stream, cancellationToken)
            .ConfigureAwait(false);
        ContinueAfterHeader(_decompressor);
        return _decompressor;
    }
}
