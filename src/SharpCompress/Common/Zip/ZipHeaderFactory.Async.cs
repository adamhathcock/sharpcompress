using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using SharpCompress;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal partial class ZipHeaderFactory
{
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    protected async ValueTask<ZipHeader?> ReadHeader(
        uint headerBytes,
        AsyncBinaryReader reader,
        bool zip64 = false
    )
    {
        switch (headerBytes)
        {
            case ENTRY_HEADER_BYTES:
            {
                var entryHeader = await ReadLocalHeader(reader).ConfigureAwait(false);
                await LoadHeaderAsync(entryHeader, reader.BaseStream).ConfigureAwait(false);

                _lastEntryHeader = entryHeader;
                return entryHeader;
            }
            case DIRECTORY_START_HEADER_BYTES:
            {
                var entry = new DirectoryEntryHeader(_archiveEncoding);
                await entry.Read(reader).ConfigureAwait(false);
                return entry;
            }
            case POST_DATA_DESCRIPTOR:
            {
                if (
                    _lastEntryHeader != null
                    && FlagUtility.HasFlag(
                        _lastEntryHeader.NotNull().Flags,
                        HeaderFlags.UsePostDataDescriptor
                    )
                )
                {
                    _lastEntryHeader.Crc = await reader.ReadUInt32Async().ConfigureAwait(false);
                    _lastEntryHeader.IsCrcAvailable = true;
                    _lastEntryHeader.CompressedSize = zip64
                        ? (long)await reader.ReadUInt64Async().ConfigureAwait(false)
                        : await reader.ReadUInt32Async().ConfigureAwait(false);
                    _lastEntryHeader.UncompressedSize = zip64
                        ? (long)await reader.ReadUInt64Async().ConfigureAwait(false)
                        : await reader.ReadUInt32Async().ConfigureAwait(false);
                }
                else
                {
                    await reader.SkipAsync(zip64 ? 20 : 12).ConfigureAwait(false);
                }
                return null;
            }
            case DIGITAL_SIGNATURE:
                return null;
            case DIRECTORY_END_HEADER_BYTES:
            {
                var entry = new DirectoryEndHeader();
                await entry.Read(reader).ConfigureAwait(false);
                return entry;
            }
            case SPLIT_ARCHIVE_HEADER_BYTES:
            {
                return new SplitHeader();
            }
            case ZIP64_END_OF_CENTRAL_DIRECTORY:
            {
                var entry = new Zip64DirectoryEndHeader();
                await entry.Read(reader).ConfigureAwait(false);
                return entry;
            }
            case ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR:
            {
                var entry = new Zip64DirectoryEndLocatorHeader();
                await entry.Read(reader).ConfigureAwait(false);
                return entry;
            }
            default:
                return null;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    protected async ValueTask<LocalEntryHeader> ReadLocalHeader(AsyncBinaryReader reader)
    {
        var entryHeader = new LocalEntryHeader(_archiveEncoding);
        await entryHeader.Read(reader).ConfigureAwait(false);
        return entryHeader;
    }

    /// <summary>
    /// Asynchronous counterpart of <see cref="TryResolveDescriptorSizes"/>.
    /// </summary>
    protected virtual ValueTask<bool> TryResolveDescriptorSizesAsync(
        ZipFileEntry entryHeader,
        Stream stream
    ) => new(false);

    /// <summary>
    /// Asynchronous counterpart of <see cref="CreateWinzipAesEncryptionData"/>.
    /// </summary>
    protected virtual ValueTask<WinzipAesEncryptionData> CreateWinzipAesEncryptionDataAsync(
        ZipFileEntry entryHeader,
        WinzipAesKeySize keySize,
        byte[] salt,
        byte[] passwordVerifyValue,
        string password
    ) =>
        new(
            CreateWinzipAesEncryptionData(entryHeader, keySize, salt, passwordVerifyValue, password)
        );

    /// <summary>
    /// Loads encryption metadata and stream positioning for a header using async reads where needed.
    /// </summary>
    protected async ValueTask LoadHeaderAsync(ZipFileEntry entryHeader, Stream stream)
    {
        if (entryHeader.IsEncrypted)
        {
            if (entryHeader.CompressedSize == 0 && entryHeader.UsesDataDescriptor)
            {
                // The sizes are only in the data descriptor, which cannot be located by scanning
                // encrypted data; a seekable stream can take them from the central directory.
                await TryResolveDescriptorSizesAsync(entryHeader, stream).ConfigureAwait(false);
            }

            if (
                !entryHeader.IsDirectory
                && entryHeader.CompressedSize == 0
                && entryHeader.UsesDataDescriptor
            )
            {
                throw new NotSupportedException(
                    "SharpCompress cannot currently read non-seekable Zip Streams with encrypted data that has been written in a non-seekable manner."
                );
            }

            if (_password is null)
            {
                throw new CryptographicException("No password supplied for encrypted zip.");
            }

            entryHeader.Password = _password;

            if (entryHeader.CompressionMethod == ZipCompressionMethod.WinzipAes)
            {
                var data = entryHeader.Extra.SingleOrDefault(x =>
                    x.Type == ExtraDataType.WinZipAes
                );
                if (data != null)
                {
                    var keySize = (WinzipAesKeySize)data.DataBytes[4];

                    var salt = new byte[WinzipAesEncryptionData.KeyLengthInBytes(keySize) / 2];
                    var passwordVerifyValue = new byte[2];
                    await stream.ReadExactAsync(salt, 0, salt.Length).ConfigureAwait(false);
                    await stream.ReadExactAsync(passwordVerifyValue, 0, 2).ConfigureAwait(false);

                    entryHeader.WinzipAesEncryptionData = await CreateWinzipAesEncryptionDataAsync(
                            entryHeader,
                            keySize,
                            salt,
                            passwordVerifyValue,
                            _password
                        )
                        .ConfigureAwait(false);

                    entryHeader.CompressedSize -= (uint)(salt.Length + 2);
                }
            }
        }

        switch (_mode)
        {
            case StreamingMode.Seekable:
            {
                entryHeader.DataStartPosition = stream.Position;
                // A size that is negative or ends beyond long.MaxValue would move the stream
                // before the entry or wrap around to a negative position.
                if (
                    entryHeader.CompressedSize < 0
                    || entryHeader.CompressedSize > long.MaxValue - stream.Position
                )
                {
                    throw new ArchiveException(
                        "Zip entry compressed size exceeds the supported range."
                    );
                }
                stream.Position += entryHeader.CompressedSize;
                break;
            }

            case StreamingMode.Streaming:
            {
                entryHeader.PackedStream = stream;
                break;
            }

            default:
            {
                throw new InvalidFormatException("Invalid StreamingMode");
            }
        }
    }
}
