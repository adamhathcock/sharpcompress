using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common.Cab;

/// <summary>
/// Reads the cabinet forward and tracks the position, because the stream may not be seekable.
/// </summary>
internal sealed partial class CabInput
{
    private readonly Stream _stream;
    private long _position;
    private byte[] _ahead = [];
    private int _start;
    private int _end;

    // A failed or cancelled read may have consumed bytes, so the position is unknown afterwards.
    private bool _failed;

    internal CabInput(Stream stream) => _stream = stream;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask ReadExactAsync(
        byte[] buffer,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowIfFailed();
        _failed = true;
        var buffered = Math.Min(count, _end - _start);
        if (buffered > 0)
        {
            Buffer.BlockCopy(_ahead, _start, buffer, 0, buffered);
            _start += buffered;
        }
        if (buffered < count)
        {
            await _stream
                .ReadExactAsync(buffer, buffered, count - buffered, cancellationToken)
                .ConfigureAwait(false);
        }
        _failed = false;
        _position += count;
    }

    // Scan names in chunks, keeping subsequent fixed fields for ReadExact. Never
    // prefetch folder payloads just to enumerate the file table.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    internal async ValueTask<int> ReadStringAsync(
        byte[] buffer,
        uint limit,
        CancellationToken cancellationToken
    )
    {
        var length = 0;
        while (length < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_start == _end)
            {
                if (_position >= limit)
                {
                    throw new InvalidFormatException("A cabinet name extends past the header.");
                }
                if (_ahead.Length == 0)
                {
                    _ahead = new byte[buffer.Length];
                }
                _start = 0;
                var count = (int)Math.Min(_ahead.Length, limit - _position);
                _end = await _stream
                    .ReadAsync(_ahead, 0, count, cancellationToken)
                    .ConfigureAwait(false);
                if (_end == 0)
                {
                    throw new IncompleteArchiveException("A cabinet name is truncated.");
                }
            }
            var available = Math.Min(buffer.Length - length, _end - _start);
            var zero = _ahead.AsSpan(_start, available).IndexOf((byte)0);
            var consumed = zero < 0 ? available : zero + 1;
            Buffer.BlockCopy(_ahead, _start, buffer, length, consumed);
            _start += consumed;
            _position += consumed;
            length += consumed;
            if (zero >= 0)
            {
                return length - 1;
            }
        }
        throw new InvalidFormatException("A name in the cabinet header is too long.");
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    internal async ValueTask SkipToAsync(uint position, CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        if (position < _position)
        {
            throw new InvalidFormatException("The parts of the cabinet are not in order.");
        }
        var buffered = (int)Math.Min(_end - _start, position - _position);
        _start += buffered;
        _position += buffered;
        if (_position == position)
        {
            return;
        }
        _failed = true;
#if SYNC_ONLY
        _stream.Skip(position - _position);
#else
        await _stream.SkipAsync(position - _position, cancellationToken).ConfigureAwait(false);
#endif
        _failed = false;
        _position = position;
    }

    private void ThrowIfFailed()
    {
        if (_failed)
        {
            throw new ArchiveOperationException(
                "The cabinet can't be read further after an earlier error."
            );
        }
    }
}
