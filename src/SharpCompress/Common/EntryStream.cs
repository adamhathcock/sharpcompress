using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace SharpCompress.Common;

public partial class EntryStream : AsyncDisposableStream
{
    private readonly IReader _reader;
    private readonly Stream _stream;
    private readonly bool _rewindDecoderOnDispose;
    private bool _completed;
    private bool _isDisposed;
    private bool _preserveFailure;
    private bool _readFailed;

    // A caller inside the library has already observed a copy or skip failure.
    // Still attempt normal cleanup, but don't replace the exception being propagated.
    internal void PreserveFailure() => _preserveFailure = true;

    internal EntryStream(IReader reader, Stream stream, bool rewindDecoderOnDispose = true)
    {
        _reader = reader;
        _stream = stream;
        _rewindDecoderOnDispose = rewindDecoderOnDispose;
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;
        var failed = CheckForFault();
        try
        {
            if (!failed && !_reader.Cancelled && !_completed)
            {
                SkipEntry();
            }
            if (!failed)
            {
                DecoderToRewind()?.Flush();
            }
        }
        catch
        {
            failed = true;
            CancelUnlessAtBoundary();
            if (!_preserveFailure)
            {
                throw;
            }
        }
        finally
        {
            base.Dispose(disposing);
            try
            {
                _stream.Dispose();
            }
            catch when (failed || _preserveFailure)
            {
                // Preserve the original read, drain or rewind failure.
            }
        }
    }

    private bool CheckForFault()
    {
        if (!_readFailed && _stream is not IFaultableStream { IsFaulted: true })
        {
            return false;
        }
        CancelUnlessAtBoundary();
        return true;
    }

    private void ThrowIfReadFailed()
    {
        if (_readFailed)
        {
            throw new InvalidOperationException("The entry cannot be read after a failed read.");
        }
    }

    private void CancelUnlessAtBoundary()
    {
        if (_stream is not IEntryBoundary { AtEntryBoundary: true } || _reader.Entry.IsSolid)
        {
            _reader.Cancel();
        }
    }

    private void DisableCrcCheck() => (_stream as IEntryChecksum)?.DisableCheck();

    private Stream? DecoderToRewind()
    {
        // Deflate and LZMA can read past the entry. Only rewind at a valid boundary.
        if (_reader.Cancelled || !_rewindDecoderOnDispose || _stream is not IStreamStack stack)
        {
            return null;
        }
        return (Stream?)stack.GetStream<Compressors.Deflate.DeflateStream>()
            ?? stack.GetStream<Compressors.LZMA.LzmaStream>();
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override void Flush() { }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Length => _stream.Length;

    public override long Position
    {
        get => _stream.Position; //throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int ReadByte()
    {
        ThrowIfReadFailed();
        try
        {
            var value = _stream.ReadByte();
            if (value == -1)
            {
                _completed = true;
            }
            return value;
        }
        catch (SharpCompressException)
        {
            _readFailed = true;
            throw;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => throw new NotSupportedException();
}
