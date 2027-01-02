#nullable disable

using System;
using System.Buffers;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Rar;

internal partial class RarStream : AsyncDisposableStream, IFaultableStream, IEntryBoundary
{
    public bool IsFaulted { get; private set; }
    public bool AtEntryBoundary { get; private set; }

    protected InvalidFormatException ChecksumMismatch(string message)
    {
        IsFaulted = true;
        AtEntryBoundary = _position == Length && readStream.PartConsumed;
        return new InvalidFormatException(message);
    }

    private readonly IRarUnpack unpack;
    private readonly FileHeader fileHeader;
    private readonly MultiVolumeReadOnlyStreamBase readStream;

    // What the unpacker reads: readStream, or the decrypted data of readStream.
    private readonly Stream packedStream;

    private bool fetch;

    private byte[] tmpBuffer = ArrayPool<byte>.Shared.Rent(65536);
    private int tmpOffset;
    private int tmpCount;

    private byte[] outBuffer;
    private int outOffset;
    private int outCount;
    private int outTotal;
    private bool initialized;
    private bool isDisposed;
    private long _position;

    public RarStream(
        IRarUnpack unpack,
        FileHeader fileHeader,
        MultiVolumeReadOnlyStreamBase readStream
    )
    {
        this.unpack = unpack;
        this.fileHeader = fileHeader;
        this.readStream = readStream;
        packedStream = readStream.Decryptor is { } decryptor
            ? new RarCryptoWrapper(readStream, decryptor)
            : readStream;
    }

    public void Initialize()
    {
        if (initialized)
        {
            return;
        }

        fetch = true;
        unpack.DoUnpack(fileHeader, packedStream, this);
        fetch = false;
        initialized = true;
        _position = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !isDisposed)
        {
            ReleaseReadBuffer();
            readStream.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ReleaseReadBuffer()
    {
        isDisposed = true;
        ArrayPool<byte>.Shared.Return(tmpBuffer);
        tmpBuffer = null;
        if (packedStream != readStream)
        {
            packedStream.Dispose();
        }
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override void Flush() { }

    // For split input from stdin, only the final part may declare the unpacked size.
    public override long Length =>
        fileHeader.IsSizeUnknown
            ? readStream.CurrentHeader.UncompressedSize
            : fileHeader.UncompressedSize;

    //commented out code always returned the length of the file
    public override long Position
    {
        get => _position; /* fileHeader.UncompressedSize - unpack.DestSize;*/
        set => throw new NotSupportedException();
    }

    private byte[] _singleByte;

    public override int ReadByte() => this.ReadSingleByte(ref _singleByte);

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowHelper.ValidateReadArguments(buffer, offset, count);
        return ReadImpl(buffer, offset, count);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (!fetch)
        {
            throw new NotSupportedException();
        }
        if (outCount > 0)
        {
            var toCopy = outCount < count ? outCount : count;
            Buffer.BlockCopy(buffer, offset, outBuffer, outOffset, toCopy);
            outOffset += toCopy;
            outCount -= toCopy;
            offset += toCopy;
            count -= toCopy;
            outTotal += toCopy;
        }
        if (count > 0)
        {
            EnsureBufferCapacity(count);
            Buffer.BlockCopy(buffer, offset, tmpBuffer, tmpCount, count);
            tmpCount += count;
            tmpOffset = 0;
            unpack.Suspended = true;
        }
        else
        {
            unpack.Suspended = false;
        }
    }

    private void EnsureBufferCapacity(int count)
    {
        if (this.tmpBuffer.Length < this.tmpCount + count)
        {
            var newLength =
                this.tmpBuffer.Length * 2 > this.tmpCount + count
                    ? this.tmpBuffer.Length * 2
                    : this.tmpCount + count;
            var newBuffer = ArrayPool<byte>.Shared.Rent(newLength);
            Buffer.BlockCopy(this.tmpBuffer, 0, newBuffer, 0, this.tmpCount);
            var oldBuffer = this.tmpBuffer;
            this.tmpBuffer = newBuffer;
            ArrayPool<byte>.Shared.Return(oldBuffer);
        }
    }
}
