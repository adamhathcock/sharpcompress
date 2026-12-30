using System;
using System.Buffers;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress;

public static class BinaryReaderExtensions
{
    extension(BinaryReader reader)
    {
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<byte> ReadByteAsync(CancellationToken cancellationToken = default)
        {
            var stream = reader.BaseStream;
            // MemoryStream has no pending I/O. Derived types can require async-only reads.
            if (stream.GetType() == typeof(MemoryStream))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = stream.ReadByte();
                return value >= 0
                    ? (byte)value
                    : throw new IncompleteArchiveException("Unexpected end of stream.");
            }
            var buffer = ArrayPool<byte>.Shared.Rent(1);
            try
            {
                await stream.ReadExactAsync(buffer, 0, 1, cancellationToken).ConfigureAwait(false);
                return buffer[0];
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public async ValueTask<byte[]> ReadBytesAsync(
            int count,
            CancellationToken cancellationToken = default
        )
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count), "Count must be non-negative.");
            }

            if (count == 0)
            {
                return Array.Empty<byte>();
            }

            // For small allocations, direct allocation is more efficient than pooling
            // due to ArrayPool overhead and the need to copy data to return array
            if (count <= 256)
            {
                var bytes = new byte[count];
                await reader
                    .BaseStream.ReadExactAsync(bytes, 0, count, cancellationToken)
                    .ConfigureAwait(false);
                return bytes;
            }

            // For larger allocations, use ArrayPool to reduce GC pressure
            var buffer = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                await reader
                    .BaseStream.ReadExactAsync(buffer, 0, count, cancellationToken)
                    .ConfigureAwait(false);
                var bytes = new byte[count];
                Array.Copy(buffer, 0, bytes, 0, count);
                return bytes;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
