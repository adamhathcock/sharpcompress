using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace SharpCompress.Services;

internal sealed partial class ArchiveEntryExtractor
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public async ValueTask WriteToDirectoryAsync(
        IArchiveEntry entry,
        string destinationDirectory,
        ExtractionOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        var budget = ExtractionBudget.Create(options);
        await entry
            .WriteEntryToDirectoryAsync(
                destinationDirectory,
                options,
                async (path, ct) =>
                    await WriteToFileAsync(entry, path, options, budget, ct).ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public async ValueTask WriteToFileAsync(
        IArchiveEntry entry,
        string destinationFileName,
        ExtractionOptions? options = null,
        ExtractionBudget? budget = null,
        CancellationToken cancellationToken = default
    )
    {
        budget ??= ExtractionBudget.Create(options);
        options ??= new ExtractionOptions();
        await entry
            .WriteEntryToFileAsync(
                destinationFileName,
                options,
                async (x, fm, ct) =>
                {
#if SYNC_ONLY
                    using var fs = ArchiveFile.OpenExtraction(x, options, fm);
#else
                    ct.ThrowIfCancellationRequested();
                    var fs = ArchiveFile.OpenExtraction(x, options, fm, asynchronous: true);
                    await using var scope = fs.DisposeAsyncScope().ConfigureAwait(false);
#endif
                    await WriteToAsync(
                            entry,
                            fs,
                            options.BufferSize,
                            options,
                            budget: budget,
                            cancellationToken: ct
                        )
                        .ConfigureAwait(false);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
    }
}
