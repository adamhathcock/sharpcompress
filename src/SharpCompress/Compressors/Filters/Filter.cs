using System;
using System.IO;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Filters;

internal abstract partial class Filter : Stream, IFaultableStream
{
    protected bool _isEncoder;
    protected Stream _baseStream;

    // A filter only transforms bytes, so it is faulted when the decoder it reads from is.
    bool IFaultableStream.IsFaulted => _baseStream is IFaultableStream { IsFaulted: true };

    private readonly byte[] _tail;
    private readonly byte[] _window;
    private byte[]? _singleByte;
    private int _transformed;
    private int _read;
    private bool _endReached;
    private bool _isDisposed;

    protected Filter(bool isEncoder, Stream baseStream, int lookahead)
    {
        _isEncoder = isEncoder;
        _baseStream = baseStream;
        _tail = new byte[lookahead - 1];
        _window = new byte[_tail.Length * 2];
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        base.Dispose(disposing);
        _baseStream.Dispose();
    }

    public override bool CanRead => !_isEncoder;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override bool CanSeek => false;

    public override bool CanWrite => _isEncoder;

    public override void Flush() { }

    public override long Length => _baseStream.Length;

    public override long Position
    {
        get => _baseStream.Position;
        set => throw new NotSupportedException();
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected abstract int Transform(Span<byte> buffer);

    // The tail can contain both transformed output and unprocessed lookahead.
    private int StartRead(Span<byte> buffer, out int inSize)
    {
        var ready = Math.Min(_transformed, buffer.Length);
        _transformed -= ready;
        var copied = Math.Min(_read, buffer.Length);
        _tail.AsSpan(0, copied).CopyTo(buffer);
        _read -= copied;
        _tail.AsSpan(copied, _read).CopyTo(_tail);
        inSize = copied - ready;
        return ready;
    }

    private void FinishRead(Span<byte> input)
    {
        if (input.Length > _tail.Length)
        {
            input = input.Slice(Transform(input));
        }
        if (input.IsEmpty)
        {
            return;
        }

        // Complete the instruction straddling the caller's buffer and the tail.
        var window = _window.AsSpan(0, input.Length + _read);
        input.CopyTo(window);
        _tail.AsSpan(0, _read).CopyTo(window.Slice(input.Length));
        var processed = window.Length > _tail.Length ? Transform(window) : window.Length;
        _transformed = Math.Max(0, processed - input.Length);
        window.Slice(0, input.Length).CopyTo(input);
        window.Slice(input.Length).CopyTo(_tail);
    }

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer)
    {
        var ready = StartRead(buffer, out var inSize);
        buffer = buffer.Slice(ready);
        if (buffer.IsEmpty)
        {
            return ready;
        }
        while (!_endReached && inSize < buffer.Length)
        {
            var read = _baseStream.Read(buffer.Slice(inSize));
            inSize += read;
            _endReached = read == 0;
        }
        while (!_endReached && _read < _tail.Length)
        {
            var read = _baseStream.Read(_tail, _read, _tail.Length - _read);
            _read += read;
            _endReached = read == 0;
        }
        FinishRead(buffer.Slice(0, inSize));
        return ready + inSize;
    }
#endif
}
