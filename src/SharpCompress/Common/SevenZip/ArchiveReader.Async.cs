using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Compressors.Deflate64;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.LZMA.Utilities;
using SharpCompress.IO;
using BlockType = SharpCompress.Compressors.LZMA.Utilities.BlockType;

namespace SharpCompress.Common.SevenZip;

internal sealed partial class ArchiveReader
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public async ValueTask OpenAsync(
        Stream stream,
        bool lookForHeader,
        CancellationToken cancellationToken = default
    )
    {
        Close();

        if (lookForHeader)
        {
            if (
                !await SevenZipSignature
                    .FindAsync(stream, lookForHeader, cancellationToken)
                    .ConfigureAwait(false)
            )
            {
                throw new InvalidFormatException("Unable to find 7z signature");
            }
            stream.Position -= SevenZipSignature.Size;
        }

        _streamOrigin = stream.Position;
        _streamEnding = stream.Length;
        _header = new byte[0x20];
        await stream
            .ReadExactAsync(_header, 0, _header.Length, cancellationToken)
            .ConfigureAwait(false);
        _stream = stream;
    }

    public async ValueTask<ArchiveDatabase> ReadDatabaseAsync(
        IPasswordProvider pass,
        CancellationToken cancellationToken = default
    )
    {
        var db = new ArchiveDatabase(pass);
        db.Clear();

        db._majorVersion = _header[6];
        db._minorVersion = _header[7];

        if (db._majorVersion != 0)
        {
            throw new ArchiveOperationException();
        }

        var crcFromArchive = DataReader.Get32(_header, 8);
        var nextHeaderOffset = (long)DataReader.Get64(_header, 0xC);
        var nextHeaderSize = (long)DataReader.Get64(_header, 0x14);
        var nextHeaderCrc = DataReader.Get32(_header, 0x1C);

        var crc = Crc.INIT_CRC;
        crc = Crc.Update(crc, nextHeaderOffset);
        crc = Crc.Update(crc, nextHeaderSize);
        crc = Crc.Update(crc, nextHeaderCrc);
        crc = Crc.Finish(crc);

        if (crc != crcFromArchive)
        {
            throw new ArchiveOperationException();
        }

        db._startPositionAfterHeader = _streamOrigin + 0x20;

        // empty header is ok
        if (nextHeaderSize == 0)
        {
            db.Fill();
            return db;
        }

        if (nextHeaderOffset < 0 || nextHeaderSize < 0 || nextHeaderSize > int.MaxValue)
        {
            throw new ArchiveOperationException();
        }

        if (nextHeaderOffset > _streamEnding - db._startPositionAfterHeader)
        {
            throw new ArchiveOperationException("nextHeaderOffset is invalid");
        }

        // Validate the physical header range before allocating attacker-controlled sizes.
        // Subtract the validated offset instead of adding offset and size to avoid overflow.
        if (nextHeaderSize > _streamEnding - db._startPositionAfterHeader - nextHeaderOffset)
        {
            throw new IncompleteArchiveException("Next header extends beyond the end of stream.");
        }

        _stream.Seek(nextHeaderOffset, SeekOrigin.Current);

        var headerLength = (int)nextHeaderSize;
        var header = decoderBufferPool.Rent(headerLength);
        try
        {
            await _stream
                .ReadExactAsync(header, 0, headerLength, cancellationToken)
                .ConfigureAwait(false);
            if (Crc.Finish(Crc.Update(Crc.INIT_CRC, header, 0, headerLength)) != nextHeaderCrc)
            {
                throw new ArchiveOperationException();
            }

            using var streamSwitch = new CStreamSwitch();
            streamSwitch.Set(this, header, headerLength);

            var type = ReadId();
            if (type is not BlockType.Header and not BlockType.EncodedHeader)
            {
                throw new ArchiveOperationException();
            }

            using var dataVector =
                type == BlockType.EncodedHeader
                    ? await ReadAndDecodePackedStreamsAsync(
                            db._startPositionAfterHeader,
                            db.PasswordProvider,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                    : null;
            if (dataVector is not null)
            {
                // compressed header without content is odd but ok
                if (dataVector.Count == 0)
                {
                    db.Fill();
                    return db;
                }

                if (dataVector.Count != 1)
                {
                    throw new ArchiveOperationException();
                }

                streamSwitch.Set(this, dataVector[0]);

                if (ReadId() != BlockType.Header)
                {
                    throw new ArchiveOperationException();
                }
            }

            await ReadHeaderAsync(db, db.PasswordProvider, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            decoderBufferPool.Return(header);
        }
        db.Fill();
        return db;
    }

    private async ValueTask<DecodedMetadataStreams> ReadAndDecodePackedStreamsAsync(
        long baseOffset,
        IPasswordProvider pass,
        CancellationToken cancellationToken
    )
    {
        DecodedMetadataStreams? dataVector = null;
        var buffer = decoderBufferPool.Rent(MetadataReadBufferSize);
        try
        {
            ReadStreamsInfo(
                null,
                out var dataStartPos,
                out var packSizes,
                out var packCrCs,
                out var folders,
                out var numUnpackStreamsInFolders,
                out var unpackSizes,
                out var digests
            );

            dataStartPos = GetPackStreamsStart(baseOffset, dataStartPos, packSizes);

            ReserveMetadataBytes(folders);
            dataVector = new DecodedMetadataStreams(folders.Count);
            var packIndex = 0;
            foreach (var folder in folders)
            {
                var unpackSize = (int)folder.GetUnpackSize();
                var oldDataStartPos = dataStartPos;
                var myPackSizes = new long[folder._packStreams.Count];
                for (var i = 0; i < myPackSizes.Length; i++)
                {
                    var packSize = packSizes[packIndex + i];
                    myPackSizes[i] = packSize;
                    dataStartPos += packSize;
                }
                packIndex += myPackSizes.Length;

                using var outStream = await DecoderStreamHelper
                    .CreateDecoderStreamAsync(
                        _stream,
                        oldDataStartPos,
                        myPackSizes,
                        folder,
                        pass,
                        cancellationToken,
                        decoderBufferPool
                    )
                    .ConfigureAwait(false);
                // Own the decoder even when reading or validating the encoded
                // header fails; its source stream remains borrowed.
                await using var decoderScope = outStream.DisposeAsyncScope().ConfigureAwait(false);

                // Grow only as the decoder actually produces metadata, never
                // from the untrusted unpack-size declaration alone.
                var decoded = new PooledMemoryStream(0, Constants.BufferSize, decoderBufferPool);
                dataVector.Add(decoded);
                var crc = Crc.INIT_CRC;
                for (var remaining = unpackSize; remaining > 0; )
                {
                    var count = Math.Min(MetadataReadBufferSize, remaining);
                    await outStream
                        .ReadExactAsync(buffer, 0, count, cancellationToken)
                        .ConfigureAwait(false);
                    await decoded
                        .WriteAsync(buffer, 0, count, cancellationToken)
                        .ConfigureAwait(false);
                    if (folder.UnpackCrcDefined)
                    {
                        crc = Crc.Update(crc, buffer, 0, count);
                    }
                    remaining -= count;
                }
                if (
                    await outStream.ReadAsync(buffer, 0, 1, cancellationToken).ConfigureAwait(false)
                    != 0
                )
                {
                    throw new InvalidFormatException("Decoded stream is longer than expected.");
                }
                if (folder.UnpackCrcDefined)
                {
                    if (Crc.Finish(crc) != folder._unpackCrc)
                    {
                        var exception = new InvalidFormatException(
                            "Decoded stream does not match expected CRC."
                        );
                        throw folder.IsEncrypted()
                            ? EncryptedDecoderStream.DecodingException(exception)
                            : exception;
                    }
                }
            }
            return dataVector;
        }
        catch
        {
            dataVector?.Dispose();
            throw;
        }
        finally
        {
            decoderBufferPool.Return(buffer);
        }
    }

    private async ValueTask ReadHeaderAsync(
        ArchiveDatabase db,
        IPasswordProvider getTextPassword,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var type = ReadId();

            if (type == BlockType.ArchiveProperties)
            {
                ReadArchiveProperties();
                type = ReadId();
            }

            using var dataVector =
                type == BlockType.AdditionalStreamsInfo
                    ? await ReadAndDecodePackedStreamsAsync(
                            db._startPositionAfterHeader,
                            getTextPassword,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                    : null;
            if (dataVector is not null)
            {
                type = ReadId();
            }

            List<long> unpackSizes;
            List<uint?> digests;

            if (type == BlockType.MainStreamsInfo)
            {
                ReadStreamsInfo(
                    dataVector,
                    out db._dataStartPosition,
                    out db._packSizes,
                    out db._packCrCs,
                    out db._folders,
                    out db._numUnpackStreamsVector,
                    out unpackSizes,
                    out digests
                );

                db._dataStartPosition = GetPackStreamsStart(
                    db._startPositionAfterHeader,
                    db._dataStartPosition,
                    db._packSizes
                );
                type = ReadId();
            }
            else
            {
                unpackSizes = new List<long>(db._folders.Count);
                digests = new List<uint?>(db._folders.Count);
                db._numUnpackStreamsVector = new List<int>(db._folders.Count);
                for (var i = 0; i < db._folders.Count; i++)
                {
                    var folder = db._folders[i];
                    unpackSizes.Add(folder.GetUnpackSize());
                    digests.Add(folder._unpackCrc);
                    db._numUnpackStreamsVector.Add(1);
                }
            }

            db._files = [];

            if (type == BlockType.End)
            {
                return;
            }

            if (type != BlockType.FilesInfo)
            {
                throw new ArchiveOperationException();
            }

            var numFiles = ReadNum();
            ValidateFileCount(
                numFiles,
                unpackSizes.Count,
                db._majorVersion > 0 || db._minorVersion > 2
            );
            db._files = new CFileItem[numFiles];

            var emptyStreamVector = new BitVector(numFiles);
            BitVector emptyFileVector = null!;
            BitVector antiFileVector = null!;
            var numEmptyStreams = 0;

            for (; ; )
            {
                type = ReadId();
                if (type == BlockType.End)
                {
                    break;
                }

                var size = ReadSize();
                var oldPos = _currentReader.Offset;
                switch (type)
                {
                    case BlockType.Name:
                        using (var streamSwitch = new CStreamSwitch())
                        {
                            streamSwitch.Set(this, dataVector);
                            for (var i = 0; i < db._files.Length; i++)
                            {
                                db._files[i].Name = _currentReader.ReadString();
                            }
                        }
                        break;
                    case BlockType.WinAttributes:
                        ReadAttributeVector(
                            dataVector,
                            numFiles,
                            delegate(int i, uint? attr)
                            {
                                db._files[i].ExtendedAttrib = attr;

                                if (attr.HasValue && (attr.Value >> 16) != 0)
                                {
                                    attr = attr.Value & 0x7FFFu;
                                }

                                db._files[i].Attrib = attr;
                            }
                        );
                        break;
                    case BlockType.EmptyStream:
                        emptyStreamVector = ReadBitVector(numFiles);
                        for (var i = 0; i < emptyStreamVector.Length; i++)
                        {
                            if (emptyStreamVector[i])
                            {
                                numEmptyStreams++;
                            }
                            else { }
                        }

                        emptyFileVector = new BitVector(numEmptyStreams);
                        antiFileVector = new BitVector(numEmptyStreams);
                        break;
                    case BlockType.EmptyFile:
                        emptyFileVector = ReadBitVector(numEmptyStreams);
                        break;
                    case BlockType.Anti:
                        antiFileVector = ReadBitVector(numEmptyStreams);
                        break;
                    case BlockType.StartPos:
                        ReadNumberVector(
                            dataVector,
                            numFiles,
                            delegate(int i, long? startPos)
                            {
                                db._files[i].StartPos = startPos;
                            }
                        );
                        break;
                    case BlockType.CTime:
                        ReadDateTimeVector(
                            dataVector,
                            numFiles,
                            delegate(int i, DateTime? time)
                            {
                                db._files[i].CTime = time;
                            }
                        );
                        break;
                    case BlockType.ATime:
                        ReadDateTimeVector(
                            dataVector,
                            numFiles,
                            delegate(int i, DateTime? time)
                            {
                                db._files[i].ATime = time;
                            }
                        );
                        break;
                    case BlockType.MTime:
                        ReadDateTimeVector(
                            dataVector,
                            numFiles,
                            delegate(int i, DateTime? time)
                            {
                                db._files[i].MTime = time;
                            }
                        );
                        break;
                    case BlockType.Dummy:
                        for (long j = 0; j < size; j++)
                        {
                            if (ReadByte() != 0)
                            {
                                throw new ArchiveOperationException();
                            }
                        }
                        break;
                    default:
                        SkipData(size);
                        break;
                }

                var checkRecordsSize = (db._majorVersion > 0 || db._minorVersion > 2);
                if (checkRecordsSize && _currentReader.Offset - oldPos != size)
                {
                    throw new ArchiveOperationException();
                }
            }

            ValidateStreamCount(emptyStreamVector, unpackSizes.Count);

            var emptyFileIndex = 0;
            var sizeIndex = 0;
            for (var i = 0; i < numFiles; i++)
            {
                ref var file = ref db._files[i];
                file.HasStream = !emptyStreamVector[i];
                if (file.HasStream)
                {
                    file.IsDir = false;
                    file.IsAnti = false;
                    file.Size = unpackSizes[sizeIndex];
                    file.Crc = digests[sizeIndex];
                    sizeIndex++;
                }
                else
                {
                    file.IsDir = !emptyFileVector[emptyFileIndex];
                    file.IsAnti = antiFileVector[emptyFileIndex];
                    emptyFileIndex++;
                    file.Size = 0;
                    file.Crc = null;
                }
            }
        }
        finally { }
    }
}
