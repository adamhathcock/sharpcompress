using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;

namespace SharpCompress.Compressors.Rar;

internal sealed partial class MultiVolumeReadOnlyAsyncStream : MultiVolumeReadOnlyStreamBase
{
    internal static async ValueTask<MultiVolumeReadOnlyAsyncStream> Create(
        IAsyncEnumerable<RarFilePart> parts
    )
    {
        var stream = new MultiVolumeReadOnlyAsyncStream(parts);
        await stream.filePartEnumerator.MoveNextAsync().ConfigureAwait(false);
        stream.InitializeNextFilePart();
        return stream;
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            await DisposeFilePartsAsync().ConfigureAwait(false);
        }
        finally
        {
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        // An explicitly synchronous caller still needs to release the async enumerator.
        var disposal = DisposeFilePartsAsync();
#pragma warning disable VSTHRD002 // Avoid problematic synchronous waits
        if (disposal.IsCompleted)
        {
            disposal.GetAwaiter().GetResult();
        }
        else
        {
            // A pending IValueTaskSource need not support blocking in GetResult.
            disposal.AsTask().GetAwaiter().GetResult();
        }
#pragma warning restore VSTHRD002 // Avoid problematic synchronous waits
    }

    private ValueTask DisposeFilePartsAsync()
    {
        if (isDisposed)
        {
            return default;
        }
        isDisposed = true;
        currentStream = null;
        return filePartEnumerator.DisposeAsync();
    }

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        var totalRead = 0;
        var currentOffset = offset;
        var currentCount = count;
        while (currentCount > 0)
        {
            var readSize = currentCount;
            if (currentCount > maxPosition - currentPosition)
            {
                readSize = (int)(maxPosition - currentPosition);
            }

            var read = await currentStream
                .NotNull()
#if !LEGACY_DOTNET || NETSTANDARD2_1
                .ReadAsync(buffer.AsMemory(currentOffset, readSize), cancellationToken)
#else
                .ReadAsync(buffer, currentOffset, readSize, cancellationToken)
#endif
                .ConfigureAwait(false);
            if (read < 0)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }

            currentPosition += read;
            currentOffset += read;
            currentCount -= read;
            totalRead += read;
            if (
                ((maxPosition - currentPosition) == 0)
                && filePartEnumerator.Current.FileHeader.IsSplitAfter
            )
            {
                if (filePartEnumerator.Current.FileHeader.R4Salt != null)
                {
                    throw new InvalidFormatException(
                        "Sharpcompress currently does not support multi-volume decryption."
                    );
                }

                var fileName = filePartEnumerator.Current.FileHeader.FileName;
                if (!await filePartEnumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    throw new InvalidFormatException(
                        "Multi-part rar file is incomplete.  Entry expects a new volume: "
                            + fileName
                    );
                }

                InitializeNextFilePart();
            }
            else
            {
                break;
            }
        }

        return totalRead;
    }

#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1_OR_GREATER
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var totalRead = 0;
        var currentOffset = 0;
        var currentCount = buffer.Length;
        while (currentCount > 0)
        {
            var readSize = currentCount;
            if (currentCount > maxPosition - currentPosition)
            {
                readSize = (int)(maxPosition - currentPosition);
            }

            var read = await currentStream
                .NotNull()
                .ReadAsync(buffer.Slice(currentOffset, readSize), cancellationToken)
                .ConfigureAwait(false);
            if (read < 0)
            {
                throw new IncompleteArchiveException("Unexpected end of stream.");
            }

            currentPosition += read;
            currentOffset += read;
            currentCount -= read;
            totalRead += read;
            if (
                ((maxPosition - currentPosition) == 0)
                && filePartEnumerator.Current.FileHeader.IsSplitAfter
            )
            {
                if (filePartEnumerator.Current.FileHeader.R4Salt != null)
                {
                    throw new InvalidFormatException(
                        "Sharpcompress currently does not support multi-volume decryption."
                    );
                }
                var fileName = filePartEnumerator.Current.FileHeader.FileName;
                if (!await filePartEnumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    throw new InvalidFormatException(
                        "Multi-part rar file is incomplete.  Entry expects a new volume: "
                            + fileName
                    );
                }
                InitializeNextFilePart();
            }
            else
            {
                break;
            }
        }
        return totalRead;
    }
#endif
}
