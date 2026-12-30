using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Crypto;
using SharpCompress.IO;

namespace SharpCompress.Common.GZip;

internal sealed partial class GZipChecksumValidationStream
    : AsyncDisposableStream,
        IEntryChecksum,
        IFaultableStream,
        IStreamStack
{
    private readonly Stream _source;
    private readonly Stream _rawStream;
    private readonly string _entryName;
    private readonly uint? _expectedCrc;
    private readonly uint? _expectedSize;
    private readonly uint[] _crc32Table;
    private uint _seed = Crc32Stream.DEFAULT_SEED;
    private uint _size;
    private bool _validated;
    private bool _validating;
    private bool _disposed;

    Stream IStreamStack.BaseStream() => _source;

    bool IFaultableStream.IsFaulted =>
        _validating || _source is IFaultableStream { IsFaulted: true };

    void IEntryChecksum.DisableCheck() => _validated = true;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _source.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await _source.DisposeAsync().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    internal GZipChecksumValidationStream(
        Stream source,
        Stream rawStream,
        string? entryName,
        uint? expectedCrc,
        uint? expectedSize
    )
    {
        _source = source;
        _rawStream = rawStream;
        _entryName = string.IsNullOrEmpty(entryName) ? "Entry" : entryName!;
        _expectedCrc = expectedCrc;
        _expectedSize = expectedSize;
        _crc32Table = Crc32Stream.InitializeTable(Crc32Stream.DEFAULT_POLYNOMIAL);
    }

    public override bool CanRead => _source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _source.Length;

    public override long Position
    {
        get => _source.Position;
        set => throw new NotSupportedException();
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override Task FlushAsync(CancellationToken cancellationToken) =>
        _source.FlushAsync(cancellationToken);

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        var read = await _source
            .ReadAsync(buffer, offset, count, cancellationToken)
            .ConfigureAwait(false);
        if (count != 0)
        {
            if (read == 0)
            {
                await ValidateAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateAndValidateAtEof(buffer.AsSpan(offset, read), read);
            }
        }
        return read;
    }

#if !LEGACY_DOTNET
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var read = await _source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (!buffer.IsEmpty)
        {
            if (read == 0)
            {
                await ValidateAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
#if SYNC_ONLY
                UpdateAndValidateAtEof(buffer[..read], read);
#else
                UpdateAndValidateAtEof(buffer.Span[..read], read);
#endif
            }
        }
        return read;
    }
#endif

    public override int ReadByte()
    {
        var value = _source.ReadByte();
        if (value == -1)
        {
            Validate();
        }
        else
        {
            _seed = Crc32Stream.CalculateCrc(_crc32Table, _seed, (byte)value);
            _size++;
        }

        return value;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    private void UpdateAndValidateAtEof(ReadOnlySpan<byte> buffer, int read)
    {
        if (read > 0)
        {
            _seed = Crc32Stream.CalculateCrc(_crc32Table, _seed, buffer);
            _size += unchecked((uint)read);
            return;
        }

        Validate();
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask ValidateAsync(CancellationToken cancellationToken)
    {
        if (_validated)
        {
            return;
        }
        // A failed trailer read cannot be retried by draining on disposal.
        _validating = true;
        if (_expectedCrc.HasValue && _expectedSize.HasValue)
        {
            ValidateValues(_expectedCrc.Value, _expectedSize.Value);
            _validated = true;
            _validating = false;
            return;
        }

#if SYNC_ONLY
        Span<byte> trailer = stackalloc byte[8];
#else
        var trailer = new byte[8];
#endif
        if (!await _rawStream.ReadFullyAsync(trailer, cancellationToken).ConfigureAwait(false))
        {
            throw new IncompleteArchiveException("Unexpected end of GZIP trailer.");
        }
        ValidateValues(
            BinaryPrimitives.ReadUInt32LittleEndian(trailer),
            BinaryPrimitives.ReadUInt32LittleEndian(((ReadOnlySpan<byte>)trailer)[4..])
        );

        // Only the built-in decoder continues with the next member. Don't report a successful
        // partial extraction.
#if SYNC_ONLY
        Span<byte> signature = stackalloc byte[2];
#else
        var signature = new byte[2];
#endif
        if (
            await _rawStream.ReadFullyAsync(signature, cancellationToken).ConfigureAwait(false)
            && signature[0] == 0x1f
            && signature[1] == 0x8b
        )
        {
            throw new InvalidFormatException(
                "Concatenated GZIP members are not supported with a custom DEFLATE provider."
            );
        }
        _validated = true;
        _validating = false;
    }

    private void ValidateValues(uint expectedCrc, uint expectedSize)
    {
        var actualCrc = ~_seed;
        if (actualCrc != expectedCrc)
        {
            throw new InvalidFormatException(
                $"CRC mismatch for entry '{_entryName}'. Expected 0x{expectedCrc:X8}, actual 0x{actualCrc:X8}."
            );
        }

        if (_size != expectedSize)
        {
            throw new InvalidFormatException(
                $"Size mismatch for entry '{_entryName}'. Expected {expectedSize}, actual {_size}."
            );
        }
    }
}
