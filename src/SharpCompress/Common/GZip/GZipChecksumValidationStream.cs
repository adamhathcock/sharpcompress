using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Crypto;

namespace SharpCompress.Common.GZip;

internal sealed partial class GZipChecksumValidationStream : Stream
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
    private readonly Func<Stream?>? _bufferedInput;

    internal GZipChecksumValidationStream(
        Stream source,
        Stream rawStream,
        string? entryName,
        uint? expectedCrc,
        uint? expectedSize,
        Func<Stream?>? bufferedInput = null
    )
    {
        _source = source;
        _rawStream = rawStream;
        _entryName = string.IsNullOrEmpty(entryName) ? "Entry" : entryName!;
        _expectedCrc = expectedCrc;
        _expectedSize = expectedSize;
        _bufferedInput = bufferedInput;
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
        if (_expectedCrc.HasValue && _expectedSize.HasValue)
        {
            ValidateValues(_expectedCrc.Value, _expectedSize.Value);
            _validated = true;
            return;
        }

        // The inflater may have read ahead beyond the final compressed bit.
        using var buffered = _bufferedInput?.Invoke();
#if SYNC_ONLY
        Span<byte> trailer = stackalloc byte[8];
#else
        var trailer = new byte[8];
#endif
        if (
            !await ReadTrailerBytesAsync(buffered, trailer, 8, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            throw new IncompleteArchiveException("Unexpected end of GZIP trailer.");
        }
        ValidateValues(
            BinaryPrimitives.ReadUInt32LittleEndian(trailer),
            BinaryPrimitives.ReadUInt32LittleEndian(((ReadOnlySpan<byte>)trailer)[4..])
        );

        // GZipReader yields one entry. Don't report a successful partial extraction.
        var hasSignature = await ReadTrailerBytesAsync(buffered, trailer, 2, cancellationToken)
            .ConfigureAwait(false);
        if (hasSignature && trailer[0] == 0x1f && trailer[1] == 0x8b)
        {
            throw new InvalidFormatException("Concatenated GZIP members are not supported.");
        }
        _validated = true;
    }

    private bool ReadTrailerBytes(Stream? buffered, Span<byte> buffer, int length)
    {
        var count = buffered?.Read(buffer[..length]) ?? 0;
        return count == length || _rawStream.ReadFully(buffer[count..length]);
    }

    private async ValueTask<bool> ReadTrailerBytesAsync(
        Stream? buffered,
        byte[] buffer,
        int length,
        CancellationToken cancellationToken
    )
    {
        var count = buffered?.Read(buffer, 0, length) ?? 0;
        return count == length
            || await _rawStream
                .ReadFullyAsync(buffer, count, length - count, cancellationToken)
                .ConfigureAwait(false);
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
