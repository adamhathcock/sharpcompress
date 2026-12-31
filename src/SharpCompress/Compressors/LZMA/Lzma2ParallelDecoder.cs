using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;
#if !LEGACY_DOTNET
using Microsoft.Win32.SafeHandles;
#endif

namespace SharpCompress.Compressors.LZMA;

/// <summary>
/// A contiguous run of one or more independent LZMA2 chunks that can be decoded without any
/// state (dictionary / range-coder) carried over from a preceding chunk.
/// </summary>
internal readonly record struct Lzma2Block(
    long PackOffset,
    long PackLen,
    long UnpackOffset,
    long UnpackLen
);

/// <summary>
/// Splits a single LZMA2-coded stream into independently-decodable blocks and decodes them
/// concurrently. The block-splitting strategy mirrors 7-Zip's own multi-threaded LZMA2 decoder
/// (see the reference 7-Zip C source, Lzma2DecMt.c / MtDec.c): independent restart points
/// (LZMA2 control byte 0x01, or 0xE0-0xFF) are candidate block boundaries, but consecutive
/// restart segments are merged together until the accumulated block reaches at least
/// <see cref="MinBlockSize"/> decoded bytes -- 7-Zip's own comment for this is "we decode small
/// blocks in one thread" -- to avoid parallelization overhead for tiny fragments. Merging also
/// stops once a block would exceed <see cref="MaxBlockSize"/>, matching 7-Zip's outBlockMax
/// default (Lzma2DecMtProps_Init: 1&lt;&lt;28 / 256MB).
/// </summary>
internal static partial class Lzma2ParallelDecoder
{
    // 7-Zip Lzma2DecMt.c (block-parse loop): "we decode small blocks in one thread" --
    // if (t->dec.decoder.dicPos >= (1 << 14)) break;
    internal const int MinBlockSize = 1 << 14;

    // 7-Zip Lzma2DecMt.c: Lzma2DecMtProps_Init -> p->outBlockMax = 1 << 28
    internal const long MaxBlockSize = 1 << 28;

    // 7-Zip MtDec.h: #define MTDEC_THREADS_MAX 32
    internal const int MaxThreads = 32;

    // With a single available core there is nothing to gain from splitting work across threads.
    internal static int GetThreads(bool enableParallelism) =>
        enableParallelism ? Math.Min(Environment.ProcessorCount, MaxThreads) : 1;

    // Bound each worker's transient buffers independently of the compressed block size.
    internal const int BlockInputBufferSize = 1 << 16;
    internal const int BlockOutputBufferSize = 1 << 20;

    // Control byte, two sizes of two bytes and the properties byte.
    private const int MaxChunkHeaderSize = 6;

    /// <summary>
    /// Header-only walk of the LZMA2 chunk stream (no LZMA decoding) that locates every
    /// independent restart point and merges adjacent segments into blocks using the same size
    /// thresholds 7-Zip's own MT decoder uses. Returns null if the stream doesn't parse as
    /// well-formed LZMA2 or the parsed total doesn't match <paramref name="unpackSize"/>; callers
    /// should fall back to ordinary sequential decoding in that case.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal static async ValueTask<List<Lzma2Block>?> TryScanBlocksAsync(
        Stream packStream,
        long packStart,
        long packSize,
        long unpackSize,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var blocks = new List<Lzma2Block>();
            long packPos = 0;
            long unpackPos = 0;

            var blockPackStart = 0L;
            var blockUnpackStart = 0L;
            var blockUnpackSize = 0L;
            var blockHasContent = false;

            var header = new byte[MaxChunkHeaderSize];

            while (packPos < packSize)
            {
                var chunkPackStart = packPos;
                // One read gets the longest header. It can include the start of the payload.
                var headerSize = (int)Math.Min(MaxChunkHeaderSize, packSize - packPos);
                packStream.Position = packStart + packPos;
                await packStream
                    .ReadExactAsync(header, 0, headerSize, cancellationToken)
                    .ConfigureAwait(false);

                var control = header[0];
                if (control == 0)
                {
                    packPos++;
                    break; // end-of-stream marker
                }

                long chunkUnpackSize;
                long chunkPackPayload;
                bool isRestart;

                if (control < 0x80)
                {
                    // 0x01 = uncompressed chunk + dictionary reset, 0x02 = uncompressed, no reset
                    if (control > 2 || headerSize < 3)
                    {
                        return null; // not a recognized LZMA2 control byte
                    }
                    packPos += 3;
                    chunkUnpackSize = ((header[1] << 8) | header[2]) + 1;
                    chunkPackPayload = chunkUnpackSize;
                    isRestart = control == 1;
                }
                else
                {
                    // 0x80-0xFF = compressed chunk; bit layout: 1uuuuu, u = high bits of unpack size
                    // 0xC0-0xFF (new-props flag, bits 6-5 = 1x) carries one extra properties byte
                    // right after the 4 size-field bytes, before the compressed payload begins.
                    var chunkHeaderSize = control >= 0xC0 ? 6 : 5;
                    if (headerSize < chunkHeaderSize)
                    {
                        return null;
                    }
                    packPos += chunkHeaderSize;
                    chunkUnpackSize =
                        (long)(((control & 0x1F) << 16) | (header[1] << 8) | header[2]) + 1;
                    chunkPackPayload = ((header[3] << 8) | header[4]) + 1;
                    // 0xA0-0xBF state reset, 0xC0-0xDF state reset + new props, 0xE0-0xFF also
                    // resets the dictionary -- only a dictionary reset is an independent restart.
                    isRestart = control >= 0xE0;
                }

                if (
                    isRestart
                    && blockHasContent
                    && (
                        blockUnpackSize >= MinBlockSize
                        || blockUnpackSize + chunkUnpackSize > MaxBlockSize
                    )
                )
                {
                    blocks.Add(
                        new Lzma2Block(
                            blockPackStart,
                            chunkPackStart - blockPackStart,
                            blockUnpackStart,
                            blockUnpackSize
                        )
                    );
                    blockPackStart = chunkPackStart;
                    blockUnpackStart = unpackPos;
                    blockUnpackSize = 0;
                    blockHasContent = false;
                }

                packPos += chunkPackPayload;
                if (packPos > packSize)
                {
                    return null; // chunk claims more pack bytes than the folder actually has
                }
                unpackPos += chunkUnpackSize;
                blockUnpackSize += chunkUnpackSize;
                blockHasContent = true;
            }

