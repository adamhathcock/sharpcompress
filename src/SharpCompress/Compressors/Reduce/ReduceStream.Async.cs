using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Reduce;

public partial class ReduceStream
{
    public static async ValueTask<ReduceStream> CreateAsync(
        Stream inStr,
        long compsize,
        long unCompSize,
        int factor,
        CancellationToken cancellationToken = default
    )
    {
        var stream = new ReduceStream(inStr, compsize, unCompSize, factor);
        await stream.LoadNextByteTableAsync(cancellationToken).ConfigureAwait(false);
        return stream;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> RefillAsync(CancellationToken cancellationToken)
    {
        // Refill only when every previously fetched byte has been consumed.
        if (_inputExhausted || inByteCount == compressedSize)
        {
            _inputExhausted = true;
            return false;
        }
        var count =
            compressedSize < 0 ? 1 : (int)Math.Min(input.Length, compressedSize - inByteCount);
        inputLength = await inStream
            .ReadAsync(input, 0, count, cancellationToken)
            .ConfigureAwait(false);
        inputIndex = 0;
        _inputExhausted = inputLength == 0;
        return !_inputExhausted;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<byte> READBITSAsync(int nbits, CancellationToken cancellationToken)
    {
        if (nbits > bitBufferCount)
        {
            while (bitBufferCount <= 8 * (int)(4 - 1))
            {
                if (
                    inputIndex == inputLength
                    && !await RefillAsync(cancellationToken).ConfigureAwait(false)
                )
                {
                    break;
                }
                inByteCount++;
                bitBuffer |= (ulong)input[inputIndex++] << bitBufferCount;
                bitBufferCount += 8;
            }
        }
        byte zdest = (byte)(bitBuffer & (ulong)mask_bits[nbits]);
        bitBuffer >>= nbits;
        bitBufferCount -= nbits;
        return zdest;
    }

    private async ValueTask LoadNextByteTableAsync(CancellationToken cancellationToken)
    {
        nextByteTable = new byte[256][];
        for (int x = 255; x >= 0; x--)
        {
            byte Slen = await READBITSAsync(6, cancellationToken).ConfigureAwait(false);
            nextByteTable[x] = Slen == 0 ? Array.Empty<byte>() : new byte[Slen];
            for (int i = 0; i < Slen; i++)
            {
                nextByteTable[x][i] = await READBITSAsync(8, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<byte> GetNextByteAsync(CancellationToken cancellationToken)
    {
        if (nextByteTable[outByte].Length == 0)
        {
            outByte = await READBITSAsync(8, cancellationToken).ConfigureAwait(false);
            return outByte;
        }
        byte nextBit = await READBITSAsync(1, cancellationToken).ConfigureAwait(false);
        if (nextBit == 1)
        {
            outByte = await READBITSAsync(8, cancellationToken).ConfigureAwait(false);
            return outByte;
        }
        byte nextByteIndex = await READBITSAsync(
                bitCountTable[nextByteTable[outByte].Length],
                cancellationToken
            )
            .ConfigureAwait(false);
        if (nextByteIndex >= nextByteTable[outByte].Length)
        {
            throw new InvalidFormatException("ReduceStream: next byte table index out of range");
        }
        outByte = nextByteTable[outByte][nextByteIndex];
        return outByte;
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
                if (_inputExhausted && bitBufferCount <= 0)
                {
                    throw new InvalidFormatException(
                        "ReduceStream: compressed data exhausted before uncompressed size reached"
                    );
                }

                byte nextByte = await GetNextByteAsync(cancellationToken).ConfigureAwait(false);
                if (nextByte != RunLengthCode)
                {
                    buffer.Span[countIndex++] = nextByte;
                    windowsBuffer[windowIndex++] = nextByte;
                    outBytesCount++;
                    if (windowIndex == windowsBuffer.Length)
                    {
                        windowIndex = 0;
                    }

                    continue;
                }

                nextByte = await GetNextByteAsync(cancellationToken).ConfigureAwait(false);
                if (nextByte == 0)
                {
                    buffer.Span[countIndex++] = RunLengthCode;
                    windowsBuffer[windowIndex++] = RunLengthCode;
                    outBytesCount++;
                    if (windowIndex == windowsBuffer.Length)
                    {
                        windowIndex = 0;
                    }

                    continue;
                }

                int lengthDistanceByte = nextByte;
                length = lengthDistanceByte & lengthMask;
                if (length == lengthMask)
                {
                    length += await GetNextByteAsync(cancellationToken).ConfigureAwait(false);
                }
                length += 3;

                int distanceHighByte = (lengthDistanceByte << factor) & distanceMask;
                distance =
                    windowIndex
                    - (
                        distanceHighByte
                        + await GetNextByteAsync(cancellationToken).ConfigureAwait(false)
                        + 1
                    );

                distance &= windowsBuffer.Length - 1;
            }

            while (length != 0 && countIndex < count)
            {
                byte nextByte = windowsBuffer[distance++];
                buffer.Span[countIndex++] = nextByte;
                windowsBuffer[windowIndex++] = nextByte;
                outBytesCount++;

                if (distance == windowsBuffer.Length)
                {
                    distance = 0;
                }

                if (windowIndex == windowsBuffer.Length)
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
