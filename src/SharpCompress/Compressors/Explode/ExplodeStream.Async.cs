using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Explode;

public partial class ExplodeStream
{
    internal static async ValueTask<ExplodeStream> CreateAsync(
        Stream inStr,
        long compressedSize,
        long uncompressedSize,
        HeaderFlags generalPurposeBitFlag,
        CancellationToken cancellationToken = default
    )
    {
        var ex = new ExplodeStream(inStr, compressedSize, uncompressedSize, generalPurposeBitFlag);
        if (await ex.explode_SetTables_async(cancellationToken).ConfigureAwait(false) != 0)
        {
            throw new InvalidFormatException("ExplodeStream: invalid Huffman table data");
        }
        ex.explode_var_init();
        return ex;
    }

    private async ValueTask<int> get_tree_async(
        int[] arrBitLengths,
        int numberExpected,
        CancellationToken cancellationToken
    )
    {
        int inIndex = (await ReadSingleByteAsync(cancellationToken).ConfigureAwait(false)) + 1;
        int outIndex = 0;
        do
        {
            int nextByte = await ReadSingleByteAsync(cancellationToken).ConfigureAwait(false);
            int bitLengthOfCodes = (nextByte & 0xf) + 1;
            int numOfCodes = ((nextByte & 0xf0) >> 4) + 1;
            if (outIndex + numOfCodes > numberExpected)
            {
                return 4;
            }

            do
            {
                arrBitLengths[outIndex++] = bitLengthOfCodes;
            } while ((--numOfCodes) != 0);
        } while ((--inIndex) != 0);

        return outIndex != numberExpected ? 4 : 0;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadSingleByteAsync(CancellationToken cancellationToken)
    {
        if (
            inputIndex == inputLength
            && !await RefillAsync(cancellationToken).ConfigureAwait(false)
        )
        {
            return -1;
        }
        return input[inputIndex++];
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> RefillAsync(CancellationToken cancellationToken)
    {
        if (remainingInput == 0)
        {
            return false;
        }
        var count = remainingInput < 0 ? 1 : (int)Math.Min(input.Length, remainingInput);
        inputLength = await inStream
            .ReadAsync(input, 0, count, cancellationToken)
            .ConfigureAwait(false);
        inputIndex = 0;
        if (remainingInput > 0)
        {
            remainingInput -= inputLength;
        }
        return inputLength != 0;
    }

    private async ValueTask<int> explode_SetTables_async(CancellationToken cancellationToken)
    {
        int returnCode;
        int[] arrBitLengthsForCodes = new int[256];

        bitsForLiteralCodeTable = 0;
        bitsForLengthCodeTable = 7;
        bitsForDistanceCodeTable = (compressedSize) > 200000 ? 8 : 7;

        if ((generalPurposeBitFlag & HeaderFlags.Bit2) != 0)
        {
            bitsForLiteralCodeTable = 9;
            if (
                (
                    returnCode = await get_tree_async(arrBitLengthsForCodes, 256, cancellationToken)
                        .ConfigureAwait(false)
                ) != 0
            )
            {
                return returnCode;
            }

            if (
                (
                    returnCode = HuftTree.huftbuid(
                        arrBitLengthsForCodes,
                        256,
                        256,
                        [],
                        [],
                        out hufLiteralCodeTable,
                        ref bitsForLiteralCodeTable
                    )
                ) != 0
            )
            {
                return returnCode;
            }

            if (
                (
                    returnCode = await get_tree_async(arrBitLengthsForCodes, 64, cancellationToken)
                        .ConfigureAwait(false)
                ) != 0
            )
            {
                return returnCode;
            }

            if (
                (
                    returnCode = HuftTree.huftbuid(
                        arrBitLengthsForCodes,
                        64,
                        0,
                        cplen3,
                        extra,
                        out hufLengthCodeTable,
                        ref bitsForLengthCodeTable
                    )
                ) != 0
            )
            {
                return returnCode;
            }
        }
        else
        {
            if (
                (
                    returnCode = await get_tree_async(arrBitLengthsForCodes, 64, cancellationToken)
                        .ConfigureAwait(false)
                ) != 0
            )
            {
                return returnCode;
            }

            hufLiteralCodeTable = null;

            if (
                (
                    returnCode = HuftTree.huftbuid(
                        arrBitLengthsForCodes,
                        64,
                        0,
                        cplen2,
                        extra,
                        out hufLengthCodeTable,
                        ref bitsForLengthCodeTable
                    )
                ) != 0
            )
            {
                return returnCode;
            }
        }

        if (
            (
                returnCode = await get_tree_async(arrBitLengthsForCodes, 64, cancellationToken)
                    .ConfigureAwait(false)
            ) != 0
        )
        {
            return (int)returnCode;
        }

        if ((generalPurposeBitFlag & HeaderFlags.Bit1) != 0)
        {
            numOfUncodedLowerDistanceBits = 7;
            returnCode = HuftTree.huftbuid(
                arrBitLengthsForCodes,
                64,
                0,
                cpdist8,
                extra,
                out hufDistanceCodeTable,
                ref bitsForDistanceCodeTable
            );
        }
        else
        {
            numOfUncodedLowerDistanceBits = 6;
            returnCode = HuftTree.huftbuid(
                arrBitLengthsForCodes,
                64,
                0,
                cpdist4,
                extra,
                out hufDistanceCodeTable,
                ref bitsForDistanceCodeTable
            );
        }

        return returnCode;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask NeedBitsAsync(
        int numberOfBits,
        CancellationToken cancellationToken,
        bool lookahead = false
    )
    {
        while (bitBufferCount < numberOfBits)
        {
            int byteRead =
                inputIndex < inputLength
                    ? input[inputIndex++]
                    : await ReadSingleByteAsync(cancellationToken).ConfigureAwait(false);
            if (!AppendByte(byteRead, lookahead))
            {
                break;
            }
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<(int returnCode, huftNode huftPointer, int e)> DecodeHuftAsync(
        huftNode[] htab,
        int bits,
        uint mask,
        CancellationToken cancellationToken
    )
    {
        await NeedBitsAsync(bits, cancellationToken, lookahead: true).ConfigureAwait(false);

        int tabOffset = (int)(~bitBuffer & mask);
        var huftPointer = htab[tabOffset];

        while (true)
        {
            DumpBits(huftPointer.NumberOfBitsUsed);
            int e = huftPointer.NumberOfExtraBits;
            if (e <= 32)
            {
                return (0, huftPointer, e);
            }

            if (e == INVALID_CODE)
            {
                return (1, huftPointer, e);
            }

            e &= 31;
            await NeedBitsAsync(e, cancellationToken, lookahead: true).ConfigureAwait(false);

            tabOffset = (int)(~bitBuffer & mask_bits[e]);
            huftPointer = huftPointer.ChildNodes[tabOffset];
        }
    }

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) =>
        await ReadCoreAsync(buffer.AsMemory(offset, count), cancellationToken)
            .ConfigureAwait(false);

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadCoreAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var count = buffer.Length;
        int countIndex = 0;
        while (countIndex < count && outBytesCount < unCompressedSize)
        {
            if (length == 0)
            {
                await NeedBitsAsync(1, cancellationToken).ConfigureAwait(false);
                bool literal = (bitBuffer & 1) == 1;
                DumpBits(1);

                huftNode huftPointer;
                int extraBitLength;
                if (literal)
                {
                    byte nextByte;
                    if (hufLiteralCodeTable != null)
                    {
                        var literalResult = await DecodeHuftAsync(
                                hufLiteralCodeTable,
                                bitsForLiteralCodeTable,
                                maskForLiteralCodeTable,
                                cancellationToken
                            )
                            .ConfigureAwait(false);

                        if (literalResult.returnCode != 0)
                        {
                            throw new InvalidFormatException("Error decoding literal value");
                        }

                        huftPointer = literalResult.huftPointer;
                        nextByte = (byte)huftPointer.Value;
                    }
                    else
                    {
                        await NeedBitsAsync(8, cancellationToken).ConfigureAwait(false);
                        nextByte = (byte)bitBuffer;
                        DumpBits(8);
                    }

                    buffer.Span[countIndex++] = nextByte;
                    windowsBuffer[windowIndex++] = nextByte;
                    outBytesCount++;

                    if (windowIndex == WSIZE)
                    {
                        windowIndex = 0;
                    }

                    continue;
                }

                await NeedBitsAsync(numOfUncodedLowerDistanceBits, cancellationToken)
                    .ConfigureAwait(false);
                distance = (int)(bitBuffer & maskForDistanceLowBits);
                DumpBits(numOfUncodedLowerDistanceBits);

                var distanceResult = await DecodeHuftAsync(
                        hufDistanceCodeTable,
                        bitsForDistanceCodeTable,
                        maskForDistanceCodeTable,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (distanceResult.returnCode != 0)
                {
                    throw new InvalidFormatException("Error decoding distance high bits");
                }

                huftPointer = distanceResult.huftPointer;
                distance = windowIndex - (distance + huftPointer.Value);

                var lengthResult = await DecodeHuftAsync(
                        hufLengthCodeTable,
                        bitsForLengthCodeTable,
                        maskForLengthCodeTable,
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                if (lengthResult.returnCode != 0)
                {
                    throw new InvalidFormatException("Error decoding coded length");
                }

                huftPointer = lengthResult.huftPointer;
                extraBitLength = lengthResult.e;
                int matchLength = huftPointer.Value;
                if (extraBitLength != 0)
                {
                    await NeedBitsAsync(8, cancellationToken).ConfigureAwait(false);
                    matchLength += (int)(bitBuffer & 0xff);
                    DumpBits(8);
                }

                length = matchLength;
                if (length > (unCompressedSize - outBytesCount))
                {
                    length = (int)(unCompressedSize - outBytesCount);
                }

                distance &= WSIZE - 1;
            }

            while (length != 0 && countIndex < count)
            {
                byte nextByte = windowsBuffer[distance++];
                buffer.Span[countIndex++] = nextByte;
                windowsBuffer[windowIndex++] = nextByte;
                outBytesCount++;

                if (distance == WSIZE)
                {
                    distance = 0;
                }

                if (windowIndex == WSIZE)
                {
                    windowIndex = 0;
                }

                length--;
            }
        }

        return countIndex;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || outBytesCount >= unCompressedSize)
        {
            return 0;
        }

        return await ReadCoreAsync(buffer, cancellationToken).ConfigureAwait(false);
    }
#endif
}
