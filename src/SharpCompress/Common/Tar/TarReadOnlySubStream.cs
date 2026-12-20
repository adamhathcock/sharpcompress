using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Tar;

internal partial class TarReadOnlySubStream : AsyncDisposableStream, IFaultableStream
{
    private readonly Stream _stream;

    // Reader entries are drained by EntryStream unless the reader was cancelled.
    // Direct archive streams own their own alignment.
    private readonly bool _drainOnDispose;

    private bool _isDisposed;
    private bool _isPositionedAtNextEntry;
    private long _amountRead;

    public TarReadOnlySubStream(Stream stream, long bytesToRead, bool drainOnDispose = true)
    {
        _stream = stream;
        _drainOnDispose = drainOnDispose;
        BytesLeftToRead = bytesToRead;
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
        {
            base.Dispose(disposing);
            return;
        }

        _isDisposed = true;
        if (disposing && _drainOnDispose)
        {
            AdvanceToNextHeader();
        }
        base.Dispose(disposing);
    }

    public override async System.Threading.Tasks.ValueTask DisposeAsync()
    {
        if (_isDisposed)
        {
            await base.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _isDisposed = true;
        if (_drainOnDispose)
        {
            await AdvanceToNextHeaderAsync().ConfigureAwait(false);
        }

        GC.SuppressFinalize(this);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private long BytesLeftToRead { get; set; }

    public bool IsFaulted { get; private set; }

    // The header promised more data than the source holds: a truncated archive, or a
    // compressed tar whose decompressor stopped early. Returning 0 here would hand out a
    // short entry, and the forward-only reader would then end without an error.
    private static IncompleteArchiveException EntryDataEnded() =>
        new("Unexpected end of stream reading TAR entry data.");

    private void ThrowIfFaulted()
    {
        if (IsFaulted)
        {
            throw new InvalidOperationException("The TAR entry cannot resume after a failed read.");
        }
    }

    private void AdvanceToNextHeader()
    {
        if (_isPositionedAtNextEntry || IsFaulted)
        {
            return;
        }

        if (BytesLeftToRead > 0)
        {
            _stream.Skip(BytesLeftToRead);
            _amountRead += BytesLeftToRead;
            BytesLeftToRead = 0;
        }

        // Tar entry data is padded to 512-byte blocks, so callers that read to EOF
        // should still leave the shared archive stream positioned at the next header.
        var bytesInLastBlock = _amountRead % 512;
        if (bytesInLastBlock != 0)
        {
            _stream.Skip(512 - bytesInLastBlock);
        }

        _isPositionedAtNextEntry = true;
    }

    private async ValueTask AdvanceToNextHeaderAsync()
    {
        if (_isPositionedAtNextEntry || IsFaulted)
        {
            return;
        }

        if (BytesLeftToRead > 0)
        {
            await _stream.SkipAsync(BytesLeftToRead).ConfigureAwait(false);
            _amountRead += BytesLeftToRead;
            BytesLeftToRead = 0;
        }

        var bytesInLastBlock = _amountRead % 512;
        if (bytesInLastBlock != 0)
        {
            await _stream.SkipAsync(512 - bytesInLastBlock).ConfigureAwait(false);
        }

        _isPositionedAtNextEntry = true;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override void Flush() { }

    public override System.Threading.Tasks.Task FlushAsync(
        System.Threading.CancellationToken cancellationToken
    ) => System.Threading.Tasks.Task.CompletedTask;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int ReadByte()
    {
        ThrowIfFaulted();
        try
        {
            if (BytesLeftToRead <= 0)
            {
                AdvanceToNextHeader();
                return -1;
            }
            var value = _stream.ReadByte();
            if (value == -1)
            {
                throw EntryDataEnded();
            }
            --BytesLeftToRead;
            ++_amountRead;
            if (BytesLeftToRead == 0)
            {
                AdvanceToNextHeader();
            }
            return value;
        }
        catch
        {
            IsFaulted = true;
            throw;
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfFaulted();
        try
        {
            if (BytesLeftToRead <= 0)
            {
                await AdvanceToNextHeaderAsync().ConfigureAwait(false);
                return 0;
            }
            if (BytesLeftToRead < count)
            {
                count = (int)BytesLeftToRead;
            }
            var read = await _stream
                .ReadAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
            if (read > 0)
            {
                BytesLeftToRead -= read;
                _amountRead += read;
                if (BytesLeftToRead == 0)
                {
                    await AdvanceToNextHeaderAsync().ConfigureAwait(false);
                }
            }
            else if (count > 0)
            {
                throw EntryDataEnded();
            }
            return read;
        }
        catch
        {
            IsFaulted = true;
            throw;
        }
    }

#if !LEGACY_DOTNET
    public override async System.Threading.Tasks.ValueTask<int> ReadAsync(
        System.Memory<byte> buffer,
        System.Threading.CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfFaulted();
        try
        {
            if (BytesLeftToRead <= 0)
            {
                await AdvanceToNextHeaderAsync().ConfigureAwait(false);
                return 0;
            }
            if (BytesLeftToRead < buffer.Length)
            {
                buffer = buffer.Slice(0, (int)BytesLeftToRead);
            }
            var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
            {
                BytesLeftToRead -= read;
                _amountRead += read;
                if (BytesLeftToRead == 0)
                {
                    await AdvanceToNextHeaderAsync().ConfigureAwait(false);
                }
            }
            else if (buffer.Length > 0)
            {
                throw EntryDataEnded();
            }
            return read;
        }
        catch
        {
            IsFaulted = true;
            throw;
        }
    }
#endif

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
