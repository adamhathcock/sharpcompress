using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Common;

public partial class EntryStream
{
    /// <summary>
    /// When reading a stream from OpenEntryStream, the stream must be completed so use this to finish reading the entire entry.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public async ValueTask SkipEntryAsync(CancellationToken cancellationToken = default)
    {
        DisableCrcCheck();
        await this.SkipAsync(cancellationToken).ConfigureAwait(false);
        _completed = true;
    }

    public override async ValueTask DisposeAsync()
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
                await SkipEntryAsync().ConfigureAwait(false);
            }
            if (!failed && DecoderToRewind() is { } decoder)
            {
                await decoder.FlushAsync().ConfigureAwait(false);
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
            await base.DisposeAsync().ConfigureAwait(false);
            try
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
            catch when (failed || _preserveFailure)
            {
                // Preserve the original read, drain or rewind failure.
            }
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
        ThrowIfReadFailed();
        try
        {
            var read = await _stream
                .ReadAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0 && count > 0)
            {
                _completed = true;
            }
            return read;
        }
        catch (SharpCompressException)
        {
            _readFailed = true;
            throw;
        }
    }

#if !LEGACY_DOTNET
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfReadFailed();
        try
        {
            var read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0 && !buffer.IsEmpty)
            {
                _completed = true;
            }
            return read;
        }
        catch (SharpCompressException)
        {
            _readFailed = true;
            throw;
        }
    }
#endif
}
