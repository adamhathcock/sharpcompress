using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
    private byte[] destination = Array.Empty<byte>();
    private int offset;
    private int limit;
    private long segmentStart;
    private long absoluteStart;

    internal Rar5Window(long capacity) => Capacity = capacity;

    internal long Capacity { get; }
    internal long Position => absoluteStart + offset;

    internal void Reset()
    {
        destination = Array.Empty<byte>();
        offset = limit = 0;
        segmentStart = absoluteStart = 0;
    }

    // Only move to the next segment on the first write into it. Finishing
    // exactly at a boundary must not cause an extra allocation.
    private void MoveToNextSegment()
    {
        absoluteStart = checked(absoluteStart + offset);
        segmentStart += offset;
        if (segmentStart == Capacity)
        {
            segmentStart = 0;
        }
        var index = (int)(segmentStart / SegmentSize);
        if (index == segments.Count)
        {
            // Allocate sequentially, never from the size of a large declaration.
            var length = AllocationLength(index);
            segments.Add(IsPooled(length) ? RarBuffer.RentCleared(length) : new byte[length]);
        }
        destination = segments[index];
        limit = SegmentLength(index);
        offset = 0;
    }

    private int SegmentLength(int index) =>
        (int)Math.Min(SegmentSize, Capacity - (long)index * SegmentSize);

    private int AllocationLength(int index) =>
        index == 0 ? Math.Max(0x40000, SegmentLength(index)) : SegmentLength(index);

    // An exact-sized tail avoids rounding a fractional allocation up to a pool bucket.
    private static bool IsPooled(int length) => (length & (length - 1)) == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Put(byte value)
    {
        if (offset == limit)
        {
            MoveToNextSegment();
        }
        destination[offset++] = value;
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
        // Short matches entirely within the active segment need no circular
        // address calculation. A forward copy also handles overlapping matches.
        if (length <= 16 && distance > 0 && distance <= offset && length <= limit - offset)
        {
            var buffer = destination;
            var from = offset - (int)distance;
            for (var i = 0; i < length; i++)
            {
                buffer[offset + i] = buffer[from + i];
            }
            offset += length;
            return;
        }
        CopySegmentedMatch(distance, length);
    }

    private void CopySegmentedMatch(long distance, int length)
    {
        if (distance <= 0 || distance > Position || distance > Capacity)
        {
            throw new InvalidFormatException("RAR match distance exceeds available history.");
        }
        while (length > 0)
        {
            if (offset == limit)
            {
                MoveToNextSegment();
            }
            var cursor = segmentStart + offset;
            var source = (cursor >= distance ? cursor : cursor + Capacity) - distance;
            var src = segments[(int)(source / SegmentSize)];
            var dst = destination;
            var from = (int)(source % SegmentSize);
            var to = offset;
            var count = Math.Min(length, Math.Min(SegmentSize - from, limit - to));
            count = (int)Math.Min(count, Capacity - source);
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
            offset += count;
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
