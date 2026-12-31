using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Readers;

public abstract partial class AbstractReader<TEntry, TVolume>
    where TEntry : Entry
    where TVolume : Volume
{
    public virtual async ValueTask DisposeAsync()
    {
        if (_entriesForCurrentReadStreamAsync is not null)
        {
            await _entriesForCurrentReadStreamAsync.DisposeAsync().ConfigureAwait(false);
        }

        // Readers created by an archive borrow its volume, just as on the sync path.
        if (!_disposeVolume)
        {
            return;
        }
        if (Volume is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            Volume?.Dispose();
        }
    }

    // The enumerator spans many moves, each of which can have a different token.
    // A token captured by GetAsyncEnumerator would only describe the first move.
    internal CancellationToken CurrentMoveCancellationToken { get; private set; }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<bool> MoveToNextEntryAsync(CancellationToken cancellationToken = default)
    {
        if (_completed)
        {
            return false;
        }
        if (Cancelled)
        {
            throw new ReaderCancelledException("Reader has been cancelled.");
        }
        // Buffered headers can be consumed without any cancellable stream I/O.
        cancellationToken.ThrowIfCancellationRequested();
        CurrentMoveCancellationToken = cancellationToken;
        try
        {
            if (_entriesForCurrentReadStreamAsync is null)
            {
                return await LoadStreamForReadingAsync(
                        await RequestInitialStreamAsync(cancellationToken).ConfigureAwait(false)
                    )
                    .ConfigureAwait(false);
            }
            if (!_wroteCurrentEntry)
            {
                await SkipEntryAsync(cancellationToken).ConfigureAwait(false);
            }
            _wroteCurrentEntry = false;
            if (await NextEntryForCurrentStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
            _completed = true;
            return false;
        }
        finally
        {
            CurrentMoveCancellationToken = default;
        }
    }

    protected async ValueTask<bool> LoadStreamForReadingAsync(Stream stream)
    {
        if (_entriesForCurrentReadStreamAsync is not null)
        {
            await _entriesForCurrentReadStreamAsync.DisposeAsync().ConfigureAwait(false);
        }
        if (stream is null || !stream.CanRead)
        {
            throw new MultipartStreamRequiredException(
                "File is split into multiple archives: '"
                    + Entry.Key
                    + "'. A new readable stream is required.  Use Cancel if it was intended."
            );
        }
        _entriesForCurrentReadStreamAsync = GetEntriesAsync(stream).GetAsyncEnumerator();
        return await _entriesForCurrentReadStreamAsync.MoveNextAsync().ConfigureAwait(false);
    }

    private async ValueTask SkipEntryAsync(CancellationToken cancellationToken)
    {
        if (Entry.HasData)
        {
            await SkipAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask SkipAsync(CancellationToken cancellationToken)
    {
        var part = Entry.Parts.First();
        if (!part.NeedsSkip)
        {
            return;
        }

        if (!Entry.IsSplitAfter && !Entry.IsSolid && Entry.CompressedSize > 0)
        {
            //not solid and has a known compressed size then we can skip raw bytes.
            var rawStream = part.GetRawStream();

            if (rawStream != null)
            {
                // A seek can pass the end of a truncated input, so read the last byte.
                await rawStream
                    .SkipAsync(Entry.CompressedSize - 1, cancellationToken)
                    .ConfigureAwait(false);
                if (
                    !await rawStream
                        .ReadFullyAsync(new byte[1], cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    throw SkippedDataEnded();
                }
                part.Skipped = true;
                return;
            }
        }
        //don't know the size so we have to try to decompress to skip
        await using var s = await OpenEntryStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await s.SkipEntryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            s.PreserveFailure();
            throw;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask WriteEntryToAsync(
        Stream writableStream,
        CancellationToken cancellationToken = default
    )
    {
        if (_wroteCurrentEntry)
        {
            throw new ArgumentException(
                "WriteEntryToAsync or OpenEntryStreamAsync can only be called once."
            );
        }

        ThrowHelper.ThrowIfNull(writableStream);
        if (!writableStream.CanWrite)
        {
            throw new ArgumentException(
                "A writable Stream was required.  Use Cancel if that was intended."
            );
        }

        await WriteAsync(writableStream, cancellationToken).ConfigureAwait(false);
        _wroteCurrentEntry = true;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask WriteAsync(Stream writeStream, CancellationToken cancellationToken)
    {
        await using var s = await OpenEntryStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sourceStream = WrapWithProgress(s, Entry);
            await sourceStream
                .CopyToAsync(writeStream, Options.BufferSize, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            s.PreserveFailure();
            throw;
        }
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<EntryStream> OpenEntryStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (_wroteCurrentEntry)
        {
            throw new ArgumentException(
                "WriteEntryToAsync or OpenEntryStreamAsync can only be called once."
            );
        }
        var stream = await GetEntryStreamAsync(cancellationToken).ConfigureAwait(false);
        _wroteCurrentEntry = true;
        return stream;
    }

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    protected virtual async ValueTask<EntryStream> GetEntryStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        var stream = await Entry
            .Parts.First()
            .GetCompressedStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        return CreateEntryStream(stream);
    }

    internal virtual ValueTask<bool> NextEntryForCurrentStreamAsync() =>
        _entriesForCurrentReadStreamAsync.NotNull().MoveNextAsync();

    /// <summary>
    /// Moves the current async enumerator to the next entry.
    /// </summary>
    private ValueTask<bool> NextEntryForCurrentStreamAsync(CancellationToken cancellationToken)
    {
        if (_entriesForCurrentReadStreamAsync is not null)
        {
            return _entriesForCurrentReadStreamAsync.MoveNextAsync();
        }

        return new ValueTask<bool>(NextEntryForCurrentStream());
    }

    // Async iterator method
    protected virtual async IAsyncEnumerable<TEntry> GetEntriesAsync(Stream stream)
    {
#pragma warning disable VSTHRD111
        await Task.CompletedTask;
#pragma warning restore VSTHRD111
        foreach (var entry in GetEntries(stream))
        {
            yield return entry;
        }
    }
}
