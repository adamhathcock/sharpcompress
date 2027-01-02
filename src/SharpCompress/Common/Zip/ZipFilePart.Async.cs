using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Compressors;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.IO;
using SharpCompress.Providers;

namespace SharpCompress.Common.Zip;

internal abstract partial class ZipFilePart
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal override async ValueTask<Stream?> GetCompressedStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!Header.HasData)
        {
            return Stream.Null;
        }
        var inputStream = await GetCryptoStreamAsync(CreateBaseStream(), cancellationToken)
            .ConfigureAwait(false);
        var decompressionStream = await CreateDecompressionStreamAsync(
                inputStream,
                Header.CompressionMethod,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (decompressionStream is DecompressionStream zstandard)
        {
            // Only an unbounded ZIP entry shares its input with the following descriptor.
            zstandard.StopsAfterLastFrame = Header.UsesDataDescriptor && Header.CompressedSize == 0;
        }
        if (Header.IsEncrypted)
        {
            // Not every decoder disposes its input. The AES stream needs it, because disposal checks
            // the authentication tag of an entry that was not read to its end.
            return SharpCompressStream.CreateOwning(decompressionStream, inputStream);
        }
        if (LeaveStreamOpen)
        {
            // The crypto stream already keeps the source open for the data descriptor.
            return SharpCompressStream.CreateOwning(decompressionStream);
        }
        return decompressionStream;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    protected async ValueTask<Stream> GetCryptoStreamAsync(
        Stream plainStream,
        CancellationToken cancellationToken = default
    )
    {
        var isFileEncrypted = Header.IsEncrypted;

        if (Header.CompressedSize == 0 && isFileEncrypted)
        {
            throw new NotSupportedException("Cannot encrypt file with unknown size at start.");
        }

        if (Header.CompressedSize == 0 && Header.UsesDataDescriptor)
        {
            // The size is not known yet. These methods seek to find the end of the data, and report a
            // truncated input themselves.
            plainStream = Header.CompressionMethod
                is ZipCompressionMethod.None
                    or ZipCompressionMethod.ZStandard
                ? SharpCompressStream.CreateNonDisposing(plainStream)
                : new ReadOnlySubStream(plainStream, long.MaxValue) { ThrowOnEarlyEnd = true };
        }
        else
        {
            //make sure AES doesn't close
            plainStream = new ReadOnlySubStream(plainStream, Header.CompressedSize)
            {
                ThrowOnEarlyEnd = true,
            };
        }

        if (isFileEncrypted)
        {
            switch (Header.CompressionMethod)
            {
                case ZipCompressionMethod.None:
                case ZipCompressionMethod.Shrink:
                case ZipCompressionMethod.Reduce1:
                case ZipCompressionMethod.Reduce2:
                case ZipCompressionMethod.Reduce3:
                case ZipCompressionMethod.Reduce4:
                case ZipCompressionMethod.Explode:
                case ZipCompressionMethod.Deflate:
                case ZipCompressionMethod.Deflate64:
                case ZipCompressionMethod.BZip2:
                case ZipCompressionMethod.LZMA:
                case ZipCompressionMethod.PPMd:
                case ZipCompressionMethod.ZStandard:
                case ZipCompressionMethod.Xz:
                {
                    return new PkwareTraditionalCryptoStream(
                        plainStream,
                        await Header
                            .ComposeEncryptionDataAsync(plainStream, cancellationToken)
                            .ConfigureAwait(false),
                        CryptoMode.Decrypt
                    );
                }

                case ZipCompressionMethod.WinzipAes:
                {
                    if (Header.WinzipAesEncryptionData != null)
                    {
                        return new WinzipAesCryptoStream(
                            plainStream,
                            Header.WinzipAesEncryptionData,
                            Header.CompressedSize - 10
                        );
                    }
                    return plainStream;
                }

                default:
                {
                    throw new ArchiveOperationException("Header.CompressionMethod is invalid");
                }
            }
        }
        return plainStream;
    }

    protected async ValueTask<Stream> CreateDecompressionStreamAsync(
        Stream stream,
        ZipCompressionMethod method,
        CancellationToken cancellationToken = default
    )
    {
        // Handle special cases first
        switch (method)
        {
            case ZipCompressionMethod.None:
            {
                if (Header.CompressedSize is 0)
                {
                    return new DataDescriptorStream(
                        stream,
                        Header is LocalEntryHeader { UsesZip64Sizes: true }
                    );
                }

                return stream;
            }
            case ZipCompressionMethod.WinzipAes:
            {
                return await CreateWinzipAesDecompressionStreamAsync(stream, cancellationToken)
                    .ConfigureAwait(false);
            }
            case ZipCompressionMethod.Xz when Header.IsEncrypted:
            {
                // XZ padding depends on the input position, which the decryption streams lack.
                stream = new ReadOnlySubStream(stream, long.MaxValue);
                break;
            }
        }

        var compressionType = ToCompressionType(method);
        var providers = GetProviders();
        var context = new CompressionContext
        {
            InputSize = Header.CompressedSize,
            OutputSize = Header.UncompressedSize,
            CanSeek = stream.CanSeek,
        };

        switch (method)
        {
            case ZipCompressionMethod.LZMA:
            {
                if (Header.IsEncrypted)
                {
                    throw new NotSupportedException("LZMA with pkware encryption.");
                }
                // When the uncompressed size is known to be zero, skip remaining compressed
                // bytes (required for streaming reads) and return an empty stream.
                // Bit1 (EOS marker flag) means the output size is not stored in the header
                // (the LZMA stream itself contains an end-of-stream marker instead), so we
                // only short-circuit when the size is explicitly known to be zero.
                if (
                    !FlagUtility.HasFlag(Header.Flags, HeaderFlags.Bit1)
                    && Header.UncompressedSize == 0
                )
                {
                    await stream.SkipAsync(cancellationToken).ConfigureAwait(false);
                    return Stream.Null;
                }
                var buffer = new byte[4];
                if (
                    !await stream
                        .ReadFullyAsync(buffer, 0, 4, cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    throw new IncompleteArchiveException("Unexpected end of LZMA header.");
                }
                var propsSize = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(2, 2));
                var props = new byte[propsSize];
                if (
                    !await stream
                        .ReadFullyAsync(props, 0, propsSize, cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    throw new IncompleteArchiveException("Unexpected end of LZMA header.");
                }

                // When the uncompressed size is known to be zero, skip remaining compressed
                // bytes (required for streaming reads) and return an empty stream.
                // Bit1 (EOS marker flag) means the output size is not stored in the header
                // (the LZMA stream itself contains an end-of-stream marker instead), so we
                // only short-circuit when the size is explicitly known to be zero.
                if (
                    !FlagUtility.HasFlag(Header.Flags, HeaderFlags.Bit1)
                    && Header.UncompressedSize == 0
                )
                {
                    await stream.SkipAsync(cancellationToken).ConfigureAwait(false);
                    return Stream.Null;
                }

                if (props.Length < 5)
                {
                    throw new InvalidFormatException("Invalid LZMA properties size in ZIP entry.");
                }

                context = context with
                {
                    Properties = props,
                    InputSize =
                        Header.CompressedSize > 0 ? Header.CompressedSize - 4 - props.Length : -1,
                    OutputSize = FlagUtility.HasFlag(Header.Flags, HeaderFlags.Bit1)
                        ? -1
                        : Header.UncompressedSize,
                };

                return await providers
                    .CreateDecompressStreamAsync(
                        compressionType,
                        stream,
                        context,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            case ZipCompressionMethod.PPMd:
            {
                var props = new byte[2];
                await stream.ReadFullyAsync(props, 0, 2, cancellationToken).ConfigureAwait(false);
                context = context with { Properties = props };
                return await providers
                    .CreateDecompressStreamAsync(
                        compressionType,
                        stream,
                        context,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            case ZipCompressionMethod.Explode:
            {
                context = context with { FormatOptions = Header.Flags };
                return await providers
                    .CreateDecompressStreamAsync(
                        compressionType,
                        stream,
                        context,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            default:
            {
                return await providers
                    .CreateDecompressStreamAsync(
                        compressionType,
                        stream,
                        context,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<Stream> CreateWinzipAesDecompressionStreamAsync(
        Stream stream,
        CancellationToken cancellationToken = default
    )
    {
        var data = Header.Extra.SingleOrDefault(x => x.Type == ExtraDataType.WinZipAes);
        if (data is null)
        {
            throw new InvalidFormatException("No Winzip AES extra data found.");
        }

        if (data.Length != 7)
        {
            throw new InvalidFormatException("Winzip data length is not 7.");
        }

        var compressedMethod = BinaryPrimitives.ReadUInt16LittleEndian(data.DataBytes);

        if (compressedMethod != 0x01 && compressedMethod != 0x02)
        {
            throw new InvalidFormatException(
                "Unexpected vendor version number for WinZip AES metadata"
            );
        }

        var vendorId = BinaryPrimitives.ReadUInt16LittleEndian(data.DataBytes.AsSpan(2));
        if (vendorId != 0x4541)
        {
            throw new InvalidFormatException("Unexpected vendor ID for WinZip AES metadata");
        }

        return await CreateDecompressionStreamAsync(
                stream,
                (ZipCompressionMethod)
                    BinaryPrimitives.ReadUInt16LittleEndian(data.DataBytes.AsSpan(5)),
                cancellationToken
            )
            .ConfigureAwait(false);
    }
}
