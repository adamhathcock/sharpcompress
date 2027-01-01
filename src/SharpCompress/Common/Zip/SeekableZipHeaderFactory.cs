using System.Collections.Generic;
using System.IO;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip;

internal sealed partial class SeekableZipHeaderFactory : ZipHeaderFactory
{
    private const int MINIMUM_EOCD_LENGTH = 22;
    private const int ZIP64_EOCD_LENGTH = 20;
    private const int ZIP64_EOCD_RECORD_LENGTH = 56;

    // Comment may be within 64kb + structure 22 bytes
    private const int MAX_SEARCH_LENGTH_FOR_EOCD = 65557;
    private bool _zip64;
    internal long PrefixLength { get; private set; }

    private static readonly byte[] DirectoryEndSignature = { 0x50, 0x4b, 0x05, 0x06 };

    internal SeekableZipHeaderFactory(string? password, IArchiveEncoding archiveEncoding)
        : base(StreamingMode.Seekable, password, archiveEncoding) { }

    internal IEnumerable<ZipHeader> ReadSeekableHeader(Stream stream)
    {
        var reader = new BinaryReader(stream);

        SeekBackToHeader(stream);

        var eocd_location = stream.Position;
        var entry = new DirectoryEndHeader();
        entry.Read(reader);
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
            var zip64_locator = reader.ReadUInt32();
            if (zip64_locator != ZIP64_END_OF_CENTRAL_DIRECTORY_LOCATOR)
            {
                throw new ArchiveException("Failed to locate the Zip64 Directory Locator");
            }

            var zip64Locator = new Zip64DirectoryEndLocatorHeader();
            zip64Locator.Read(reader);

            var zip64Location = FindZip64DirectoryEnd(
                stream,
                zip64Locator.RelativeOffsetOfTheEndOfDirectoryRecord,
                eocd_location
            );
            stream.Seek(zip64Location + 4, SeekOrigin.Begin);
            var zip64Entry = new Zip64DirectoryEndHeader();
            zip64Entry.Read(reader);
            declaredEntries = zip64Entry.TotalNumberOfEntries;
            if (zip64Entry.VolumeNumber == 0 && zip64Entry.FirstVolumeWithDirectory == 0)
            {
                prefixLength = GetPrefixLength(
                    stream,
                    zip64Entry.DirectoryStartOffsetRelativeToDisk,
                    zip64Entry.DirectorySize,
                    zip64Location
                );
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
                prefixLength = GetPrefixLength(
                    stream,
                    entry.DirectoryStartOffsetRelativeToDisk,
                    entry.DirectorySize,
                    eocd_location - 4
                );
            }
            stream.Seek(entry.DirectoryStartOffsetRelativeToDisk + prefixLength, SeekOrigin.Begin);
        }

        PrefixLength = prefixLength;
        var position = stream.Position;
        var foundDirectoryEntry = false;
        while (true)
        {
            stream.Position = position;
            var signature = reader.ReadUInt32();
            var nextHeader = ReadHeader(signature, reader, _zip64);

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

    internal LocalEntryHeader GetLocalHeader(
        Stream stream,
        DirectoryEntryHeader directoryEntryHeader
    )
    {
        stream.Seek(directoryEntryHeader.RelativeOffsetOfEntryHeader, SeekOrigin.Begin);
        var reader = new BinaryReader(stream);
        var signature = reader.ReadUInt32();
        if (signature != ENTRY_HEADER_BYTES)
        {
            throw new ArchiveOperationException();
        }

        // Sizes written to a data descriptor are only known from the central directory and are
        // needed before the encryption header is loaded.
        var localEntryHeader = ReadLocalHeader(reader);
        PopulateDirectoryEntryMetadata(localEntryHeader, directoryEntryHeader);
        LoadHeader(localEntryHeader, stream);
        return localEntryHeader;
    }

    internal LocalEntryHeader GetRawLocalHeader(
        Stream stream,
        DirectoryEntryHeader directoryEntryHeader
    )
    {
        stream.Seek(directoryEntryHeader.RelativeOffsetOfEntryHeader, SeekOrigin.Begin);
        var reader = new BinaryReader(stream);
        var signature = reader.ReadUInt32();
        if (signature != ENTRY_HEADER_BYTES)
        {
            throw new ArchiveOperationException();
        }

        return ReadLocalHeader(reader);
    }

    private static void PopulateDirectoryEntryMetadata(
        LocalEntryHeader localEntryHeader,
        DirectoryEntryHeader directoryEntryHeader
    )
    {
        // populate fields only known from the DirectoryEntryHeader
        localEntryHeader.HasData = directoryEntryHeader.HasData;
        localEntryHeader.ExternalFileAttributes = directoryEntryHeader.ExternalFileAttributes;
        localEntryHeader.Comment = directoryEntryHeader.Comment;

        if (localEntryHeader.UsesDataDescriptor)
        {
            localEntryHeader.Crc = directoryEntryHeader.Crc;
            localEntryHeader.IsCrcAvailable = true;
            localEntryHeader.CompressedSize = directoryEntryHeader.CompressedSize;
            localEntryHeader.UncompressedSize = directoryEntryHeader.UncompressedSize;
        }
    }
}
