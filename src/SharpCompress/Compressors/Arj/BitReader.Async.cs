using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Arj;

public partial class BitReader
{
    private byte[]? _singleByte;

    /// <summary>
    /// Asynchronously reads a single bit from the stream. Returns 0 or 1.
    /// </summary>
    public ValueTask<int> ReadBitAsync(CancellationToken cancellationToken) =>
        _bitCount == 0
            ? RefillAndReadBitAsync(cancellationToken)
            : new ValueTask<int>(ReadBufferedBit());

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> RefillAndReadBitAsync(CancellationToken cancellationToken)
    {
        var buffer = _singleByte ??= new byte[1];
        int bytesRead = await _input
            .ReadAsync(buffer, 0, 1, cancellationToken)
            .ConfigureAwait(false);
        if (bytesRead < 1)
        {
            throw new IncompleteArchiveException("No more data available in BitReader.");
        }

        _bitBuffer = buffer[0];
        _bitCount = 8;
        return ReadBufferedBit();
    }

    /// <summary>
    /// Asynchronously reads n bits (up to 32) from the stream.
    /// </summary>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReadBitsAsync(int count, CancellationToken cancellationToken)
    {
        if (count < 0 || count > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Count must be between 0 and 32.");
        }

        int result = 0;
        for (int i = 0; i < count; i++)
        {
            result = (result << 1) | await ReadBitAsync(cancellationToken).ConfigureAwait(false);
        }
        return result;
    }
}
