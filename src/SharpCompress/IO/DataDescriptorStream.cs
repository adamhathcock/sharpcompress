using System;
using System.Buffers.Binary;
using System.IO;
using SharpCompress.Common;

namespace SharpCompress.IO;

public class DataDescriptorStream : Stream, IStreamStack
{
    Stream IStreamStack.BaseStream() => _stream;

    private readonly Stream _stream;
    private readonly bool _usesZip64Sizes;
    private long _start;
    private bool _isDisposed;
    private bool _done;
    private byte[]? _descriptor;

    private static byte[] _dataDescriptorMarker = new byte[] { 0x50, 0x4b, 0x07, 0x08 };
    private const int _dataDescriptorSize = 24;

    public DataDescriptorStream(Stream stream)
        : this(stream, usesZip64Sizes: false) { }

    internal DataDescriptorStream(Stream stream, bool usesZip64Sizes)
    {
        _stream = stream;
        _usesZip64Sizes = usesZip64Sizes;
        _start = _stream.Position;
        _done = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        base.Dispose(disposing);
        if (disposing)
        {
            _stream.Dispose();
        }
    }

    private byte[]? _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override void Flush() { }

    public override long Length => _stream.Length;

    public override long Position
    {
        get => _stream.Position - _start;
        set => _stream.Position = value;
    }

    private bool validate_data_descriptor(byte[] buffer, int offset, int length, long size)
    {
        if (length < 16)
        {
            return false;
        }

        for (var i = 0; i < _dataDescriptorMarker.Length; i++)
        {
            if (buffer[offset + i] != _dataDescriptorMarker[i])
            {
                return false;
            }
        }

        // At the start of the entry the only possible descriptor is for empty data,
        // whose CRC32 is zero. A nonzero CRC here belongs to the payload.
        if (size == 0 && BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 4, 4)) != 0)
        {
            return false;
        }

        var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 8, 4));
        var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(
            buffer.AsSpan(offset + 12, 4)
        );

        if (length >= _dataDescriptorSize)
        {
            var uncompressed64Bit = BinaryPrimitives.ReadInt64LittleEndian(
                buffer.AsSpan(offset + 16, 8)
            );
            var test64Bit = ((long)uncompressedSize << 32) | compressedSize;

            if (test64Bit == size && test64Bit == uncompressed64Bit)
            {
                return true;
            }
        }

        // A declared ZIP64 descriptor cannot end halfway through its size fields.
        return !_usesZip64Sizes && compressedSize == size && compressedSize == uncompressedSize;
    }

    // Reads the descriptor that would start at position, then returns to where the stream was.
    private bool IsDataDescriptorAt(long position)
    {
        var current = _stream.Position;
        _stream.Position = position;
        // Most descriptors fit in the caller's buffer. Only split markers need scratch.
        var descriptor = _descriptor ??= new byte[_dataDescriptorSize];
        var length = 0;
        int read;
        while (
            length < descriptor.Length
            && (read = _stream.Read(descriptor, length, descriptor.Length - length)) > 0
        )
        {
            length += read;
        }
        _stream.Position = current;

        return validate_data_descriptor(descriptor, 0, length, position - _start);
    }

    private static bool StartsLikeMarker(byte[] buffer, int offset, int length)
    {
        var compare = Math.Min(length, _dataDescriptorMarker.Length);
        for (var i = 0; i < compare; i++)
        {
            if (buffer[offset + i] != _dataDescriptorMarker[i])
            {
                return false;
            }
        }
        return true;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0 || _done)
        {
            return 0;
        }

        var read = _stream.Read(buffer, offset, count);
        if (read == 0)
        {
            throw new IncompleteArchiveException(
                "Unexpected end of ZIP entry data before its data descriptor."
            );
        }

        for (var i = 0; i < read; i++)
        {
            var remaining = read - i;
            if (!StartsLikeMarker(buffer, offset + i, remaining))
            {
                continue;
            }

            if (remaining >= _dataDescriptorSize)
            {
                // The whole descriptor is in this buffer: decide here.
                if (
                    validate_data_descriptor(
                        buffer,
                        offset + i,
                        remaining,
                        _stream.Position - remaining - _start
                    )
                )
                {
                    _stream.Position -= remaining;
                    _done = true;
                    return i;
                }
                continue;
            }

            if (i > 0)
            {
                // A marker may start here but runs past this buffer. Return the data before
                // it, so that the next read starts at the possible marker.
                _stream.Position -= remaining;
                return i;
            }

            // The possible marker starts this read. Look at its bytes in the stream, so that
            // a read never returns 0 for data that only looks like the start of a marker.
            var position = _stream.Position - remaining;
            if (IsDataDescriptorAt(position))
            {
                _stream.Position = position;
                _done = true;
                return 0;
            }
        }

        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
