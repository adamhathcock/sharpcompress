using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;

namespace SharpCompress.IO;

/// <summary>
/// MemoryStream implementation backed by pooled byte arrays.
/// Uses <see cref="ArrayPool{T}"/> to reduce GC pressure for temporary buffers.
/// </summary>
/// <remarks>
/// This implementation is not thread-safe. Use appropriate synchronization for concurrent access.
/// Buffers exposed via <see cref="GetBuffer"/> or <see cref="TryGetBuffer"/> are allocated as
/// fresh non-pooled arrays to avoid exposing pooled memory.
/// </remarks>
public sealed class PooledMemoryStream : MemoryStream
{
    private const int MaxStreamLength = int.MaxValue;

    private readonly ArrayPool<byte> _arrayPool;
    private readonly int _blockSize;

    private List<byte[]>? _blocks;
    private bool _isOpen;
    private int _position;
    private int _length;
    private int _capacity;

    public PooledMemoryStream()
        : this(0) { }

    public PooledMemoryStream(int capacity)
        : this(capacity, Constants.BufferSize, ArrayPool<byte>.Shared) { }

    public PooledMemoryStream(int capacity, int blockSize)
        : this(capacity, blockSize, ArrayPool<byte>.Shared) { }

    public PooledMemoryStream(int capacity, int blockSize, ArrayPool<byte> arrayPool)
    {
        ThrowHelper.ThrowIfNull(arrayPool, nameof(arrayPool));
        ThrowHelper.ThrowIfNegative(capacity, nameof(capacity));
        ThrowHelper.ThrowIfNegativeOrZero(blockSize, nameof(blockSize));

        _arrayPool = arrayPool;
        _blockSize = blockSize;

        _blocks = new List<byte[]>();
        _isOpen = true;
        _position = 0;
        _length = 0;
        _capacity = capacity;

        try
        {
            EnsureSegmentedAllocated(capacity);
        }
        catch
        {
            ReturnPooledBuffers();
            throw;
        }
    }

    public override bool CanRead => _isOpen;

    public override bool CanSeek => _isOpen;

    public override bool CanWrite => _isOpen;

    public override long Length
    {
        get
        {
            EnsureNotClosed();
            return _length;
        }
    }

    public override long Position
    {
        get
        {
            EnsureNotClosed();
            return _position;
        }
        set
        {
            EnsureNotClosed();
            ThrowHelper.ThrowIfNegative(value, nameof(value));
            ThrowHelper.ThrowIfGreaterThan(value, MaxStreamLength, nameof(value));

            _position = (int)value;
        }
    }

    public override int Capacity
    {
        get
        {
            EnsureNotClosed();
            return _capacity;
        }
        set
        {
            ThrowHelper.ThrowIfLessThan(value, _length, nameof(value));

            EnsureNotClosed();

            var target = value;
            if (target == _capacity)
            {
                return;
            }

            SetCapacityAbsolute(target);
        }
    }

    public override void Flush()
    {
        EnsureNotClosed();
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        EnsureNotClosed();
        return Task.CompletedTask;
    }

    public override long Seek(long offset, SeekOrigin loc)
    {
        EnsureNotClosed();

        var anchor = loc switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentException("Invalid seek origin.", nameof(loc)),
        };

        var target = anchor + offset;
        if (target < 0)
        {
            throw new IOException("Attempted to seek before the beginning of the stream.");
        }

