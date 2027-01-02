#if !LEGACY_DOTNET
using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SharpCompress.IO;

/// <summary>
/// Reads a range of a file through a handle that other streams can use at the same time. Each
/// instance keeps its own position, so workers do not need a lock or a second file handle.
/// The caller owns the handle and must dispose the stream to return its buffer to the pool.
/// </summary>
internal sealed partial class RandomAccessStream : Stream
{
    // Decoders with their own input buffer read at least this much. A second copy has no use.
    private const int DirectReadSize = 4096;

    private readonly SafeFileHandle _handle;
    private readonly long _start;
    private readonly long _length;
    private readonly int _bufferSize;
    private readonly ArrayPool<byte> _pool;
    private byte[]? _buffer;
    private long _bufferStart;
    private int _bufferLength;
    private long _position;
    private bool _isDisposed;

    internal RandomAccessStream(
        SafeFileHandle handle,
        long start,
        long length,
        int bufferSize,
        ArrayPool<byte>? pool = null
    )
    {
        ThrowHelper.ThrowIfNegative(length);

        _handle = handle;
        _start = start;
        _length = length;
        _bufferSize = bufferSize;
        _pool = pool ?? ArrayPool<byte>.Shared;
    }

    /// <summary>
    /// Finds the file whose positions are the same as those of <paramref name="stream"/>.
    /// </summary>
    internal static bool TryGetFile(Stream stream, [NotNullWhen(true)] out FileStream? file)
    {
        file = null;

        if (stream is FileStream fileStream)
        {
            file = fileStream;
            return true;
        }

        // Volume wraps caller-owned streams in this non-disposing passthrough wrapper. It does
        // not change positions, so its single SourceStream input can still be used safely.
        if (stream is SharpCompressStream { IsPassthrough: true } passthrough)
        {
            stream = passthrough.BaseStream();
        }

        // SourceStream concatenates multipart archives, where a logical offset cannot be passed
        // directly to a handle for just one physical part.
        if (stream is not SourceStream sourceStream)
        {
            return false;
        }

        var streams = sourceStream.Streams.Take(2).ToArray();
        if (streams.Length != 1 || streams[0] is not FileStream sourceFile)
        {
            return false;
        }

        file = sourceFile;
        return true;
    }

    /// <summary>
    /// Finds the handle of the file whose positions are the same as those of
    /// <paramref name="stream"/>.
    /// </summary>
    internal static bool TryGetHandle(Stream stream, [NotNullWhen(true)] out SafeFileHandle? handle)
    {
        handle =
            stream is RandomAccessStream { _start: 0 } independent ? independent._handle
            : TryGetFile(stream, out var file) ? file.SafeFileHandle
            : null;
        return handle is not null;
    }

    public override bool CanRead => !_isDisposed;
    public override bool CanSeek => !_isDisposed;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var total = 0;
        while (total < buffer.Length)
        {
            if (!IsPositionBuffered)
            {
                if (buffer.Length - total >= DirectReadSize)
                {
                    var read = await ReadFileAsync(buffer[total..], cancellationToken)
                        .ConfigureAwait(false);
                    _position += read;
                    return total + read;
                }
                if (!await FillBufferAsync(cancellationToken).ConfigureAwait(false))
                {
                    break;
                }
            }
#if SYNC_ONLY
            total += CopyBuffered(buffer[total..]);
#else
            total += CopyBuffered(buffer.Span[total..]);
#endif
        }
        return total;
    }

    public override int ReadByte()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (!IsPositionBuffered && !FillBuffer())
        {
            return -1;
        }
        var value = _buffer![(int)(_position - _bufferStart)];
        _position++;
        return value;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(_length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (position < 0)
        {
            throw new IOException("Cannot seek before the start of the stream.");
        }
        return _position = position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;
            if (_buffer is not null)
            {
                _pool.Return(_buffer, clearArray: true);
                _buffer = null;
            }
        }
        base.Dispose(disposing);
    }

    private bool IsPositionBuffered =>
        _position >= _bufferStart && _position - _bufferStart < _bufferLength;

    private int CopyBuffered(Span<byte> destination)
    {
        var offset = (int)(_position - _bufferStart);
        var count = Math.Min(_bufferLength - offset, destination.Length);
        _buffer.AsSpan(offset, count).CopyTo(destination);
        _position += count;
        return count;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> FillBufferAsync(CancellationToken cancellationToken)
    {
        _buffer ??= _pool.Rent(_bufferSize);
        // A failed read must not leave the old range pointing at changed bytes.
        _bufferLength = 0;
        _bufferStart = _position;
        // The rented array can be longer than the size that suits the caller.
        _bufferLength = await ReadFileAsync(_buffer.AsMemory(0, _bufferSize), cancellationToken)
            .ConfigureAwait(false);
        return _bufferLength > 0;
    }

    /// <summary>
    /// Reads at the current position without moving it, until the destination is full or the
    /// range ends.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadFileAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken
    )
    {
        var requested = (int)Math.Clamp(_length - _position, 0, destination.Length);
        var total = 0;
        while (total < requested)
        {
            var read = await RandomAccess
                .ReadAsync(
                    _handle,
                    destination[total..requested],
                    checked(_start + _position + total),
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }
            total += read;
        }
        return total;
    }
}
#endif
