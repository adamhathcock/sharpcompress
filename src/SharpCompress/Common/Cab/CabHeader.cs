using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Cab;

internal enum CabCompressionMethod
{
    None = 0,
    MsZip = 1,
    Quantum = 2,
    Lzx = 3,
}

/// <summary>
/// A run of data blocks that are compressed as one stream and hold one or more files.
/// </summary>
internal sealed record CabFolder(
    uint DataOffset,
    ushort BlockCount,
    CabCompressionMethod Method,
    int WindowBits,
    byte BlockReserveSize
);

/// <summary>
/// The CFHEADER, CFFOLDER and CFFILE records at the start of a cabinet.
/// </summary>
internal sealed partial class CabHeader
{
    internal const int SignatureSize = 8;

    private const int HeaderSize = 36;
    private const int FolderSize = 8;
    private const int FileSize = 16;
    private const int MaxStringLength = 1024;

    private const int HasPreviousCabinet = 1;
    private const int HasNextCabinet = 2;
    private const int HasReserve = 4;

    private const ushort ContinuedFromPrevious = 0xFFFD;
    private const ushort ContinuedToNext = 0xFFFE;
    private const ushort ContinuedPreviousAndNext = 0xFFFF;

    private CabHeader(bool isFirstVolume, bool isMultiVolume, List<CabFileHeader> files)
    {
        IsFirstVolume = isFirstVolume;
        IsMultiVolume = isMultiVolume;
        Files = files;
    }

    internal bool IsFirstVolume { get; }

    internal bool IsMultiVolume { get; }

    /// <summary>
    /// The files in the order of their data.
    /// </summary>
    internal IReadOnlyList<CabFileHeader> Files { get; }

    // "MSCF" and a reserved field that is always zero.
    internal static bool IsSignature(byte[] bytes) =>
        bytes.AsSpan(0, SignatureSize).SequenceEqual("MSCF\0\0\0\0"u8);

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal static async ValueTask<CabHeader> ReadAsync(
        CabInput input,
        IArchiveEncoding encoding,
        CancellationToken cancellationToken
    )
    {
        var buffer = new byte[MaxStringLength];
        await input.ReadExactAsync(buffer, HeaderSize, cancellationToken).ConfigureAwait(false);
        if (!IsSignature(buffer))
        {
            throw new InvalidFormatException("Not a cabinet file (wrong signature).");
        }
        var dataOffset = UInt32At(buffer, 8);
        var filesOffset = UInt32At(buffer, 16);
        var majorVersion = buffer[25];
        var folderCount = UInt16At(buffer, 26);
        var fileCount = UInt16At(buffer, 28);
        var flags = UInt16At(buffer, 30);
        if (majorVersion != 1)
        {
            throw new InvalidFormatException($"Unknown cabinet version {majorVersion}.");
        }

        byte folderReserve = 0;
        byte blockReserve = 0;
        if ((flags & HasReserve) != 0)
        {
            await input.ReadExactAsync(buffer, 4, cancellationToken).ConfigureAwait(false);
            var headerReserve = new byte[UInt16At(buffer, 0)];
            folderReserve = buffer[2];
            blockReserve = buffer[3];
            await input
                .ReadExactAsync(headerReserve, headerReserve.Length, cancellationToken)
                .ConfigureAwait(false);
        }

        // The file name and the disk label of each neighbouring cabinet.
        var strings =
            ((flags & HasPreviousCabinet) != 0 ? 2 : 0) + ((flags & HasNextCabinet) != 0 ? 2 : 0);
        for (var i = 0; i < strings; i++)
        {
            await input
                .ReadStringAsync(buffer, filesOffset, cancellationToken)
                .ConfigureAwait(false);
        }

        var folders = new CabFolder[folderCount];
        for (var i = 0; i < folders.Length; i++)
        {
            await input
                .ReadExactAsync(buffer, FolderSize + folderReserve, cancellationToken)
                .ConfigureAwait(false);
            folders[i] = new CabFolder(
                UInt32At(buffer, 0),
                UInt16At(buffer, 4),
                (CabCompressionMethod)(UInt16At(buffer, 6) & 0xF),
                (UInt16At(buffer, 6) >> 8) & 0x1F,
                blockReserve
            );
            if (folders[i].BlockCount > 0)
            {
                dataOffset = Math.Min(dataOffset, folders[i].DataOffset);
            }
        }

        await input.SkipToAsync(filesOffset, cancellationToken).ConfigureAwait(false);
        var files = new List<CabFileHeader>(fileCount);
        var sorted = true;
        for (var i = 0; i < fileCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await input.ReadExactAsync(buffer, FileSize, cancellationToken).ConfigureAwait(false);
            var size = UInt32At(buffer, 0);
            var offset = UInt32At(buffer, 4);
            var folderIndex = UInt16At(buffer, 8);
            var date = UInt16At(buffer, 10);
            var time = UInt16At(buffer, 12);
            var attributes = UInt16At(buffer, 14);
            var nameLength = await input
                .ReadStringAsync(buffer, dataOffset, cancellationToken)
                .ConfigureAwait(false);

            var fromPrevious = IsContinuedFromPrevious(folderIndex);
            var toNext = IsContinuedToNext(folderIndex);
            var index =
                fromPrevious ? 0
                : toNext ? folders.Length - 1
                : folderIndex;
            if (index < 0 || index >= folders.Length)
            {
                throw new InvalidFormatException("A file refers to a missing cabinet folder.");
            }
            files.Add(
                new CabFileHeader(
                    CabFileHeader.DecodeName(buffer, nameLength, attributes, encoding),
                    size,
                    offset,
                    folders[index],
                    Utility.DosDateToDateTime(date, time, useFallback: false),
                    attributes,
                    fromPrevious,
                    toNext,
                    i
                )
            );
            if (sorted && i > 0 && CompareFiles(files[i - 1], files[i]) > 0)
            {
                sorted = false;
            }
        }

        // Cabinets are read forward only, so the entries have to follow the order of the data.
        if (!sorted)
        {
            files.Sort(CompareFiles);
        }
        return new CabHeader(
            (flags & HasPreviousCabinet) == 0,
            (flags & (HasPreviousCabinet | HasNextCabinet)) != 0,
            files
        );
    }

    // List.Sort is unstable; keep aliases in their original table order.
    private static int CompareFiles(CabFileHeader a, CabFileHeader b) =>
        (a.Folder.DataOffset, a.Offset, a.Size, a.Index).CompareTo(
            (b.Folder.DataOffset, b.Offset, b.Size, b.Index)
        );

    private static bool IsContinuedFromPrevious(ushort folderIndex) =>
        folderIndex is ContinuedFromPrevious or ContinuedPreviousAndNext;

    private static bool IsContinuedToNext(ushort folderIndex) =>
        folderIndex is ContinuedToNext or ContinuedPreviousAndNext;

    private static ushort UInt16At(byte[] buffer, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset));

    private static uint UInt32At(byte[] buffer, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));
}