        if (target > MaxStreamLength)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        _position = (int)target;
        return _position;
    }

    public override void SetLength(long value)
    {
        EnsureWritable();

        ThrowHelper.ThrowIfNegative(value, nameof(value));
        ThrowHelper.ThrowIfGreaterThan(value, MaxStreamLength, nameof(value));
        var newLength = (int)value;
        if (newLength > _capacity)
        {
            EnsureCapacityForAppend(newLength);
        }

        if (newLength > _length)
        {
            ClearRange(_length, newLength - _length);
        }

        _length = newLength;
        if (_position > newLength)
        {
            _position = newLength;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateReadWriteBufferArguments(buffer, offset, count);
        EnsureNotClosed();

        var available = _length - _position;
        if (available <= 0)
        {
            return 0;
        }

        if (count > available)
        {
            count = available;
        }

        CopyFromSegmented(_position, buffer, offset, count);

        _position += count;
        return count;
    }

    public override int ReadByte()
    {
        EnsureNotClosed();
        if (_position >= _length)
        {
            return -1;
        }

        var blockIndex = _position / _blockSize;
        var blockOffset = _position % _blockSize;
        var value = _blocks![blockIndex][blockOffset];

        _position++;
        return value;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateReadWriteBufferArguments(buffer, offset, count);
        EnsureWritable();

        if (count == 0)
        {
            return;
        }

        var endPosition = _position + count;
        if (endPosition < 0)
        {
            throw new IOException("Stream is too long.");
        }

        if (endPosition > _capacity)
        {
            EnsureCapacityForAppend(endPosition);
        }

        if (_position > _length)
        {
            ClearRange(_length, _position - _length);
        }

        CopyToSegmented(_position, buffer, offset, count);

        _position = endPosition;
        if (_position > _length)
        {
            _length = _position;
        }
    }

    public override void WriteByte(byte value)
    {
        EnsureWritable();

        var endPosition = _position + 1;
        if (endPosition < 0)
        {
            throw new IOException("Stream is too long.");
        }

        if (endPosition > _capacity)
        {
            EnsureCapacityForAppend(endPosition);
        }

        if (_position > _length)
        {
            ClearRange(_length, _position - _length);
        }

        var blockIndex = _position / _blockSize;
        var blockOffset = _position % _blockSize;
        _blocks![blockIndex][blockOffset] = value;

        _position = endPosition;
        if (_position > _length)
        {
            _length = _position;
        }
    }

    private byte[] CreateExposableBuffer()
    {
        var exposable = new byte[_capacity];
        if (_length == 0)
        {
            return exposable;
        }

        CopyFromSegmented(0, exposable, 0, _length);

        return exposable;
    }

    public override byte[] GetBuffer()
    {
        EnsureNotClosed();
        return CreateExposableBuffer();
    }

    public override bool TryGetBuffer(out ArraySegment<byte> buffer)
    {
        EnsureNotClosed();

        var exposableBuffer = CreateExposableBuffer();
        buffer = new ArraySegment<byte>(exposableBuffer, 0, _length);
        return true;
    }

    public override byte[] ToArray()
    {
        EnsureNotClosed();

        var count = _length;
        if (count == 0)
        {
            return Array.Empty<byte>();
        }

        var copy = new byte[count];
        CopyFromSegmented(0, copy, 0, count);

        return copy;
    }

    public override void WriteTo(Stream stream)
    {
        ThrowHelper.ThrowIfNull(stream, nameof(stream));
        EnsureNotClosed();

        var count = _length;
        if (count == 0)
        {
            return;
        }

        var position = 0;
        var remaining = count;
        while (remaining > 0)
        {
            var blockIndex = position / _blockSize;
            var blockOffset = position % _blockSize;
            var toWrite = Math.Min(remaining, _blockSize - blockOffset);
            stream.Write(_blocks![blockIndex], blockOffset, toWrite);
            position += toWrite;
            remaining -= toWrite;
        }
    }

    // Like WriteTo, write the whole stream without moving its position.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    internal async ValueTask WriteToAsync(Stream stream, CancellationToken cancellationToken)
    {
        ThrowHelper.ThrowIfNull(stream, nameof(stream));
        EnsureNotClosed();

        var remaining = _length;
        var blockIndex = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (remaining == 0)
            {
                return;
            }

            var count = Math.Min(remaining, _blockSize);
            var block = _blocks![blockIndex++];
            await stream
#if LEGACY_DOTNET
                .WriteAsync(block, 0, count, cancellationToken)
#else
                .WriteAsync(block.AsMemory(0, count), cancellationToken)
#endif
                .ConfigureAwait(false);
            remaining -= count;
        }
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<int>(cancellationToken);
        }

        return Task.FromResult(Read(buffer, offset, count));
    }

    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer)
    {
        EnsureNotClosed();

        var available = _length - _position;
        if (available <= 0)
        {
            return 0;
        }

        var count = Math.Min(available, buffer.Length);
        var sourcePosition = _position;
        var destinationOffset = 0;
        var remaining = count;

        while (remaining > 0)
        {
            var blockIndex = sourcePosition / _blockSize;
            var blockOffset = sourcePosition % _blockSize;
            var toCopy = Math.Min(remaining, _blockSize - blockOffset);
            _blocks!
                [blockIndex]
                .AsSpan(blockOffset, toCopy)
                .CopyTo(buffer.Slice(destinationOffset, toCopy));

            sourcePosition += toCopy;
            destinationOffset += toCopy;
            remaining -= toCopy;
        }

        _position += count;
        return count;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        EnsureWritable();
        if (buffer.Length == 0)
        {
            return;
        }

        var endPosition = _position + buffer.Length;
        if (endPosition < 0)
        {
            throw new IOException("Stream is too long.");
        }

        if (endPosition > _capacity)
        {
            EnsureCapacityForAppend(endPosition);
        }

        if (_position > _length)
        {
            ClearRange(_length, _position - _length);
        }

        var sourceOffset = 0;
        var destinationPosition = _position;
        var remaining = buffer.Length;

        while (remaining > 0)
        {
            var blockIndex = destinationPosition / _blockSize;
            var blockOffset = destinationPosition % _blockSize;
            var toCopy = Math.Min(remaining, _blockSize - blockOffset);

            buffer
                .Slice(sourceOffset, toCopy)
                .CopyTo(_blocks![blockIndex].AsSpan(blockOffset, toCopy));

            sourceOffset += toCopy;
            destinationPosition += toCopy;
            remaining -= toCopy;
        }

        _position = endPosition;
        if (_position > _length)
        {
            _length = _position;
        }
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<int>(cancellationToken);
        }

        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }
