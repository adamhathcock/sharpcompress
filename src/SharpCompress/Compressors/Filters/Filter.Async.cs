using System;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Compressors.Filters;

internal abstract partial class Filter
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        var ready = StartRead(buffer.AsSpan(offset, count), out var inSize);
        offset += ready;
        count -= ready;
        if (count == 0)
        {
            return ready;
        }
        while (!_endReached && inSize < count)
        {
            var read = await _baseStream
                .ReadAsync(buffer, offset + inSize, count - inSize, cancellationToken)
                .ConfigureAwait(false);
            inSize += read;
            _endReached = read == 0;
        }
        while (!_endReached && _read < _tail.Length)
        {
            var read = await _baseStream
                .ReadAsync(_tail, _read, _tail.Length - _read, cancellationToken)
                .ConfigureAwait(false);
            _read += read;
            _endReached = read == 0;
        }
        FinishRead(buffer.AsSpan(offset, inSize));
        return ready + inSize;
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var ready = StartRead(buffer.Span, out var inSize);
        buffer = buffer.Slice(ready);
        if (buffer.IsEmpty)
        {
            return ready;
        }
        while (!_endReached && inSize < buffer.Length)
        {
            var read = await _baseStream
                .ReadAsync(buffer.Slice(inSize), cancellationToken)
                .ConfigureAwait(false);
            inSize += read;
            _endReached = read == 0;
        }
        while (!_endReached && _read < _tail.Length)
        {
            var read = await _baseStream
                .ReadAsync(_tail.AsMemory(_read), cancellationToken)
                .ConfigureAwait(false);
            _read += read;
            _endReached = read == 0;
        }
        FinishRead(buffer.Span.Slice(0, inSize));
        return ready + inSize;
    }
#endif

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        Transform(buffer.AsSpan(offset, count));
        await _baseStream
            .WriteAsync(buffer, offset, count, cancellationToken)
            .ConfigureAwait(false);
    }

#if !LEGACY_DOTNET
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        // Encoding mutates its input, so preserve the caller's read-only memory.
        var array = buffer.ToArray();
        Transform(array);
        await _baseStream.WriteAsync(array, cancellationToken).ConfigureAwait(false);
    }
#endif
}