            if (unpackPos != unpackSize || packPos != packSize)
            {
                return null; // scan didn't land on the expected totals -- don't trust it
            }

            if (blockHasContent)
            {
                blocks.Add(
                    new Lzma2Block(
                        blockPackStart,
                        packPos - blockPackStart,
                        blockUnpackStart,
                        blockUnpackSize
                    )
                );
            }

            return blocks;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

#if !LEGACY_DOTNET
    /// <summary>
    /// Decodes every block concurrently, reading packed bytes positionally from
    /// <paramref name="inputHandle"/> and writing decoded bytes positionally to
    /// <paramref name="outputHandle"/>. Both handles must support positional (random) access
    /// since blocks complete out of order across threads.
    /// </summary>
    internal static void DecodeBlocksParallel(
        SafeFileHandle inputHandle,
        byte[] lzma2Props,
        long packStart,
        IReadOnlyList<Lzma2Block> blocks,
        SafeFileHandle outputHandle,
        int maxDegreeOfParallelism
    ) =>
        DecodeBlocksParallel(
            inputHandle,
            lzma2Props,
            packStart,
            blocks,
            outputHandle,
            maxDegreeOfParallelism,
            ArrayPool<byte>.Shared
        );

    internal static void DecodeBlocksParallel(
        SafeFileHandle inputHandle,
        byte[] lzma2Props,
        long packStart,
        IReadOnlyList<Lzma2Block> blocks,
        SafeFileHandle outputHandle,
        int maxDegreeOfParallelism,
        ArrayPool<byte> bufferPool
    )
    {
        ThrowHelper.ThrowIfNull(bufferPool);

        // Reject folder-wide properties here, not inside workers where Parallel
        // would wrap the format exception in AggregateException.
        LzmaStream.GetLzma2DictionarySize(lzma2Props[0]);
        Parallel.ForEach(
            blocks,
            new ParallelOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism },
            block =>
                DecodeBlock(inputHandle, lzma2Props, packStart, block, outputHandle, bufferPool)
        );
    }

    /// <summary>
    /// As <see cref="DecodeBlocksParallel(SafeFileHandle, byte[], long, IReadOnlyList{Lzma2Block}, SafeFileHandle, int)"/>,
    /// but throws the first failure itself, not an <see cref="AggregateException"/>.
    /// </summary>
    internal static async ValueTask DecodeBlocksParallelAsync(
        SafeFileHandle inputHandle,
        byte[] lzma2Props,
        long packStart,
        IReadOnlyList<Lzma2Block> blocks,
        SafeFileHandle outputHandle,
        int maxDegreeOfParallelism,
        CancellationToken cancellationToken
    )
    {
        LzmaStream.GetLzma2DictionarySize(lzma2Props[0]);
        await Parallel
            .ForEachAsync(
                blocks,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxDegreeOfParallelism,
                    CancellationToken = cancellationToken,
                },
                (block, workerToken) =>
                    DecodeBlockAsync(
                        inputHandle,
                        lzma2Props,
                        packStart,
                        block,
                        outputHandle,
                        ArrayPool<byte>.Shared,
                        workerToken
                    )
            )
            .ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask DecodeBlockAsync(
        SafeFileHandle inputHandle,
        byte[] lzma2Props,
        long packStart,
        Lzma2Block block,
        SafeFileHandle outputHandle,
        ArrayPool<byte> bufferPool,
        CancellationToken cancellationToken
    )
    {
        using var packStream = new RandomAccessStream(
            inputHandle,
            checked(packStart + block.PackOffset),
            block.PackLen,
            BlockInputBufferSize,
            bufferPool
        );
        using var lzma = await LzmaStream
            .CreateAsync(lzma2Props, packStream, block.PackLen, block.UnpackLen, leaveOpen: true)
            .ConfigureAwait(false);

        var bufferSize = checked(
            (int)Math.Min(Math.Max(block.UnpackLen, 1), BlockOutputBufferSize)
        );
        var buffer = bufferPool.Rent(bufferSize);
        try
        {
            long total = 0;
            while (total < block.UnpackLen)
            {
                var toRead = (int)Math.Min(bufferSize, block.UnpackLen - total);
                var read = await lzma.ReadAsync(buffer, 0, toRead, cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new EndOfStreamException(
                        $"LZMA2 block at unpack offset {block.UnpackOffset:N0} ended early after {total:N0}/{block.UnpackLen:N0} bytes."
                    );
                }
                await RandomAccess
                    .WriteAsync(
                        outputHandle,
                        buffer.AsMemory(0, read),
                        checked(block.UnpackOffset + total),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                total += read;
            }
        }
        finally
        {
            bufferPool.Return(buffer, clearArray: true);
        }
    }
#endif
}