#endif

    protected override void Dispose(bool disposing)
    {
        if (_isOpen)
        {
            _isOpen = false;

            if (disposing)
            {
                ReturnPooledBuffers();
            }
        }

        base.Dispose(disposing);
    }

    private void EnsureNotClosed()
    {
        if (!_isOpen)
        {
            throw new ObjectDisposedException(nameof(PooledMemoryStream));
        }
    }

    private void EnsureWritable()
    {
        EnsureNotClosed();
    }

    private void EnsureCapacityForAppend(int requiredLength)
    {
        if (requiredLength < 0)
        {
            throw new IOException("Stream is too long.");
        }

        if (requiredLength <= _capacity)
        {
            return;
        }

        var nextCapacity = RoundUpToBlockBoundary(requiredLength);
        SetCapacityAbsolute(nextCapacity);
    }

    private void SetCapacityAbsolute(int newCapacity)
    {
        ThrowHelper.ThrowIfLessThan(newCapacity, _length, nameof(newCapacity));

        EnsureSegmentedAllocated(newCapacity);

        _capacity = newCapacity;
        if (_length > _capacity)
        {
            _length = _capacity;
        }
        if (_position > _capacity)
        {
            _position = _capacity;
        }
    }

    private void EnsureSegmentedAllocated(int capacity)
    {
        var requiredAllocated = RoundUpToBlockBoundary(capacity);
        var requiredBlocks = requiredAllocated == 0 ? 0 : requiredAllocated / _blockSize;

        _blocks ??= new List<byte[]>();

        while (_blocks.Count < requiredBlocks)
        {
            var block = _arrayPool.Rent(_blockSize);
            try
            {
                _blocks.Add(block);
            }
            catch
            {
                // A failed list expansion must not lose the rental either.
                _arrayPool.Return(block);
                throw;
            }
        }

        while (_blocks.Count > requiredBlocks)
        {
            var index = _blocks.Count - 1;
            var block = _blocks[index];
            _blocks.RemoveAt(index);
            _arrayPool.Return(block);
        }
    }

    private int RoundUpToBlockBoundary(int value)
    {
        if (value <= 0)
        {
            return 0;
        }

        var rounded = ((long)value + _blockSize - 1) / _blockSize * _blockSize;
        if (rounded > MaxStreamLength)
        {
            throw new IOException("Stream is too long.");
        }

        return (int)rounded;
    }

    private void ClearRange(int absoluteStart, int count)
    {
        if (count <= 0)
        {
            return;
        }

        var position = absoluteStart;
        var remaining = count;
        while (remaining > 0)
        {
            var blockIndex = position / _blockSize;
            var blockOffset = position % _blockSize;
            var toClear = Math.Min(remaining, _blockSize - blockOffset);
            Array.Clear(_blocks![blockIndex], blockOffset, toClear);
            position += toClear;
            remaining -= toClear;
        }
    }

    // Metadata readers keep independent offsets over the same pooled storage.
    internal byte ReadByteAt(int position)
    {
        EnsureNotClosed();
        if ((uint)position >= (uint)_length)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }
        return _blocks![position / _blockSize][position % _blockSize];
    }

    internal void ReadAt(int position, byte[] buffer, int offset, int count)
    {
        EnsureNotClosed();
        ValidateReadWriteBufferArguments(buffer, offset, count);
        if (position < 0 || position > _length || count > _length - position)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }
        CopyFromSegmented(position, buffer, offset, count);
    }

    // Borrow only the initialized portion of this block, without moving Position.
    internal ReadOnlySpan<byte> GetContiguousSpan(int position, int count)
    {
        EnsureNotClosed();
        if (position < 0 || position >= _length || count < 0 || count > _length - position)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }
        var offset = position % _blockSize;
        return _blocks![position / _blockSize].AsSpan(offset, Math.Min(count, _blockSize - offset));
    }

    // The segment is borrowed and is only valid while this stream owns the block.
    internal bool TryGetContiguousRange(int position, int count, out ArraySegment<byte> segment)
    {
        EnsureNotClosed();
        if (position < 0 || position > _length || count < 0 || count > _length - position)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        var blockOffset = position % _blockSize;
        if (count == 0 || count > _blockSize - blockOffset)
        {
            segment = default;
            return false;
        }

        segment = new ArraySegment<byte>(_blocks![position / _blockSize], blockOffset, count);
        return true;
    }

    private void CopyFromSegmented(
        int absoluteSourcePosition,
        byte[] destination,
        int offset,
        int count
    )
    {
        var sourcePosition = absoluteSourcePosition;
        var destinationOffset = offset;
        var remaining = count;

        while (remaining > 0)
        {
            var blockIndex = sourcePosition / _blockSize;
            var blockOffset = sourcePosition % _blockSize;
            var toCopy = Math.Min(remaining, _blockSize - blockOffset);
            Buffer.BlockCopy(
                _blocks![blockIndex],
                blockOffset,
                destination,
                destinationOffset,
                toCopy
            );

            sourcePosition += toCopy;
            destinationOffset += toCopy;
            remaining -= toCopy;
        }
    }

    private void CopyToSegmented(
        int absoluteDestinationPosition,
        byte[] source,
        int offset,
        int count
    )
    {
        var sourceOffset = offset;
        var destinationPosition = absoluteDestinationPosition;
        var remaining = count;

        while (remaining > 0)
        {
            var blockIndex = destinationPosition / _blockSize;
            var blockOffset = destinationPosition % _blockSize;
            var toCopy = Math.Min(remaining, _blockSize - blockOffset);
            Buffer.BlockCopy(source, sourceOffset, _blocks![blockIndex], blockOffset, toCopy);

            sourceOffset += toCopy;
            destinationPosition += toCopy;
            remaining -= toCopy;
        }
    }

    private void ReturnSegmentedBlocks()
    {
        if (_blocks is null)
        {
            return;
        }

        for (var i = 0; i < _blocks.Count; i++)
        {
            _arrayPool.Return(_blocks[i]);
        }

        _blocks.Clear();
    }

    private void ReturnPooledBuffers()
    {
        ReturnSegmentedBlocks();
        _blocks = null;
    }

    private static void ValidateReadWriteBufferArguments(byte[] buffer, int offset, int count)
    {
        ThrowHelper.ThrowIfNull(buffer, nameof(buffer));
        ThrowHelper.ThrowIfNegative(offset, nameof(offset));
        ThrowHelper.ThrowIfNegative(count, nameof(count));
        if (buffer.Length - offset < count)
        {
            throw new ArgumentException("Offset and length are out of bounds.");
        }
    }
}
