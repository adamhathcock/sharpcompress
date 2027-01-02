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
    private uint distanceCodes = DC;
    private readonly long[] recentDistances = new long[4];
    private Rar5Window history;
    private long flushed;
    private long writeBorder;

    private void InitWindow5(long size, bool solid)
    {
        DictionarySizeLimits.Validate(Math.Max(size, 0x40000), DictionarySizeLimits.Rar5, "RAR5");
        if (size > 1L << 31 && !Environment.Is64BitProcess)
        {
            throw new NotSupportedException(
                "RAR dictionaries above 2 GiB require a 64-bit process."
            );
        }
        // A solid block shares one dictionary, even when the distance alphabet
        // changes. Never resize or discard initialized history on continuation.
        if (solid && history is not null && history.Capacity != size)
        {
            throw new InvalidFormatException("RAR dictionary size changed within a solid block.");
        }
        if (history is null || history.Capacity != size)
        {
            history?.Dispose();
            history = new Rar5Window(size);
        }
        if (!solid)
        {
            history.Reset();
            Array.Clear(recentDistances, 0, recentDistances.Length);
        }
        flushed = history.Position;
        writeBorder = flushed + UNPACK_MAX_WRITE;
    }

    private void DecodeMatch5(BitInput input, uint symbol)
    {
        uint length;
        long distance;
        if (symbol >= 262)
        {
            length = SlotToLength(input, symbol - 262);
            distance = ReadDistance5(input);
            if (distance > 0x100)
            {
                length++;
            }
            if (distance > 0x2000)
            {
                length++;
            }
            if (distance > 0x40000)
            {
                length++;
            }
            recentDistances[3] = recentDistances[2];
            recentDistances[2] = recentDistances[1];
            recentDistances[1] = recentDistances[0];
            recentDistances[0] = distance;
        }
        else if (symbol == 257)
        {
            length = LastLength;
            distance = recentDistances[0];
        }
        else
        {
            var index = symbol - 258;
            distance = recentDistances[index];
            for (var i = index; i > 0; i--)
            {
                recentDistances[i] = recentDistances[i - 1];
            }
            recentDistances[0] = distance;
            length = SlotToLength(input, DecodeNumber(input, BlockTables.RD));
        }

        LastLength = length;
        history.CopyMatch(distance, (int)length);
    }

    private long ReadDistance5(BitInput input)
    {
        var slot = DecodeNumber(input, BlockTables.DD);
        if (slot < 4)
        {
            return slot + 1;
        }
        var bits = (int)(slot / 2) - 1;
        var distance = 1L + ((2L | (slot & 1)) << bits);
        if (distance > history.Capacity)
        {
            throw new InvalidFormatException("RAR match distance exceeds the window.");
        }
        if (bits >= 4)
        {
            // The top four slots have up to 34 raw bits before the low symbol.
            var remaining = bits - 4;
            while (remaining > 0)
            {
                var take = Math.Min(remaining, 32);
                remaining -= take;
                distance += (long)(input.getbits32() >> (32 - take)) << (remaining + 4);
                input.addbits((uint)take);
            }
            distance += DecodeNumber(input, BlockTables.LDD);
        }
        else
        {
            distance += input.getbits32() >> (32 - bits);
            input.addbits((uint)bits);
        }
        return distance;
    }

    private uint ReadFilterData(BitInput Inp)
    {
        var ByteCount = (Inp.fgetbits() >> 14) + 1;
        Inp.addbits(2);

        uint Data = 0;
        for (uint I = 0; I < ByteCount; I++)
        {
            Data += (Inp.fgetbits() >> 8) << (int)(I * 8);
            Inp.addbits(8);
        }
        return Data;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> AddFilterAsync(
        UnpackFilter Filter,
        CancellationToken cancellationToken
    )
    {
        if (Filters.Count >= MAX_UNPACK_FILTERS)
        {
            await UnpWriteBufAsync(cancellationToken).ConfigureAwait(false);
            if (Filters.Count >= MAX_UNPACK_FILTERS)
            {
                InitFilters(); // Still too many filters, prevent excessive memory use.
            }
        }

        Filter.BlockStart = checked(Filter.BlockStart + history.Position);
        Filters.Add(Filter);
        return true;
    }

    private byte[] ApplyFilter(byte[] __d, uint DataSize, UnpackFilter Flt)
    {
        var Data = 0;
        var SrcData = __d;
        switch (Flt.Type)
        {
            case FILTER_E8:
            case FILTER_E8E9:
                RarX86Filter.Decode(
                    __d.AsSpan(0, (int)DataSize),
                    (uint)WrittenFileSize,
                    Flt.Type == FILTER_E8E9,
                    rar5: true
                );
                return SrcData;
            case FILTER_ARM:
                {
                    var FileOffset = (uint)WrittenFileSize;
                    // DataSize is unsigned, so we use "CurPos+3" and not "DataSize-3"
                    // to avoid overflow for DataSize<3.
                    for (uint CurPos = 0; CurPos + 3 < DataSize; CurPos += 4)
                    {
                        var D = Data + CurPos;
                        if (__d[D + 3] == 0xeb) // BL command with '1110' (Always) condition.
                        {
                            var Offset =
                                __d[D]
                                + ((uint)(__d[D + 1]) * 0x100)
                                + ((uint)(__d[D + 2]) * 0x10000);
                            Offset -= (FileOffset + CurPos) / 4;
                            __d[D] = (byte)Offset;
                            __d[D + 1] = (byte)(Offset >> 8);
                            __d[D + 2] = (byte)(Offset >> 16);
                        }
                    }
                }
                return SrcData;
            case FILTER_DELTA:
            {
                // Unlike RAR3, we do not need to reject excessive channel
                // values here, since RAR5 uses only 5 bits to store channel.
                uint Channels = Flt.Channels,
                    SrcPos = 0;

                //x FilterDstMemory.Alloc(DataSize);
                FilterDstMemory = EnsureCapacity(FilterDstMemory, checked((int)DataSize));

                var DstData = FilterDstMemory;

                // Bytes from same channels are grouped to continual data blocks,
                // so we need to place them back to their interleaving positions.
                for (uint CurChannel = 0; CurChannel < Channels; CurChannel++)
                {
                    byte PrevByte = 0;
                    for (var DestPos = CurChannel; DestPos < DataSize; DestPos += Channels)
                    {
                        DstData[DestPos] = (PrevByte -= __d[Data + SrcPos++]);
                    }
                }
                return DstData;
            }
        }
        return null;
    }

    private void UnpInitData50(bool Solid)
    {
        if (!Solid)
        {
            TablesRead5 = false;
        }
    }

    private void BuildTables5(BitInput input, Span<byte> table)
    {
        var consumed = (input.InAddr - BlockHeader.BlockStart) * 8 + input.InBit;
        var blockBits = (BlockHeader.BlockSize - 1) * 8 + BlockHeader.BlockBitSize;
        if (
            consumed > blockBits
            || (!input.ExternalBuffer && input.InAddr * 8 + input.InBit > ReadTop * 8)
        )
        {
            throw new InvalidFormatException("Truncated RAR Huffman table.");
        }
        var codes = distanceCodes;
        MakeDecodeTables(table, 0, BlockTables.LD, NC);
        MakeDecodeTables(table, (int)NC, BlockTables.DD, codes);
        MakeDecodeTables(table, (int)(NC + codes), BlockTables.LDD, LDC);
        MakeDecodeTables(table, (int)(NC + codes + LDC), BlockTables.RD, RC);
        TablesRead5 = true;
    }

    private UnpackFilter RentFilter()
    {
        if (FilterPool.Count == 0)
        {
            return new UnpackFilter();
        }

        var last = FilterPool.Count - 1;
        var filter = FilterPool[last];
        FilterPool.RemoveAt(last);
        return filter;
    }

    private void ReturnFilter(UnpackFilter filter)
    {
        filter.Type = FILTER_NONE;
        filter.BlockStart = 0;
        filter.BlockLength = 0;
        filter.Channels = 0;
        FilterPool.Add(filter);
    }

    private void InitFilters()
    {
        for (var i = 0; i < Filters.Count; i++)
        {
            ReturnFilter(Filters[i]);
        }
        Filters.Clear();
    }
}
