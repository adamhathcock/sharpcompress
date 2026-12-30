using System;
using System.IO;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Crypto;
using SharpCompress.IO;

namespace SharpCompress.Common.SevenZip;

/// <summary>
/// Checks the CRC of a 7z entry while it is read. The check runs once the declared size has
/// been read, or on a read that returns 0. An entry that is read only in part is not checked.
/// </summary>
internal sealed partial class SevenZipCrcStream
    : Stream,
        IStreamStack,
        IEntryChecksum,
        IFaultableStream,
        IEntryBoundary
{
    private readonly Stream _stream;
    private readonly uint _expectedCrc;
    private readonly long _size;
    private readonly string _entryName;
    private readonly bool _encrypted;
    private readonly uint[] _crc32Table;
    private uint _seed = Crc32Stream.DEFAULT_SEED;
    private long _bytesRead;
    private bool _checking = true;
    private bool _crcMismatch;

    internal SevenZipCrcStream(
        Stream stream,
        uint expectedCrc,
        long size,
        string? entryName,
        bool encrypted
    )
    {
        _stream = stream;
        _expectedCrc = expectedCrc;
        _size = size;
        _entryName = string.IsNullOrEmpty(entryName) ? "Entry" : entryName!;
        _encrypted = encrypted;
        _crc32Table = Crc32Stream.InitializeTable(Crc32Stream.DEFAULT_POLYNOMIAL);
    }

    Stream IStreamStack.BaseStream() => _stream;

    bool IFaultableStream.IsFaulted =>
        _crcMismatch || _stream is IFaultableStream { IsFaulted: true };

    // A mismatch is only found after the whole entry was read, so an independent next entry
    // can still be read.
    bool IEntryBoundary.AtEntryBoundary => _crcMismatch && _bytesRead == _size;

    /// <summary>
    /// Skipped data is not returned to the caller, so it is not checked.
    /// </summary>
    void IEntryChecksum.DisableCheck() => _checking = false;

    public override bool CanRead => _stream.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => _stream.Length;

    public override long Position
    {
        get => _stream.Position;
        set => throw new NotSupportedException();
    }

    public override void Flush() { }

#if !LEGACY_DOTNET
    public override int Read(Span<byte> buffer)
    {
        var read = _stream.Read(buffer);
        return Update(buffer.Slice(0, read), buffer.Length);
    }
#endif

    public override int ReadByte()
    {
        var value = _stream.ReadByte();
        if (_checking)
        {
            if (value >= 0)
            {
                _seed = Crc32Stream.CalculateCrc(_crc32Table, _seed, (byte)value);
                Advance(1);
            }
            else
            {
                Validate();
            }
        }
        return value;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    private int Update(ReadOnlySpan<byte> data, int requested)
    {
        if (_checking)
        {
            if (!data.IsEmpty)
            {
                _seed = Crc32Stream.CalculateCrc(_crc32Table, _seed, data);
                Advance(data.Length);
            }
            else if (requested > 0)
            {
                Validate();
            }
        }
        return data.Length;
    }

    private void Advance(int count)
    {
        _bytesRead += count;
        if (_bytesRead >= _size)
        {
            Validate();
        }
    }

    private void Validate()
    {
        _checking = false;
        var actual = ~_seed;
        if (actual == _expectedCrc)
        {
            return;
        }

        _crcMismatch = true;
        var exception = new InvalidFormatException(
            $"CRC mismatch for entry '{_entryName}'. Expected 0x{_expectedCrc:X8}, actual 0x{actual:X8}."
        );
        // Like the 7z metadata: AES has no password check, so the cause can be either.
        throw _encrypted ? EncryptedDecoderStream.DecodingException(exception) : exception;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stream.Dispose();
        }
        base.Dispose(disposing);
    }
}
