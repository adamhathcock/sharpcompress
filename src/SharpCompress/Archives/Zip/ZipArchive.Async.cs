using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Options;
using SharpCompress.Common.Zip;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;

namespace SharpCompress.Archives.Zip;

public partial class ZipArchive
{
    protected override async IAsyncEnumerable<ZipArchiveEntry> LoadEntriesAsync(
        IAsyncEnumerable<ZipVolume> volumes
    )
    {
        var vols = await volumes.ToListAsync().ConfigureAwait(false);
        var volsArray = vols.ToArray();
        var openIndependentInput = GetIndependentInput(volsArray);

        await foreach (
            var h in headerFactory.NotNull().ReadSeekableHeaderAsync(volsArray.Last().Stream)
        )
        {
            if (h != null)
            {
                switch (h.ZipHeaderType)
                {
                    case ZipHeaderType.DirectoryEntry:
                        {
                            var deh = (DirectoryEntryHeader)h;
                            var disk = GetVolumeIndex(deh, volsArray.Length);
                            Stream s;
                            if (
                                deh.RelativeOffsetOfEntryHeader + deh.CompressedSize
                                > volsArray[disk].Stream.Length
                            )
                            {
                                var v = volsArray.Skip(disk).ToArray();
                                s = new SourceStream(
                                    v[0].Stream,
                                    i => i < v.Length ? v[i].Stream : null,
                                    ReaderOptions.ForExternalStream
                                );
                            }
                            else
                            {
                                s = volsArray[disk].Stream;
                            }

                            yield return new ZipArchiveEntry(
                                this,
                                new SeekableZipFilePart(
                                    headerFactory.NotNull(),
                                    deh,
                                    s,
                                    // Share one cache even when entries span multiple volumes.
                                    volsArray[0].GetProviders(deh),
                                    openIndependentInput
                                ),
                                ReaderOptions
                            );
                        }
                        break;
                    case ZipHeaderType.DirectoryEnd:
                    {
                        var bytes = ((DirectoryEndHeader)h).Comment ?? Array.Empty<byte>();
                        archiveComment = ReaderOptions.ArchiveEncoding.Decode(bytes);
                        volsArray.Last().Comment = archiveComment;
                        yield break;
                    }
                }
            }
        }
    }

    protected override async ValueTask SaveToAsync(
        Stream stream,
        ZipWriterOptions options,
        IAsyncEnumerable<ZipArchiveEntry> oldEntries,
        IEnumerable<ZipArchiveEntry> newEntries,
        CancellationToken cancellationToken = default
    )
    {
        await using var writer = new ZipWriter(stream, options);
        await foreach (
            var entry in oldEntries.WithCancellation(cancellationToken).ConfigureAwait(false)
        )
        {
            if (entry.IsDirectory)
            {
                await writer
                    .WriteDirectoryEntryAsync(
                        entry.Key.NotNull("Entry Key is null"),
                        CreateEntryOptions(entry),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            else
            {
                var entryStream = await entry
                    .OpenEntryStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                await using var entryStreamScope = entryStream
                    .DisposeAsyncScope()
                    .ConfigureAwait(false);
                await writer
                    .WriteAsync(
                        entry.Key.NotNull("Entry Key is null"),
                        entryStream,
                        CreateEntryOptions(entry),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
        foreach (var entry in newEntries)
        {
            if (entry.IsDirectory)
            {
                await writer
                    .WriteDirectoryEntryAsync(
                        entry.Key.NotNull("Entry Key is null"),
                        CreateEntryOptions(entry),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            else
            {
                var entryStream = await entry
                    .OpenEntryStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                await using var entryStreamScope = entryStream
                    .DisposeAsyncScope()
                    .ConfigureAwait(false);
                await writer
                    .WriteAsync(
                        entry.Key.NotNull("Entry Key is null"),
                        entryStream,
                        CreateEntryOptions(entry),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
        if (options.ArchiveComment is null)
        {
            writer.SetArchiveComment(archiveComment);
        }
    }
}
