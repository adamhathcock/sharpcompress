using System;
using System.IO;
using SharpCompress.Common;

namespace SharpCompress.IO;

internal partial class ReadOnlySubStream : Stream, IStreamStack, IFaultableStream
{
    Stream IStreamStack.BaseStream() => _stream;

    bool IFaultableStream.IsFaulted =>
        _endedEarly || _stream is IFaultableStream { IsFaulted: true };

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private long _position;
    private bool _endedEarly;

    public ReadOnlySubStream(Stream stream, long bytesToRead, bool leaveOpen = true)
        : this(stream, null, bytesToRead, leaveOpen) { }

    public ReadOnlySubStream(Stream stream, long? origin, long bytesToRead, bool leaveOpen = true)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _leaveOpen = leaveOpen;

        if (origin != null && stream.Position != origin.Value)
        {
            stream.Position = origin.Value;
        }
        BytesLeftToRead = bytesToRead;
        _position = 0;
    }

    private long BytesLeftToRead { get; set; }

    internal bool IsFullyRead => BytesLeftToRead <= 0;

    /// <summary>
    /// Throw when the inner stream ends before <c>bytesToRead</c> bytes. Set this for entries
    /// with a declared size, where a decoder that stops early means damaged data.
    /// </summary>
    internal bool ThrowOnEarlyEnd { get; init; }

    private int CheckEnd(int read, int requested)
    {
        if (read == 0 && requested > 0 && BytesLeftToRead > 0 && ThrowOnEarlyEnd)
        {
            _endedEarly = true;
            throw new IncompleteArchiveException(
                $"Entry data ended {BytesLeftToRead} bytes before its declared size."
            );
        }
        return read;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override void Flush() { }

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position; //allow position to be read (XZ uses this to calculate alignment)
        set => throw new NotSupportedException();
    }

    public override int ReadByte()
    {
        if (BytesLeftToRead <= 0)
        {
            return -1;
        }
        var value = _stream.ReadByte();
        if (value != -1)
        {
            --BytesLeftToRead;
            _position++;
        }
        else
        {
            CheckEnd(0, 1);
        }
        return value;
    }

#if !LEGACY_DOTNET
    // Not generated from ReadAsync(Memory<byte>): the generator emits `.Span` on the sliced
    // argument, which is already a Span<byte> once the parameter is converted.
    public override int Read(Span<byte> buffer)
    {
        var sliceLen = BytesLeftToRead < buffer.Length ? BytesLeftToRead : buffer.Length;
        var read = CheckEnd(_stream.Read(buffer.Slice(0, (int)sliceLen)), (int)sliceLen);
        if (read > 0)
        {
            BytesLeftToRead -= read;
            _position += read;
        }
        return read;
    }
#endif

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen)
        {
            _stream.Dispose();
        }
        base.Dispose(disposing);
    }
}
