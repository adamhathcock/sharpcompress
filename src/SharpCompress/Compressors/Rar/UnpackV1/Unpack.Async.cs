using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.Compressors.Rar.UnpackV1.Decode;
using SharpCompress.Compressors.Rar.UnpackV1.PPM;
using SharpCompress.Compressors.Rar.VM;

namespace SharpCompress.Compressors.Rar.UnpackV1;

internal sealed partial class Unpack
{
    public async ValueTask DoUnpackAsync(
        FileHeader fileHeader,
        Stream readStream,
        Stream writeStream,
        CancellationToken cancellationToken = default
    )
    {
        destUnpSize = fileHeader.UncompressedSize;
        this.fileHeader = fileHeader;
        this.readStream = readStream;
        this.writeStream = writeStream;
        if (!fileHeader.IsSolid)
        {
            if (fileHeader.IsStored)
            {
                ReleaseWindow();
            }
            else
            {
                Init();
            }
        }

        suspended = false;
        await DoUnpackAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DoUnpackAsync(CancellationToken cancellationToken = default)
    {
        if (fileHeader.CompressionMethod == 0)
        {
            await UnstoreFileAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (fileHeader.CompressionAlgorithm)
        {
            case 15:
                await unpack15Async(fileHeader.IsSolid, cancellationToken).ConfigureAwait(false);
                break;
            case 20:
            case 26:
                await unpack20Async(fileHeader.IsSolid, cancellationToken).ConfigureAwait(false);
                break;
            case 29:
            case 36:
                await Unpack29Async(fileHeader.IsSolid, cancellationToken).ConfigureAwait(false);
                break;
            case 50:
                await Unpack5Async(fileHeader.IsSolid, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidFormatException(
                    "unknown rar compression version " + fileHeader.CompressionAlgorithm
                );
        }
    }

    private async ValueTask UnstoreFileAsync(CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(0x10000, destUnpSize));
        try
        {
            do
            {
                var code = await readStream
#if !LEGACY_DOTNET || NETSTANDARD2_1
                    .ReadAsync(buffer.AsMemory(), cancellationToken)
#else
                    .ReadAsync(buffer, 0, buffer.Length, cancellationToken)
#endif
                    .ConfigureAwait(false);
                if (code == 0 || code == -1)
                {
                    break;
                }

                code = code < destUnpSize ? code : (int)destUnpSize;
                await writeStream
                    .WriteAsync(buffer, 0, code, cancellationToken)
                    .ConfigureAwait(false);
                destUnpSize -= code;
            } while (!suspended && destUnpSize > 0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async ValueTask Unpack29Async(bool solid, CancellationToken cancellationToken = default)
    {
        int Bits;

        FileExtracted = true;

        if (!suspended)
        {
            UnpInitData(solid);
            if (!await unpReadBufAsync(cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (
                (!solid || !tablesRead)
                && !await ReadTablesAsync(cancellationToken).ConfigureAwait(false)
            )
            {
                return;
            }
        }

        if (ppmError)
        {
            return;
        }

        while (true)
        {
            unpPtr &= PackDef.MAXWINMASK;

            if (inAddr > readBorder)
            {
                if (!await unpReadBufAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }

            if (
                wrPtr != unpPtr
                && (
                    ((wrPtr - unpPtr) & PackDef.MAXWINMASK) < 260
                    || ((unpPtr - lastWritePtr) & PackDef.MAXWINMASK) >= EARLY_WRITE_SIZE
                )
            )
            {
                lastWritePtr = unpPtr;
                // Still set from the write that ended the previous call. UnpWriteBuf writes nothing when a filter
                // block that is not decoded completely yet starts at the write position: then go on decoding,
                // because returning without any data ends the entry too early
                suspended = false;
                await UnpWriteBufAsync(cancellationToken).ConfigureAwait(false);
                if (destUnpSize < 0)
                {
                    return;
                }

                // Once the entry is complete, RarStream asks for no more data, so a suspend here would
                // leave the rest of this entry's packed data unread. In a solid archive the next
                // entry continues from it (the tables for the next entry can follow the last data),
                // so go on until this entry's input ends, as the final write at the end does.
                if (suspended && destUnpSize > 0)
                {
                    FileExtracted = false;
                    return;
                }
            }

            if (unpBlockType == BlockTypes.BLOCK_PPM)
            {
                var Ch = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
                if (Ch == -1)
                {
                    ppmError = true;
                    break;
                }

                if (Ch == PpmEscChar)
                {
                    var NextCh = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
                    if (NextCh == 0)
                    {
                        if (!await ReadTablesAsync(cancellationToken).ConfigureAwait(false))
                        {
                            break;
                        }

                        continue;
                    }

                    if (NextCh == 2 || NextCh == -1)
                    {
                        break;
                    }

                    if (NextCh == 3)
                    {
                        if (!await ReadVMCodePPMAsync(cancellationToken).ConfigureAwait(false))
                        {
                            break;
                        }

                        continue;
                    }

                    if (NextCh == 4)
                    {
                        int Distance = 0,
                            Length = 0;
                        var failed = false;
                        for (var I = 0; I < 4 && !failed; I++)
                        {
                            var ch = await ppm.DecodeCharAsync(cancellationToken)
                                .ConfigureAwait(false);
                            if (ch == -1)
                            {
                                failed = true;
                            }
                            else
                            {
                                if (I == 3)
                                {
                                    Length = ch & 0xff;
                                }
                                else
                                {
                                    Distance = (Distance << 8) + (ch & 0xff);
                                }
                            }
                        }

                        if (failed)
                        {
                            break;
                        }

                        CopyString(Length + 32, Distance + 2);
                        continue;
                    }

                    if (NextCh == 5)
                    {
                        var Length = await ppm.DecodeCharAsync(cancellationToken)
                            .ConfigureAwait(false);
                        if (Length == -1)
                        {
                            break;
                        }

                        CopyString(Length + 4, 1);
                        continue;
                    }
                }

                window[unpPtr++] = (byte)Ch;
                continue;
            }

            var Number = this.decodeNumber(LD);
            if (Number < 256)
            {
                window[unpPtr++] = (byte)Number;
                continue;
            }

            if (Number >= 271)
            {
                var Length = LDecode[Number -= 271] + 3;
                if ((Bits = LBits[Number]) > 0)
                {
                    Length += Utility.URShift(GetBits(), (16 - Bits));
                    AddBits(Bits);
                }

                var DistNumber = this.decodeNumber(DD);
                (var Distance, Bits) = DistanceSlots29[DistNumber];
                if (Bits > 0)
                {
                    if (DistNumber > 9)
                    {
                        if (Bits > 4)
                        {
                            Distance += ((Utility.URShift(GetBits(), (20 - Bits))) << 4);
                            AddBits(Bits - 4);
                        }

                        if (lowDistRepCount > 0)
                        {
                            lowDistRepCount--;
                            Distance += prevLowDist;
                        }
                        else
                        {
                            var LowDist = this.decodeNumber(LDD);
                            if (LowDist == 16)
                            {
                                lowDistRepCount = PackDef.LOW_DIST_REP_COUNT - 1;
                                Distance += prevLowDist;
                            }
                            else
                            {
                                Distance += LowDist;
                                prevLowDist = LowDist;
                            }
                        }
                    }
                    else
                    {
                        Distance += Utility.URShift(GetBits(), (16 - Bits));
                        AddBits(Bits);
                    }
                }

                if (Distance >= 0x2000)
                {
                    Length++;
                    if (Distance >= 0x40000L)
                    {
                        Length++;
                    }
                }

                InsertOldDist(Distance);
                InsertLastMatch(Length, Distance);
                CopyString(Length, Distance);
                continue;
            }

            if (Number == 256)
            {
                if (!await ReadEndOfBlockAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            if (Number == 257)
            {
                if (!await ReadVMCodeAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            if (Number == 258)
            {
                if (lastLength != 0)
                {
                    CopyString(lastLength, lastDist);
                }

                continue;
            }

            if (Number < 263)
            {
                var DistNum = Number - 259;
                var Distance = oldDist[DistNum];
                for (var I = DistNum; I > 0; I--)
                {
                    oldDist[I] = oldDist[I - 1];
                }

                oldDist[0] = Distance;

                var LengthNumber = this.decodeNumber(RD);
                var Length = LDecode[LengthNumber] + 2;
                if ((Bits = LBits[LengthNumber]) > 0)
                {
                    Length += Utility.URShift(GetBits(), (16 - Bits));
                    AddBits(Bits);
                }

                InsertLastMatch(Length, Distance);
                CopyString(Length, Distance);
                continue;
            }

            if (Number < 272)
            {
                var Distance = SDDecode[Number -= 263] + 1;
                if ((Bits = SDBits[Number]) > 0)
                {
                    Distance += Utility.URShift(GetBits(), (16 - Bits));
                    AddBits(Bits);
                }

                InsertOldDist(Distance);
                InsertLastMatch(2, Distance);
                CopyString(2, Distance);
            }
        }

        await UnpWriteBufAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask UnpWriteBufAsync(CancellationToken cancellationToken = default)
    {
        var WrittenBorder = wrPtr;
        var WriteSize = (unpPtr - WrittenBorder) & PackDef.MAXWINMASK;
        for (var I = 0; I < prgStack.Count; I++)
        {
            var flt = prgStack[I];
            if (flt is null)
            {
                continue;
            }

            if (flt.NextWindow)
            {
                flt.NextWindow = false;
                continue;
            }

            var BlockStart = flt.BlockStart;
            var BlockLength = flt.BlockLength;
            if (((BlockStart - WrittenBorder) & PackDef.MAXWINMASK) < WriteSize)
            {
                if (WrittenBorder != BlockStart)
                {
                    await UnpWriteAreaAsync(WrittenBorder, BlockStart, cancellationToken)
                        .ConfigureAwait(false);
                    WrittenBorder = BlockStart;
                    WriteSize = (unpPtr - WrittenBorder) & PackDef.MAXWINMASK;
                }

                if (BlockLength <= WriteSize)
                {
                    var BlockEnd = (BlockStart + BlockLength) & PackDef.MAXWINMASK;
                    if (BlockStart < BlockEnd || BlockEnd == 0)
                    {
                        rarVM.setMemory(0, window, BlockStart, BlockLength);
                    }
                    else
                    {
                        var FirstPartLength = PackDef.MAXWINSIZE - BlockStart;
                        rarVM.setMemory(0, window, BlockStart, FirstPartLength);
                        rarVM.setMemory(FirstPartLength, window, 0, BlockEnd);
                    }

                    var ParentPrg = filters[flt.ParentFilter].Program;
                    var Prg = flt.Program;

                    if (ParentPrg.GlobalData.Count > RarVM.VM_FIXEDGLOBALSIZE)
                    {
                        Prg.GlobalData.Clear();
                        for (
                            var i = 0;
                            i < ParentPrg.GlobalData.Count - RarVM.VM_FIXEDGLOBALSIZE;
                            i++
                        )
                        {
                            Prg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i] = ParentPrg.GlobalData[
                                RarVM.VM_FIXEDGLOBALSIZE + i
                            ];
                        }
                    }

                    ExecuteCode(Prg);

                    if (Prg.GlobalData.Count > RarVM.VM_FIXEDGLOBALSIZE)
                    {
                        if (ParentPrg.GlobalData.Count < Prg.GlobalData.Count)
                        {
                            ParentPrg.GlobalData.SetSize(Prg.GlobalData.Count);
                        }

                        for (var i = 0; i < Prg.GlobalData.Count - RarVM.VM_FIXEDGLOBALSIZE; i++)
                        {
                            ParentPrg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i] = Prg.GlobalData[
                                RarVM.VM_FIXEDGLOBALSIZE + i
                            ];
                        }
                    }
                    else
                    {
                        ParentPrg.GlobalData.Clear();
                    }

                    var FilteredDataOffset = Prg.FilteredDataOffset;
                    var FilteredDataSize = Prg.FilteredDataSize;
                    var FilteredData = ArrayPool<byte>.Shared.Rent(FilteredDataSize);
                    try
                    {
                        Array.Copy(
                            rarVM.Mem,
                            FilteredDataOffset,
                            FilteredData,
                            0,
                            FilteredDataSize
                        );

                        prgStack[I] = null;
                        while (I + 1 < prgStack.Count)
                        {
                            var NextFilter = prgStack[I + 1];
                            if (
                                NextFilter is null
                                || NextFilter.BlockStart != BlockStart
                                || NextFilter.BlockLength != FilteredDataSize
                                || NextFilter.NextWindow
                            )
                            {
                                break;
                            }

                            rarVM.setMemory(0, FilteredData, 0, FilteredDataSize);

                            var pPrg = filters[NextFilter.ParentFilter].Program;
                            var NextPrg = NextFilter.Program;

                            if (pPrg.GlobalData.Count > RarVM.VM_FIXEDGLOBALSIZE)
                            {
                                NextPrg.GlobalData.SetSize(pPrg.GlobalData.Count);

                                for (
                                    var i = 0;
                                    i < pPrg.GlobalData.Count - RarVM.VM_FIXEDGLOBALSIZE;
                                    i++
                                )
                                {
                                    NextPrg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i] =
                                        pPrg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i];
                                }
                            }

                            ExecuteCode(NextPrg);

                            if (NextPrg.GlobalData.Count > RarVM.VM_FIXEDGLOBALSIZE)
                            {
                                if (pPrg.GlobalData.Count < NextPrg.GlobalData.Count)
                                {
                                    pPrg.GlobalData.SetSize(NextPrg.GlobalData.Count);
                                }

                                for (
                                    var i = 0;
                                    i < NextPrg.GlobalData.Count - RarVM.VM_FIXEDGLOBALSIZE;
                                    i++
                                )
                                {
                                    pPrg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i] =
                                        NextPrg.GlobalData[RarVM.VM_FIXEDGLOBALSIZE + i];
                                }
                            }
                            else
                            {
                                pPrg.GlobalData.Clear();
                            }

                            FilteredDataOffset = NextPrg.FilteredDataOffset;
                            FilteredDataSize = NextPrg.FilteredDataSize;
                            if (FilteredData.Length < FilteredDataSize)
                            {
                                // Keep ownership of the old buffer if renting its replacement fails.
                                var replacement = ArrayPool<byte>.Shared.Rent(FilteredDataSize);
                                ArrayPool<byte>.Shared.Return(FilteredData);
                                FilteredData = replacement;
                            }

                            Array.Copy(
                                rarVM.Mem,
                                FilteredDataOffset,
                                FilteredData,
                                0,
                                FilteredDataSize
                            );

                            I++;
                            prgStack[I] = null;
                        }

                        await writeStream
                            .WriteAsync(FilteredData, 0, FilteredDataSize, cancellationToken)
                            .ConfigureAwait(false);
                        writtenFileSize += FilteredDataSize;
                        destUnpSize -= FilteredDataSize;
                        WrittenBorder = BlockEnd;
                        WriteSize = (unpPtr - WrittenBorder) & PackDef.MAXWINMASK;
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(FilteredData);
                    }
                }
                else
                {
                    for (var J = I; J < prgStack.Count; J++)
                    {
                        var filt = prgStack[J];
                        if (filt != null && filt.NextWindow)
                        {
                            filt.NextWindow = false;
                        }
                    }

                    wrPtr = WrittenBorder;
                    return;
                }
            }
        }

        await UnpWriteAreaAsync(WrittenBorder, unpPtr, cancellationToken).ConfigureAwait(false);
        wrPtr = unpPtr;
    }

    private async ValueTask UnpWriteAreaAsync(
        int startPtr,
        int endPtr,
        CancellationToken cancellationToken = default
    )
    {
        if (endPtr < startPtr)
        {
            await UnpWriteDataAsync(
                    window,
                    startPtr,
                    -startPtr & PackDef.MAXWINMASK,
                    cancellationToken
                )
                .ConfigureAwait(false);
            await UnpWriteDataAsync(window, 0, endPtr, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await UnpWriteDataAsync(window, startPtr, endPtr - startPtr, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async ValueTask UnpWriteDataAsync(
        byte[] data,
        int offset,
        int size,
        CancellationToken cancellationToken = default
    )
    {
        if (destUnpSize < 0)
        {
            return;
        }

        var writeSize = size;
        if (writeSize > destUnpSize)
        {
            writeSize = (int)destUnpSize;
        }

        await writeStream
            .WriteAsync(data, offset, writeSize, cancellationToken)
            .ConfigureAwait(false);

        writtenFileSize += size;
        destUnpSize -= size;
    }

    private async ValueTask<bool> ReadTablesAsync(CancellationToken cancellationToken = default)
    {
        var bitLengthArray = ArrayPool<byte>.Shared.Rent(PackDef.BC);
        var bitLength = new Memory<byte>(bitLengthArray, 0, PackDef.BC);
        byte[]? tableArray = null;

        try
        {
            tableArray = ArrayPool<byte>.Shared.Rent(PackDef.HUFF_TABLE_SIZE);
            var table = new Memory<byte>(tableArray, 0, PackDef.HUFF_TABLE_SIZE);
            if (inAddr > readTop - 25)
            {
                if (!await unpReadBufAsync(cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }

            AddBits((8 - inBit) & 7);
            long bitField = GetBits() & unchecked((int)0xffFFffFF);
            if ((bitField & 0x8000) != 0)
            {
                unpBlockType = BlockTypes.BLOCK_PPM;
                return await ppm.DecodeInitAsync(this, PpmEscChar, cancellationToken)
                    .ConfigureAwait(false);
            }

            unpBlockType = BlockTypes.BLOCK_LZ;

            prevLowDist = 0;
            lowDistRepCount = 0;

            if ((bitField & 0x4000) == 0)
            {
                new Span<byte>(unpOldTable).Clear();
            }

            AddBits(2);

            for (var i = 0; i < PackDef.BC; i++)
            {
                var length = (Utility.URShift(GetBits(), 12)) & 0xFF;
                AddBits(4);
                if (length == 15)
                {
                    var zeroCount = (Utility.URShift(GetBits(), 12)) & 0xFF;
                    AddBits(4);
                    if (zeroCount == 0)
                    {
                        bitLength.Span[i] = 15;
                    }
                    else
                    {
                        zeroCount += 2;
                        while (zeroCount-- > 0 && i < bitLength.Length)
                        {
                            bitLength.Span[i++] = 0;
                        }

                        i--;
                    }
                }
                else
                {
                    bitLength.Span[i] = (byte)length;
                }
            }

            UnpackUtility.makeDecodeTables(bitLength.Span, 0, BD, PackDef.BC);

            var TableSize = PackDef.HUFF_TABLE_SIZE;

            for (var i = 0; i < TableSize; )
            {
                if (inAddr > readTop - 5)
                {
                    if (!await unpReadBufAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return false;
                    }
                }

                var Number = this.decodeNumber(BD);
                if (Number < 16)
                {
                    table.Span[i] = (byte)((Number + unpOldTable[i]) & 0xf);
                    i++;
                }
                else if (Number < 18)
                {
                    int N;
                    if (Number == 16)
                    {
                        N = (Utility.URShift(GetBits(), 13)) + 3;
                        AddBits(3);
                    }
                    else
                    {
                        N = (Utility.URShift(GetBits(), 9)) + 11;
                        AddBits(7);
                    }

                    if (i == 0)
                    {
                        // unrar: "repeat previous" cannot be the first code
                        return false;
                    }

                    while (N-- > 0 && i < TableSize)
                    {
                        table.Span[i] = table.Span[i - 1];
                        i++;
                    }
                }
                else
                {
                    int N;
                    if (Number == 18)
                    {
                        N = (Utility.URShift(GetBits(), 13)) + 3;
                        AddBits(3);
                    }
                    else
                    {
                        N = (Utility.URShift(GetBits(), 9)) + 11;
                        AddBits(7);
                    }

                    while (N-- > 0 && i < TableSize)
                    {
                        table.Span[i++] = 0;
                    }
                }
            }

            tablesRead = true;
            if (inAddr > readTop)
            {
                return false;
            }

            UnpackUtility.makeDecodeTables(table.Span, 0, LD, PackDef.NC);
            UnpackUtility.makeDecodeTables(table.Span, PackDef.NC, DD, PackDef.DC);
            UnpackUtility.makeDecodeTables(table.Span, PackDef.NC + PackDef.DC, LDD, PackDef.LDC);
            UnpackUtility.makeDecodeTables(
                table.Span,
                PackDef.NC + PackDef.DC + PackDef.LDC,
                RD,
                PackDef.RC
            );

            table.Span.CopyTo(unpOldTable);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bitLengthArray);
            if (tableArray is not null)
            {
                ArrayPool<byte>.Shared.Return(tableArray);
            }
        }
    }

    private async ValueTask<bool> ReadEndOfBlockAsync(CancellationToken cancellationToken = default)
    {
        var BitField = GetBits();
        bool NewTable,
            NewFile = false;
        if ((BitField & 0x8000) != 0)
        {
            NewTable = true;
            AddBits(1);
        }
        else
        {
            NewFile = true;
            NewTable = (BitField & 0x4000) != 0;
            AddBits(2);
        }

        tablesRead = !NewTable;
        return !(
            NewFile || NewTable && !await ReadTablesAsync(cancellationToken).ConfigureAwait(false)
        );
    }

    private async ValueTask<bool> ReadVMCodeAsync(CancellationToken cancellationToken = default)
    {
        var FirstByte = GetBits() >> 8;
        AddBits(8);
        var Length = (FirstByte & 7) + 1;
        if (Length == 7)
        {
            Length = (GetBits() >> 8) + 7;
            AddBits(8);
        }
        else if (Length == 8)
        {
            Length = GetBits();
            AddBits(16);
        }

        var vmCode = new List<byte>();
        for (var I = 0; I < Length; I++)
        {
            if (
                inAddr >= readTop - 1
                && !await unpReadBufAsync(cancellationToken).ConfigureAwait(false)
                && I < Length - 1
            )
            {
                return false;
            }

            vmCode.Add((byte)(GetBits() >> 8));
            AddBits(8);
        }

        return AddVMCode(FirstByte, vmCode);
    }

    public async ValueTask<int> ReadCharAsync(CancellationToken cancellationToken = default)
    {
        if (inAddr > MAX_SIZE - 30)
        {
            await unpReadBufAsync(cancellationToken).ConfigureAwait(false);
        }

        return InBuf[inAddr++] & 0xff;
    }

    private async ValueTask<bool> ReadVMCodePPMAsync(CancellationToken cancellationToken = default)
    {
        var FirstByte = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
        if (FirstByte == -1)
        {
            return false;
        }

        var Length = (FirstByte & 7) + 1;
        if (Length == 7)
        {
            var B1 = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
            if (B1 == -1)
            {
                return false;
            }

            Length = B1 + 7;
        }
        else if (Length == 8)
        {
            var B1 = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
            if (B1 == -1)
            {
                return false;
            }

            var B2 = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
            if (B2 == -1)
            {
                return false;
            }

            Length = (B1 * 256) + B2;
        }

        var vmCode = new List<byte>();
        for (var I = 0; I < Length; I++)
        {
            var Ch = await ppm.DecodeCharAsync(cancellationToken).ConfigureAwait(false);
            if (Ch == -1)
            {
                return false;
            }

            vmCode.Add((byte)Ch);
        }

        return AddVMCode(FirstByte, vmCode);
    }
}
