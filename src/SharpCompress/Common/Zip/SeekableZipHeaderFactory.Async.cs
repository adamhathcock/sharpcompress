using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal sealed partial class SeekableZipHeaderFactory
{
    internal async IAsyncEnumerable<ZipHeader> ReadSeekableHeaderAsync(Stream stream)
    {
#if NET8_0_OR_GREATER
        await using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#else
        using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#endif

        await SeekBackToHeaderAsync(stream).ConfigureAwait(false);

        var eocd_location = stream.Position;
        var entry = new DirectoryEndHeader();
        await entry.Read(reader).ConfigureAwait(false);
        long prefixLength = 0;
        long declaredEntries = entry.TotalNumberOfEntries;

        if (entry.IsZip64)
        {
            _zip64 = true;

            // ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR should be before the EOCD. An end record
            // closer to the start of the stream than the locator's length has no room for it.
            if (eocd_location < ZIP64_EOCD_LENGTH + 4)
            {
                throw new ArchiveException("Failed to locate the Zip64 Directory Locator");
            }
            stream.Seek(eocd_location - ZIP64_EOCD_LENGTH - 4, SeekOrigin.Begin);
            uint zip64_locator = await reader.ReadUInt32Async().ConfigureAwait(false);
            if (zip64_locator != ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR)
            {
                throw new ArchiveException("Failed to locate the Zip64 Directory Locator");
            }

            var zip64Locator = new Zip64DirectoryEndLocatorHeader();
            await zip64Locator.Read(reader).ConfigureAwait(false);

            var zip64Location = await FindZip64DirectoryEndAsync(
                    stream,
                    zip64Locator.RelativeOffsetOfTheEndOfDirectoryRecord,
                    eocd_location
                )
                .ConfigureAwait(false);
            stream.Seek(zip64Location + 4, SeekOrigin.Begin);
            var zip64Entry = new Zip64DirectoryEndHeader();
            await zip64Entry.Read(reader).ConfigureAwait(false);
            declaredEntries = zip64Entry.TotalNumberOfEntries;
            if (zip64Entry.VolumeNumber == 0 && zip64Entry.FirstVolumeWithDirectory == 0)
            {
                prefixLength = await GetPrefixLengthAsync(
                        stream,
                        zip64Entry.DirectoryStartOffsetRelativeToDisk,
                        zip64Entry.DirectorySize,
                        zip64Location
                    )
                    .ConfigureAwait(false);
            }
            stream.Seek(
                zip64Entry.DirectoryStartOffsetRelativeToDisk + prefixLength,
                SeekOrigin.Begin
            );
        }
        else
        {
            if (entry.VolumeNumber == 0 && entry.FirstVolumeWithDirectory == 0)
            {
                prefixLength = await GetPrefixLengthAsync(
                        stream,
                        entry.DirectoryStartOffsetRelativeToDisk,
                        entry.DirectorySize,
                        eocd_location - 4
                    )
                    .ConfigureAwait(false);
            }
            stream.Seek(entry.DirectoryStartOffsetRelativeToDisk + prefixLength, SeekOrigin.Begin);
        }

        PrefixLength = prefixLength;
        var position = stream.Position;
        var foundDirectoryEntry = false;
        while (true)
        {
            stream.Position = position;
            var signature = await reader.ReadUInt32Async().ConfigureAwait(false);
            var nextHeader = await ReadHeader(signature, reader, _zip64).ConfigureAwait(false);

            if (nextHeader is null)
            {
                // The end record declares entries, but the directory offset does not lead to
                // any. Report it instead of returning an empty archive.
                if (!foundDirectoryEntry && declaredEntries > 0)
                {
                    throw new ArchiveException("Failed to locate the Zip central directory.");
                }
                yield break;
            }

            var nextPosition = stream.Position;
            if (nextPosition <= position)
            {
                throw new ArchiveException("ZIP central directory parsing did not advance.");
            }
            position = nextPosition;

            if (nextHeader is DirectoryEntryHeader entryHeader)
            {
                foundDirectoryEntry = true;
                //entry could be zero bytes so we need to know that.
                entryHeader.HasData = entryHeader.CompressedSize != 0;
                entryHeader.RelativeOffsetOfEntryHeader += prefixLength;
                yield return entryHeader;
            }
            else if (nextHeader is DirectoryEndHeader endHeader)
            {
                yield return endHeader;
            }
        }
    }

    // Data in front of the archive, as in a self-extracting archive or a zip appended to an
    // executable, moves every record by its length while the stored offsets stay relative to the
    // start of the zip data. Use the stored offsets when the directory is found there, otherwise
    // shift them by the gap between the end of the directory and the end records, as Info-ZIP does.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<long> GetPrefixLengthAsync(
        Stream stream,
        long directoryOffset,
        long directorySize,
        long directoryEnd
    )
    {
        var prefixLength = directoryEnd - directoryOffset - directorySize;
        if (
            prefixLength <= 0
            || await IsDirectoryStartAsync(stream, directoryOffset).ConfigureAwait(false)
            || !await IsDirectoryStartAsync(stream, directoryOffset + prefixLength)
                .ConfigureAwait(false)
        )
        {
            return 0;
        }
        return prefixLength;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<bool> IsDirectoryStartAsync(Stream stream, long position)
    {
        var signature = await ReadSignatureAsync(stream, position).ConfigureAwait(false);
        // An archive without entries has the end records where the directory would start.
        return signature == DIRECTORY_START_HEADER_BYTES
            || signature == DIRECTORY_END_HEADER_BYTES
            || signature == ZIP64_END_OF_CENTRAL_DIRECTORY;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<long> FindZip64DirectoryEndAsync(
        Stream stream,
        long recordedOffset,
        long eocdLocation
    )
    {
        if (
            await ReadSignatureAsync(stream, recordedOffset).ConfigureAwait(false)
            == ZIP64_END_OF_CENTRAL_DIRECTORY
        )
        {
            return recordedOffset;
        }

        // With data in front of the archive the recorded offset is off by its length; the record
        // without extensible data sits directly before the locator.
        var adjacent = eocdLocation - 4 - ZIP64_EOCD_LENGTH - ZIP64_EOCD_RECORD_LENGTH;
        if (
            await ReadSignatureAsync(stream, adjacent).ConfigureAwait(false)
            == ZIP64_END_OF_CENTRAL_DIRECTORY
        )
        {
            return adjacent;
        }

        throw new ArchiveException("Failed to locate the Zip64 Header");
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask<uint?> ReadSignatureAsync(Stream stream, long position)
    {
        if (position < 0 || position > stream.Length - 4)
        {
            return null;
        }

        stream.Seek(position, SeekOrigin.Begin);
        var buffer = new byte[4];
        await stream.ReadExactAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
        return BinaryPrimitives.ReadUInt32LittleEndian(buffer);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private static async ValueTask SeekBackToHeaderAsync(Stream stream)
    {
        var searchLength = (int)Math.Min(stream.Length, MAX_SEARCH_LENGTH_FOR_EOCD);
        if (searchLength < MINIMUM_EOCD_LENGTH)
        {
            throw new ArchiveException(
                "Could not find Zip file Directory at the end of the file. File may be corrupted."
            );
        }

        // ZIPs without an archive comment need only the fixed-size end record.
        for (var length = MINIMUM_EOCD_LENGTH; ; length = searchLength)
        {
            stream.Seek(-length, SeekOrigin.End);
            var buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                await stream.ReadExactAsync(buffer, 0, length).ConfigureAwait(false);
                var offset = buffer.AsSpan(0, length).LastIndexOf(DirectoryEndSignature);
                if (offset >= 0)
                {
                    stream.Seek(offset + DirectoryEndSignature.Length - length, SeekOrigin.End);
                    return;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (length == searchLength)
            {
                throw new ArchiveException("Failed to locate the Zip Header");
            }
        }
    }

    internal async ValueTask<LocalEntryHeader> GetLocalHeaderAsync(
        Stream stream,
        DirectoryEntryHeader directoryEntryHeader
    )
    {
        stream.Seek(directoryEntryHeader.RelativeOffsetOfEntryHeader, SeekOrigin.Begin);
#if NET8_0_OR_GREATER
        await using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#else
        using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#endif
        var signature = await reader.ReadUInt32Async().ConfigureAwait(false);
        if (signature != ENTRY_HEADER_BYTES)
        {
            throw new ArchiveOperationException();
        }

        // Sizes written to a data descriptor are only known from the central directory and are
        // needed before the encryption header is loaded.
        var localEntryHeader = await ReadLocalHeader(reader).ConfigureAwait(false);
        PopulateDirectoryEntryMetadata(localEntryHeader, directoryEntryHeader);
        await LoadHeaderAsync(localEntryHeader, stream).ConfigureAwait(false);
        return localEntryHeader;
    }

    internal async ValueTask<LocalEntryHeader> GetRawLocalHeaderAsync(
        Stream stream,
        DirectoryEntryHeader directoryEntryHeader
    )
    {
        stream.Seek(directoryEntryHeader.RelativeOffsetOfEntryHeader, SeekOrigin.Begin);
#if NET8_0_OR_GREATER
        await using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#else
        using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#endif
        var signature = await reader.ReadUInt32Async().ConfigureAwait(false);
        if (signature != ENTRY_HEADER_BYTES)
        {
            throw new ArchiveOperationException();
        }

        return await ReadLocalHeader(reader).ConfigureAwait(false);
    }
}
