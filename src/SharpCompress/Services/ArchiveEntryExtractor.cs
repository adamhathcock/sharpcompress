using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Pure.DI;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SharpCompress.Services;

// Destination streams are borrowed, not owned by the reusable extraction service.
[GenerateInterface(asInternal: true)]
internal sealed partial class ArchiveEntryExtractor : IArchiveEntryExtractor
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion(PreserveProgress = true)]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask WriteToAsync(
        IArchiveEntry archiveEntry,
        Stream streamToWriteTo,
        int? bufferSize,
        ExtractionOptions? options = null,
        IProgress<ProgressReport>? progress = null,
        ExtractionBudget? budget = null,
        CancellationToken cancellationToken = default
    )
    {
        budget ??= ExtractionBudget.Create(options);
        if (archiveEntry.IsDirectory)
        {
            throw new ExtractionException("Entry is a file directory and cannot be extracted.");
        }

#if SYNC_ONLY
        using var entryStream = archiveEntry.OpenEntryStream();
#else
        var entryStream = await archiveEntry
            .OpenEntryStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var entryStreamScope = entryStream.DisposeAsyncScope().ConfigureAwait(false);
#endif
        var checkedStream = options is null
            ? entryStream
            : IEntryExtensions.WrapWithChecksumValidation(archiveEntry, entryStream, options);
        var sourceStream = ExtractionStreamHelper.WrapWithProgress(
            checkedStream,
            archiveEntry,
            progress
        );
        var actualBufferSize = bufferSize ?? Constants.BufferSize;
        if (budget is null)
        {
            await sourceStream
                .CopyToAsync(streamToWriteTo, actualBufferSize, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await budget
                .CopyToAsync(
                    sourceStream,
                    streamToWriteTo,
                    actualBufferSize,
                    null,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }
}
