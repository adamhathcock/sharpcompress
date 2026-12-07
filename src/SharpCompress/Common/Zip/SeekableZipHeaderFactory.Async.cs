using System;
using System.Buffers;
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

        if (entry.IsZip64)
        {
            _zip64 = true;

            // ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR should be before the EOCD
            stream.Seek(eocd_location - ZIP64_EOCD_LENGTH - 4, SeekOrigin.Begin);
            uint zip64_locator = await reader.ReadUInt32Async().ConfigureAwait(false);
            if (zip64_locator != ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR)
            {
                throw new ArchiveException("Failed to locate the Zip64 Directory Locator");
            }

            var zip64Locator = new Zip64DirectoryEndLocatorHeader();
            await zip64Locator.Read(reader).ConfigureAwait(false);

            stream.Seek(zip64Locator.RelativeOffsetOfTheEndOfDirectoryRecord, SeekOrigin.Begin);
            var zip64Signature = await reader.ReadUInt32Async().ConfigureAwait(false);
            if (zip64Signature != ZIP64_END_OF_CENTRAL_DIRECTORY)
            {
                throw new ArchiveException("Failed to locate the Zip64 Header");
            }

            var zip64Entry = new Zip64DirectoryEndHeader();
            await zip64Entry.Read(reader).ConfigureAwait(false);
            stream.Seek(zip64Entry.DirectoryStartOffsetRelativeToDisk, SeekOrigin.Begin);
        }
        else
        {
            stream.Seek(entry.DirectoryStartOffsetRelativeToDisk, SeekOrigin.Begin);
        }

        var position = stream.Position;
        while (true)
        {
            stream.Position = position;
            var signature = await reader.ReadUInt32Async().ConfigureAwait(false);
            var nextHeader = await ReadHeader(signature, reader, _zip64).ConfigureAwait(false);

            if (nextHeader is null)
            {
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
                //entry could be zero bytes so we need to know that.
                entryHeader.HasData = entryHeader.CompressedSize != 0;
                yield return entryHeader;
            }
            else if (nextHeader is DirectoryEndHeader endHeader)
            {
                yield return endHeader;
            }
        }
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
