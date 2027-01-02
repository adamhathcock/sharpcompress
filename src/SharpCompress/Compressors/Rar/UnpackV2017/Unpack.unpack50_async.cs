#nullable disable

using System;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using static SharpCompress.Compressors.Rar.UnpackV2017.PackDef;
using static SharpCompress.Compressors.Rar.UnpackV2017.UnpackGlobal;

namespace SharpCompress.Compressors.Rar.UnpackV2017;

internal partial class Unpack
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask Unpack5Async(bool Solid, CancellationToken cancellationToken = default)
    {
        FileExtracted = true;

        if (!Suspended)
        {
            UnpInitData(Solid);
            if (!await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            // Check TablesRead5 to be sure that we read tables at least once
            // regardless of current block header TablePresent flag.
            // So we can safefly use these tables below.
            if (
                !await ReadBlockHeaderAsync(Inp, cancellationToken).ConfigureAwait(false)
                || !await ReadTablesAsync(Inp, cancellationToken).ConfigureAwait(false)
                || !TablesRead5
            )
            {
                return;
            }
        }

        while (true)
        {
            if (Inp.InAddr >= ReadBorder)
            {
                var FileDone = false;

                // We use 'while', because for empty block containing only Huffman table,
                // we'll be on the block border once again just after reading the table.
                while (
                    Inp.InAddr > BlockHeader.BlockStart + BlockHeader.BlockSize - 1
                    || Inp.InAddr == BlockHeader.BlockStart + BlockHeader.BlockSize - 1
                        && Inp.InBit >= BlockHeader.BlockBitSize
                )
                {
                    if (BlockHeader.LastBlockInFile)
                    {
                        FileDone = true;
                        break;
                    }
                    if (
                        !await ReadBlockHeaderAsync(Inp, cancellationToken).ConfigureAwait(false)
                        || !await ReadTablesAsync(Inp, cancellationToken).ConfigureAwait(false)
                    )
                    {
                        return;
                    }
                }
                if (FileDone || !await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }

            if (writeBorder - history.Position < MAX_LZ_MATCH + 3)
            {
                // Still set from the write that ended the previous call. UnpWriteBuf writes nothing when a filter
                // block that is not decoded completely yet starts at the write position: then go on decoding,
                // because returning without any data ends the entry too early
                Suspended = false;
                await UnpWriteBufAsync(cancellationToken).ConfigureAwait(false);
                if (WrittenFileSize > DestUnpSize)
                {
                    return;
                }

                if (Suspended)
                {
                    FileExtracted = false;
                    return;
                }
            }

            var MainSlot = DecodeNumber(Inp, BlockTables.LD);
            if (MainSlot < 256)
            {
                history.Put((byte)MainSlot);
                continue;
            }
            if (MainSlot == 256)
            {
                var Filter = RentFilter();
                if (
                    !await ReadFilterAsync(Inp, Filter, cancellationToken).ConfigureAwait(false)
                    || !await AddFilterAsync(Filter, cancellationToken).ConfigureAwait(false)
                )
                {
                    ReturnFilter(Filter);
                    break;
                }
                continue;
            }
            DecodeMatch5(Inp, MainSlot);
        }
        await UnpWriteBufAsync(cancellationToken).ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> ReadFilterAsync(
        BitInput Inp,
        UnpackFilter Filter,
        CancellationToken cancellationToken = default
    )
    {
        if (!Inp.ExternalBuffer && Inp.InAddr > ReadTop - 16)
        {
            if (!await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        Filter.BlockStart = ReadFilterData(Inp);
        Filter.BlockLength = ReadFilterData(Inp);
        if (Filter.BlockLength > MAX_FILTER_BLOCK_SIZE)
        {
            Filter.BlockLength = 0;
        }

        Filter.Type = (byte)(Inp.fgetbits() >> 13);
        Inp.faddbits(3);

        if (Filter.Type == FILTER_DELTA)
        {
            Filter.Channels = (byte)((Inp.fgetbits() >> 11) + 1);
            Inp.faddbits(5);
        }

        return true;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> UnpReadBufAsync(CancellationToken cancellationToken = default)
    {
        var DataSize = ReadTop - Inp.InAddr; // Data left to process.
        if (DataSize < 0)
        {
            return false;
        }

        BlockHeader.BlockSize -= Inp.InAddr - BlockHeader.BlockStart;
        if (Inp.InAddr > MAX_SIZE / 2)
        {
            if (DataSize > 0)
            {
                Buffer.BlockCopy(Inp.InBuf, Inp.InAddr, Inp.InBuf, 0, DataSize);
            }

            Inp.InAddr = 0;
            ReadTop = DataSize;
        }
        else
        {
            DataSize = ReadTop;
        }

        var ReadCode = 0;
        if (MAX_SIZE != DataSize)
        {
            ReadCode = await UnpIO_UnpReadAsync(
                    Inp.InBuf,
                    DataSize,
                    MAX_SIZE - DataSize,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        if (ReadCode > 0) // Can be also -1.
        {
            ReadTop += ReadCode;
        }

        ReadBorder = ReadTop - 30;
        BlockHeader.BlockStart = Inp.InAddr;
        if (BlockHeader.BlockSize != -1) // '-1' means not defined yet.
        {
            ReadBorder = Math.Min(ReadBorder, BlockHeader.BlockStart + BlockHeader.BlockSize - 1);
        }
        return ReadCode != -1;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask UnpWriteBufAsync(CancellationToken cancellationToken)
    {
        // Absolute offsets distinguish a future filter from one at the same
        // physical location in the previous turn of the dictionary.
        var processed = 0;
        var end = history.Position;
        foreach (var filter in Filters)
        {
            var start = filter.BlockStart;
            if (start >= end)
            {
                break;
            }
            if (start < flushed || filter.BlockLength > history.Capacity)
            {
                throw new InvalidFormatException("Invalid RAR filter range.");
            }
            await UnpWriteAreaAsync(start, cancellationToken).ConfigureAwait(false);
            if (filter.BlockLength > end - start)
            {
                // Keep the incomplete filter's source bytes until its next write.
                end = start;
                break;
            }
            if (filter.BlockLength != 0)
            {
                var output = FilterWindow(filter);
                if (output != null)
                {
                    await UnpIO_UnpWriteAsync(output, 0, filter.BlockLength, cancellationToken)
                        .ConfigureAwait(false);
                }
                WrittenFileSize += filter.BlockLength;
                flushed += filter.BlockLength;
            }
            processed++;
        }
        for (var i = 0; i < processed; i++)
        {
            ReturnFilter(Filters[i]);
        }
        if (processed > 0)
        {
            Filters.RemoveRange(0, processed);
        }
        await UnpWriteAreaAsync(end, cancellationToken).ConfigureAwait(false);
        writeBorder = Math.Min(history.Position + UNPACK_MAX_WRITE, flushed + history.Capacity);
        if (writeBorder - history.Position < MAX_LZ_MATCH + 3)
        {
            throw new InvalidFormatException("RAR filter leaves insufficient window space.");
        }
    }

    private byte[] FilterWindow(UnpackFilter filter)
    {
        // Matches always refer to the original, unfiltered dictionary bytes.
        var length = (int)filter.BlockLength;
        FilterSrcMemory = EnsureCapacity(FilterSrcMemory, length);
        history.CopyTo(filter.BlockStart, FilterSrcMemory.AsSpan(0, length));
        return ApplyFilter(FilterSrcMemory, filter.BlockLength, filter);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask UnpWriteAreaAsync(long end, CancellationToken cancellationToken)
    {
        while (flushed < end)
        {
            var piece = history.Read(flushed, end - flushed);
            var size = Math.Min(piece.Count, DestUnpSize - WrittenFileSize);
            if (size > 0)
            {
                await UnpIO_UnpWriteAsync(
                        piece.Array!,
                        (uint)piece.Offset,
                        (uint)size,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            flushed += piece.Count;
            WrittenFileSize += piece.Count;
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> ReadBlockHeaderAsync(
        BitInput Inp,
        CancellationToken cancellationToken = default
    )
    {
        BlockHeader.HeaderSize = 0;

        if (!Inp.ExternalBuffer && Inp.InAddr > ReadTop - 7)
        {
            if (!await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        Inp.faddbits((uint)((8 - Inp.InBit) & 7));

        var BlockFlags = (byte)(Inp.fgetbits() >> 8);
        Inp.faddbits(8);
        var ByteCount = (uint)(((BlockFlags >> 3) & 3) + 1); // Block size byte count.

        if (ByteCount == 4)
        {
            return false;
        }

        BlockHeader.HeaderSize = (int)(2 + ByteCount);

        BlockHeader.BlockBitSize = (BlockFlags & 7) + 1;

        var SavedCheckSum = (byte)(Inp.fgetbits() >> 8);
        Inp.faddbits(8);

        var BlockSize = 0;
        for (uint I = 0; I < ByteCount; I++)
        {
            BlockSize += (int)((Inp.fgetbits() >> 8) << (int)(I * 8));
            Inp.addbits(8);
        }

        BlockHeader.BlockSize = BlockSize;
        var CheckSum = (byte)(0x5a ^ BlockFlags ^ BlockSize ^ (BlockSize >> 8) ^ (BlockSize >> 16));
        if (CheckSum != SavedCheckSum)
        {
            return false;
        }

        BlockHeader.BlockStart = Inp.InAddr;
        ReadBorder = Math.Min(ReadBorder, BlockHeader.BlockStart + BlockHeader.BlockSize - 1);

        BlockHeader.LastBlockInFile = (BlockFlags & 0x40) != 0;
        BlockHeader.TablePresent = (BlockFlags & 0x80) != 0;
        return true;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> ReadTablesAsync(
        BitInput Inp,
        CancellationToken cancellationToken = default
    )
    {
        if (!BlockHeader.TablePresent)
        {
            return true;
        }

        if (!Inp.ExternalBuffer && Inp.InAddr > ReadTop - 25)
        {
            if (!await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

#if SYNC_ONLY
        Span<byte> BitLength = stackalloc byte[checked((int)BC)];
#else
        var BitLength = tableReadBitLengths = EnsureCapacity(tableReadBitLengths, checked((int)BC));
#endif
        for (int I = 0; I < BC; I++)
        {
            uint Length = (byte)(Inp.fgetbits() >> 12);
            Inp.faddbits(4);
            if (Length == 15)
            {
                uint ZeroCount = (byte)(Inp.fgetbits() >> 12);
                Inp.faddbits(4);
                if (ZeroCount == 0)
                {
                    BitLength[I] = 15;
                }
                else
                {
                    ZeroCount += 2;
                    // A rented array can be larger than the RAR alphabet.
                    while (ZeroCount-- > 0 && I < BC)
                    {
                        BitLength[I++] = 0;
                    }

                    I--;
                }
            }
            else
            {
                BitLength[I] = (byte)Length;
            }
        }

        MakeDecodeTables(BitLength, 0, BlockTables.BD, BC);

#if SYNC_ONLY
        Span<byte> Table = stackalloc byte[(int)MAX_HUFF_TABLE_SIZE];
#else
        var Table = tableReadLengths = EnsureCapacity(
            tableReadLengths,
            checked((int)MAX_HUFF_TABLE_SIZE)
        );
#endif
        var TableSize = (int)(NC + distanceCodes + LDC + RC);
        for (int I = 0; I < TableSize; )
        {
            if (!Inp.ExternalBuffer && Inp.InAddr > ReadTop - 5)
            {
                if (!await UnpReadBufAsync(cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            var Number = DecodeNumber(Inp, BlockTables.BD);
            if (Number < 16)
            {
                Table[I] = (byte)Number;
                I++;
            }
            else if (Number < 18)
            {
                uint N;
                if (Number == 16)
                {
                    N = (Inp.fgetbits() >> 13) + 3;
                    Inp.faddbits(3);
                }
                else
                {
                    N = (Inp.fgetbits() >> 9) + 11;
                    Inp.faddbits(7);
                }
                if (I == 0)
                {
                    // We cannot have "repeat previous" code at the first position.
                    // Multiple such codes would shift Inp position without changing I,
                    // which can lead to reading beyond of Inp boundary in mutithreading
                    // mode, where Inp.ExternalBuffer disables bounds check and we just
                    // reserve a lot of buffer space to not need such check normally.
                    return false;
                }
                else
                {
                    while (N-- > 0 && I < TableSize)
                    {
                        Table[I] = Table[I - 1];
                        I++;
                    }
                }
            }
            else
            {
                uint N;
                if (Number == 18)
                {
                    N = (Inp.fgetbits() >> 13) + 3;
                    Inp.faddbits(3);
                }
                else
                {
                    N = (Inp.fgetbits() >> 9) + 11;
                    Inp.faddbits(7);
                }
                while (N-- > 0 && I < TableSize)
                {
                    Table[I++] = 0;
                }
            }
        }
        BuildTables5(Inp, Table);
        return true;
    }
}
