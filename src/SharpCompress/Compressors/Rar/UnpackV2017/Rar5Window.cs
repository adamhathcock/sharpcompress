using System;
using System.Buffers;
using System.Collections.Generic;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Rar.UnpackV2017;

/// <summary>
/// RAR5 history with absolute positions for matches, filters and pending output.
/// Only storage access wraps. A short final segment ends at the declared size,
/// regardless of the length of an array returned by the pool.
/// </summary>
internal sealed class Rar5Window : IDisposable
{
    private const int SegmentSize = 1 << 20;
    private readonly List<byte[]> segments = new();
    private long cursor;

    internal Rar5Window(long capacity) => Capacity = capacity;

    internal long Capacity { get; }
    internal long Position { get; private set; }

    internal void Reset()
    {
        Position = 0;
        cursor = 0;
    }

    private byte[] GetDestination()
    {
        var index = (int)(cursor / SegmentSize);
        if (index == segments.Count)
        {
            // Allocate sequentially, never from the size of a large declaration.
            var length = AllocationLength(index);
            segments.Add(IsPooled(length) ? RarBuffer.RentCleared(length) : new byte[length]);
        }
        return segments[index];
    }

    private int SegmentLength(int index) =>
        (int)Math.Min(SegmentSize, Capacity - (long)index * SegmentSize);

    private int AllocationLength(int index) =>
        index == 0 ? Math.Max(0x40000, SegmentLength(index)) : SegmentLength(index);

    // An exact-sized tail avoids rounding a fractional allocation up to a pool bucket.
    private static bool IsPooled(int length) => (length & (length - 1)) == 0;

    private void Advance(int count)
    {
        Position = checked(Position + count);
        cursor += count;
        if (cursor == Capacity)
        {
            cursor = 0;
        }
    }

    internal void Put(byte value)
    {
        GetDestination()[(int)(cursor % SegmentSize)] = value;
        Advance(1);
    }

    // The caller may consume at most one contiguous piece per call.
    internal ArraySegment<byte> Read(long position, long count)
    {
        if (
            position < 0
            || Position - position > Capacity
            || count <= 0
            || count > Position - position
        )
        {
            throw new InvalidFormatException("RAR read exceeds available history.");
        }
        var offset = position % Capacity;
        var index = (int)(offset / SegmentSize);
        var start = (int)(offset % SegmentSize);
        return new ArraySegment<byte>(
            segments[index],
            start,
            (int)Math.Min(count, SegmentLength(index) - start)
        );
    }

    internal void CopyMatch(long distance, int length)
    {
        if (distance <= 0 || distance > Position || distance > Capacity)
        {
            throw new InvalidFormatException("RAR match distance exceeds available history.");
        }
        while (length > 0)
        {
            var source = (cursor >= distance ? cursor : cursor + Capacity) - distance;
            var src = segments[(int)(source / SegmentSize)];
            var dst = GetDestination();
            var from = (int)(source % SegmentSize);
            var to = (int)(cursor % SegmentSize);
            var count = Math.Min(length, Math.Min(SegmentSize - from, SegmentSize - to));
            count = (int)Math.Min(count, Capacity - Math.Max(cursor, source));
            // LZ copies can expand a short pattern from bytes just produced.
            if (distance == 1)
            {
                dst.AsSpan(to, count).Fill(src[from]);
            }
            else if (distance < count)
            {
                for (var i = 0; i < count; i++)
                {
                    dst[to + i] = src[from + i];
                }
            }
            else
            {
                src.AsSpan(from, count).CopyTo(dst.AsSpan(to, count));
            }
            Advance(count);
            length -= count;
        }
    }

    internal void CopyTo(long position, Span<byte> destination)
    {
        while (!destination.IsEmpty)
        {
            var piece = Read(position, destination.Length);
            piece.AsSpan().CopyTo(destination);
            destination = destination.Slice(piece.Count);
            position += piece.Count;
        }
    }

    public void Dispose()
    {
        for (var i = 0; i < segments.Count; i++)
        {
            if (IsPooled(AllocationLength(i)))
            {
                ArrayPool<byte>.Shared.Return(segments[i]);
            }
        }
        segments.Clear();
        Reset();
    }
}
