using System;
using System.Buffers;
using System.IO;

namespace SharpCompress.Common.Zip;

internal enum CryptoMode
{
    Encrypt,
    Decrypt,
}

internal partial class PkwareTraditionalCryptoStream : Stream
{
    private const int WriteBufferSize = 8192;
    private readonly PkwareTraditionalEncryptionData _encryptor;
    private readonly CryptoMode _mode;
    private readonly Stream _stream;
    private readonly ArrayPool<byte> _pool;
    private byte[]? _writeBuffer;
    private bool _isDisposed;

    public PkwareTraditionalCryptoStream(
        Stream stream,
        PkwareTraditionalEncryptionData encryptor,
        CryptoMode mode,
        ArrayPool<byte>? pool = null
    )
    {
        _encryptor = encryptor;
        _stream = stream;
        _mode = mode;
        _pool = pool ?? ArrayPool<byte>.Shared;
    }

    private byte[]? _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override bool CanRead => !_isDisposed && _mode == CryptoMode.Decrypt;

    public override bool CanSeek => false;

    public override bool CanWrite => !_isDisposed && _mode == CryptoMode.Encrypt;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
        if (CanWrite)
        {
            _stream.Flush();
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(PkwareTraditionalCryptoStream));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;
            if (_writeBuffer is not null)
            {
                _pool.Return(_writeBuffer, clearArray: true);
                _writeBuffer = null;
            }
            _stream.Dispose();
        }
        base.Dispose(disposing);
    }
}
