using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Squeezed;

public partial class BitReader
{
    private byte[]? _singleByte;

    public ValueTask<bool> ReadBitAsync(CancellationToken cancellationToken = default) =>
        _bitCount == 0
            ? RefillAndReadBitAsync(cancellationToken)
            : new ValueTask<bool>(ReadBufferedBit());

    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> RefillAndReadBitAsync(CancellationToken cancellationToken)
    {
        var buffer = _singleByte ??= new byte[1];
        int bytesRead = await _stream
            .ReadAsync(buffer, 0, 1, cancellationToken)
            .ConfigureAwait(false);
        if (bytesRead == 0)
        {
            throw new IncompleteArchiveException("Unexpected end of stream.");
        }

        _bitBuffer = buffer[0];
        _bitCount = 8;
        return ReadBufferedBit();
    }
}
