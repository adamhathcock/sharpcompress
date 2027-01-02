using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common;

// One instance per extraction call, shared across the entries of a bulk extraction.
// Entries can be copied at the same time, so the total is updated atomically.
internal sealed class ExtractionBudget(long? maxEntryBytes, long? maxTotalBytes)
{
    private readonly long? totalLimit = maxTotalBytes;
    private long remainingTotal = maxTotalBytes ?? long.MaxValue;

    public static ExtractionBudget? Create(ExtractionOptions? options)
    {
        var entry = options?.MaxEntryBytes;
        var total = options?.MaxTotalBytes;
        if (entry is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"{nameof(ExtractionOptions.MaxEntryBytes)} must be non-negative."
            );
        }
        if (total is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"{nameof(ExtractionOptions.MaxTotalBytes)} must be non-negative."
            );
        }
        return entry.HasValue || total.HasValue ? new ExtractionBudget(entry, total) : null;
    }

    public void CopyTo(Stream source, Stream destination, int bufferSize, Action? abort = null)
    {
        var buffer = RentBuffer(bufferSize);
        try
        {
            var remainingEntry = maxEntryBytes ?? long.MaxValue;
            int read;
            while ((read = source.Read(buffer, 0, ReadSize(bufferSize, remainingEntry))) > 0)
            {
                Consume(read, ref remainingEntry, abort);
                destination.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async ValueTask CopyToAsync(
        Stream source,
        Stream destination,
        int bufferSize,
        Action? abort,
        CancellationToken cancellationToken
    )
    {
        var buffer = RentBuffer(bufferSize);
        try
        {
            var remainingEntry = maxEntryBytes ?? long.MaxValue;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await source
                    .ReadAsync(buffer, 0, ReadSize(bufferSize, remainingEntry), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                Consume(read, ref remainingEntry, abort);
                await destination
                    .WriteAsync(buffer, 0, read, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private byte[] RentBuffer(int bufferSize)
    {
#if NET8_0_OR_GREATER
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
#else
        if (bufferSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bufferSize));
        }
#endif
        return ArrayPool<byte>.Shared.Rent(ReadSize(bufferSize, maxEntryBytes ?? long.MaxValue));
    }

    private int ReadSize(int bufferSize, long remainingEntry)
    {
        var remaining = Math.Min(remainingEntry, Interlocked.Read(ref remainingTotal));
        // Probe for EOF at the limit so exact-size and empty entries can still succeed.
        return (int)Math.Min(bufferSize, Math.Max(1, remaining));
    }

    private void Consume(int count, ref long remainingEntry, Action? abort)
    {
        if (count > remainingEntry)
        {
            abort?.Invoke();
            throw new ExtractionException(
                $"The entry exceeds the {nameof(ExtractionOptions.MaxEntryBytes)} limit of {maxEntryBytes} bytes."
            );
        }
        if (Interlocked.Add(ref remainingTotal, -count) < 0)
        {
            abort?.Invoke();
            throw new ExtractionException(
                $"Extraction exceeds the {nameof(ExtractionOptions.MaxTotalBytes)} limit of {totalLimit} bytes."
            );
        }
        remainingEntry -= count;
    }
}
