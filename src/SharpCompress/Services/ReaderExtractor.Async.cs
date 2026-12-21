using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace SharpCompress.Services;

internal sealed partial class ReaderExtractor
{
    /// <summary>
    /// Extract to specific directory asynchronously, retaining filename
    /// </summary>
    public ValueTask WriteEntryToDirectoryAsync(
        IAsyncReader reader,
        string destinationDirectory,
        ExtractionOptions? options = null,
        CancellationToken cancellationToken = default
    ) =>
        WriteEntryToDirectoryAsync(
            reader,
            destinationDirectory,
            options,
            ExtractionBudget.Create(options),
            cancellationToken
        );

    public async ValueTask WriteEntryToDirectoryAsync(
        IAsyncReader reader,
        string destinationDirectory,
        ExtractionOptions? options,
        ExtractionBudget? budget,
        CancellationToken cancellationToken
    ) =>
        await reader
            .Entry.WriteEntryToDirectoryAsync(
                destinationDirectory,
                options,
                async (path, ct) =>
                    await WriteEntryToFileAsync(reader, path, options, budget, ct)
                        .ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);

    /// <summary>
    /// Extract to specific file asynchronously
    /// </summary>
    public ValueTask WriteEntryToFileAsync(
        IAsyncReader reader,
        string destinationFileName,
        ExtractionOptions? options = null,
        CancellationToken cancellationToken = default
    ) =>
        WriteEntryToFileAsync(
            reader,
            destinationFileName,
            options,
            ExtractionBudget.Create(options),
            cancellationToken
        );

    private async ValueTask WriteEntryToFileAsync(
        IAsyncReader reader,
        string destinationFileName,
        ExtractionOptions? options,
        ExtractionBudget? budget,
        CancellationToken cancellationToken
    )
    {
        options ??= new ExtractionOptions();
        await reader
            .Entry.WriteEntryToFileAsync(
                destinationFileName,
                options,
                async (x, fm, ct) =>
                {
                    var fs = File.Open(x, fm);
                    await using var scope = fs.DisposeAsyncScope().ConfigureAwait(false);
                    await CopyEntryToAsync(reader, fs, options, budget, ct).ConfigureAwait(false);
                },
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Extract all remaining unread entries to specific directory asynchronously, retaining filename
    /// </summary>
    public async ValueTask WriteAllToDirectoryAsync(
        IAsyncReader reader,
        string destinationDirectory,
        ExtractionOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        options ??= new ExtractionOptions();
        var budget = ExtractionBudget.Create(options);
        while (await reader.MoveToNextEntryAsync(cancellationToken).ConfigureAwait(false))
        {
            await WriteEntryToDirectoryAsync(
                    reader,
                    destinationDirectory,
                    options,
                    budget,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private static async ValueTask CopyEntryToAsync(
        IAsyncReader reader,
        Stream writableStream,
        ExtractionOptions options,
        ExtractionBudget? budget,
        CancellationToken cancellationToken
    )
    {
        await using var entryStream = await reader
            .OpenEntryStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var checkedStream = IEntryExtensions.WrapWithChecksumValidation(
                reader.Entry,
                entryStream,
                options
            );
            var sourceStream = ExtractionStreamHelper.WrapWithProgress(
                checkedStream,
                reader.Entry,
                reader.Entry.Options.Progress
            );
            if (budget is null)
            {
                await sourceStream
                    .CopyToAsync(writableStream, options.BufferSize, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                // Don't drain the remaining decompressed data when the entry stream is disposed.
                await budget
                    .CopyToAsync(
                        sourceStream,
                        writableStream,
                        options.BufferSize,
                        reader.Cancel,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            entryStream.PreserveFailure();
            throw;
        }
    }
}
