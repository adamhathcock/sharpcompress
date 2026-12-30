#nullable disable

// ZlibBaseStream.cs
// ------------------------------------------------------------------
//
// Copyright (c) 2009 Dino Chiesa and Microsoft Corporation.
// All rights reserved.
//
// This code module is part of DotNetZip, a zipfile class library.
//
// ------------------------------------------------------------------
//
// This code is licensed under the Microsoft Public License.
// See the file License.txt for the license details.
// More info on: http://dotnetzip.codeplex.com
//
// ------------------------------------------------------------------
//
// last saved (in emacs):
// Time-stamp: <2009-October-28 15:45:15>
//
// ------------------------------------------------------------------
//
// This module defines the ZlibBaseStream class, which is an intnernal
// base class for DeflateStream, ZlibStream and GZipStream.
//
// ------------------------------------------------------------------

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;

namespace SharpCompress.Compressors.Deflate;

internal enum ZlibStreamFlavor
{
    ZLIB = 1950,
    DEFLATE = 1951,
    GZIP = 1952,
}

internal partial class ZlibBaseStream : Stream, IStreamStack
{
    Stream IStreamStack.BaseStream() => _stream;

    protected internal ZlibCodec _z; // deferred init... new ZlibCodec();

    protected internal StreamMode _streamMode = StreamMode.Undefined;
    protected internal FlushType _flushMode;
    protected internal ZlibStreamFlavor _flavor;
    protected internal CompressionMode _compressionMode;
    protected internal CompressionLevel _level;
    protected internal byte[] _workingBuffer;
    protected internal int _bufferSize = ZlibConstants.WorkingBufferSizeDefault;
    protected internal byte[] _buf1 = new byte[1];

    protected internal Stream _stream;
    protected internal CompressionStrategy Strategy = CompressionStrategy.Default;

    // workitem 7159
    private CRC32 crc;
    protected internal string _GzipFileName;
    protected internal string _GzipComment;
    protected internal DateTime? _GzipMtime;
    protected internal long _gzipHeaderByteCount;

    private Encoding _encoding;
    private readonly bool _leaveOpen;

    internal int Crc32 => crc?.Crc32Result ?? 0;

    // Set when nothing should fail because of a GZIP trailer: format detection reads only a
    // prefix, and extraction can be asked not to check the CRC.
    internal bool SkipTrailerValidation { get; set; }

    // The entry of a flat .gz file. It is named in errors, which are then archive errors.
    private string _gzipEntryName;
    private bool _gzipHeaderRead;

    public ZlibBaseStream(
        Stream stream,
        CompressionMode compressionMode,
        CompressionLevel level,
        ZlibStreamFlavor flavor,
        Encoding encoding
    )
        : this(stream, compressionMode, level, flavor, leaveOpen: false, encoding) { }

    public ZlibBaseStream(
        Stream stream,
        CompressionMode compressionMode,
        CompressionLevel level,
        ZlibStreamFlavor flavor,
        bool leaveOpen,
        Encoding encoding
    )
    {
        _flushMode = FlushType.None;
        _leaveOpen = leaveOpen;

        //this._workingBuffer = new byte[WORKING_BUFFER_SIZE_DEFAULT];
        _stream = stream;
        _compressionMode = compressionMode;
        _flavor = flavor;
        _level = level;

        _encoding = encoding;

        // workitem 7159
        if (flavor == ZlibStreamFlavor.GZIP)
        {
            crc = new CRC32();
        }
    }

    // GZipFilePart parses the first header itself, to get the name and time of the entry.
    internal void ContinueAfterGzipHeader()
    {
        _encoding ??= Encoding.UTF8;
        _flavor = ZlibStreamFlavor.GZIP;
        _gzipHeaderRead = true;
        SkipTrailerValidation = true;
        crc = new CRC32();
    }

    internal void ValidateGzipEntry(string entryName)
    {
        _gzipEntryName = entryName;
        SkipTrailerValidation = false;
    }

    internal void SkipGzipEntryCheck()
    {
        if (_gzipEntryName is not null)
        {
            SkipTrailerValidation = true;
        }
    }

    protected internal bool _wantCompress => (_compressionMode == CompressionMode.Compress);

    private ZlibCodec z
    {
        get
        {
            if (_z is null)
            {
                var wantRfc1950Header = (_flavor == ZlibStreamFlavor.ZLIB);
                _z = new ZlibCodec();
                if (_compressionMode == CompressionMode.Decompress)
                {
                    _z.InitializeInflate(wantRfc1950Header);
                }
                else
                {
                    _z.Strategy = Strategy;
                    _z.InitializeDeflate(_level, wantRfc1950Header);
                }
            }
            return _z;
        }
    }

    private byte[] workingBuffer => _workingBuffer ??= ArrayPool<byte>.Shared.Rent(_bufferSize);

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        // workitem 7159
        // calculate the CRC on the unccompressed data  (before writing)
        if (crc != null)
        {
            crc.SlurpBlock(buffer, offset, count);
        }

        if (_streamMode == StreamMode.Undefined)
        {
            _streamMode = StreamMode.Writer;
        }
        else if (_streamMode != StreamMode.Writer)
        {
            throw new ZlibException("Cannot Write after Reading.");
        }

        if (count == 0)
        {
            return;
        }

        // first reference of z property will initialize the private var _z
        z.InputBuffer = buffer;
        _z.NextIn = offset;
        _z.AvailableBytesIn = count;
        var done = false;
        do
        {
            _z.OutputBuffer = workingBuffer;
            _z.NextOut = 0;
            _z.AvailableBytesOut = _workingBuffer.Length;
            var rc = (_wantCompress) ? _z.Deflate(_flushMode) : _z.Inflate(_flushMode);
            if (rc != ZlibConstants.Z_OK && rc != ZlibConstants.Z_STREAM_END)
            {
                throw new ZlibException((_wantCompress ? "de" : "in") + "flating: " + _z.Message);
            }

            await _stream
                .WriteAsync(
                    _workingBuffer,
                    0,
                    _workingBuffer.Length - _z.AvailableBytesOut,
                    cancellationToken
                )
                .ConfigureAwait(false);

            done = _z.AvailableBytesIn == 0 && _z.AvailableBytesOut != 0;

            // If GZIP and de-compress, we're done when 8 bytes remain.
            if (_flavor == ZlibStreamFlavor.GZIP && !_wantCompress)
            {
                done = (_z.AvailableBytesIn == 8 && _z.AvailableBytesOut != 0);
            }
        } while (!done);
    }

    private void finish()
    {
        if (_z is null)
        {
            if (!_wantCompress || _streamMode == StreamMode.Reader)
            {
                return;
            }

            // Nothing was written, but the output still needs its final (empty) block
            _streamMode = StreamMode.Writer;
            _ = z;
        }

        if (_streamMode == StreamMode.Writer)
        {
            var done = false;
            do
            {
                _z.OutputBuffer = workingBuffer;
                _z.NextOut = 0;
                _z.AvailableBytesOut = _workingBuffer.Length;
                var rc =
                    (_wantCompress) ? _z.Deflate(FlushType.Finish) : _z.Inflate(FlushType.Finish);

                if (rc != ZlibConstants.Z_STREAM_END && rc != ZlibConstants.Z_OK)
                {
                    var verb = (_wantCompress ? "de" : "in") + "flating";
                    if (_z.Message is null)
                    {
                        throw new ZlibException(
                            String.Format(Constants.DefaultCultureInfo, "{0}: (rc = {1})", verb, rc)
                        );
                    }
                    throw new ZlibException(verb + ": " + _z.Message);
                }

                if (_workingBuffer.Length - _z.AvailableBytesOut > 0)
                {
                    _stream.Write(_workingBuffer, 0, _workingBuffer.Length - _z.AvailableBytesOut);
                }

                done = _z.AvailableBytesIn == 0 && _z.AvailableBytesOut != 0;

                // If GZIP and de-compress, we're done when 8 bytes remain.
                if (_flavor == ZlibStreamFlavor.GZIP && !_wantCompress)
                {
                    done = (_z.AvailableBytesIn == 8 && _z.AvailableBytesOut != 0);
                }
            } while (!done);

            Flush();

            // workitem 7159
            if (_flavor == ZlibStreamFlavor.GZIP)
            {
                if (_wantCompress)
                {
                    // Emit the GZIP trailer: CRC32 and  size mod 2^32
                    Span<byte> intBuf = stackalloc byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(intBuf, crc.Crc32Result);
                    _stream.Write(intBuf);
                    var c2 = (int)(crc.TotalBytesRead & 0x00000000FFFFFFFF);
                    BinaryPrimitives.WriteInt32LittleEndian(intBuf, c2);
                    _stream.Write(intBuf);
                }
                else
                {
                    throw new ZlibException("Writing with decompression is not supported.");
                }
            }
        }
        // workitem 7159
        else if (_streamMode == StreamMode.Reader)
        {
            if (
                _flavor == ZlibStreamFlavor.GZIP
                && !SkipTrailerValidation
                && !_gzipTrailerRead
                && _gzipEntryName is null
            )
            {
                if (!_wantCompress)
                {
                    // workitem 8501: handle edge case (decompress empty stream)
                    // An input that ends right after the GZIP header is truncated, not empty:
                    // it falls through to the trailer read below, which reports it.
                    if (
                        _z.TotalBytesOut == 0L
                        && !_readCompleted
                        && !_isLaterGzipMember
                        && !nomoreinput
                    )
                    {
                        return;
                    }

                    // The caller stopped before the end of the data: the next input bytes are
                    // still compressed data, not the trailer, so there is nothing to validate.
                    // A truncated stream still fails in the trailer read, because its input is
                    // exhausted.
                    if (!_readCompleted && !nomoreinput)
                    {
                        return;
                    }

                    ReadGzipTrailer();
                }
                else
                {
                    throw new ZlibException("Reading with compression is not supported.");
                }
            }
        }
    }

    private async ValueTask finishAsync(CancellationToken cancellationToken = default)
    {
        if (_z is null)
        {
            if (!_wantCompress || _streamMode == StreamMode.Reader)
            {
                return;
            }

            // Nothing was written, but the output still needs its final (empty) block
            _streamMode = StreamMode.Writer;
            _ = z;
        }

        if (_streamMode == StreamMode.Writer)
        {
            var done = false;
            do
            {
                _z.OutputBuffer = workingBuffer;
                _z.NextOut = 0;
                _z.AvailableBytesOut = _workingBuffer.Length;
                var rc =
                    (_wantCompress) ? _z.Deflate(FlushType.Finish) : _z.Inflate(FlushType.Finish);

                if (rc != ZlibConstants.Z_STREAM_END && rc != ZlibConstants.Z_OK)
                {
                    var verb = (_wantCompress ? "de" : "in") + "flating";
                    if (_z.Message is null)
                    {
                        throw new ZlibException(
                            String.Format(Constants.DefaultCultureInfo, "{0}: (rc = {1})", verb, rc)
                        );
                    }
                    throw new ZlibException(verb + ": " + _z.Message);
                }

                if (_workingBuffer.Length - _z.AvailableBytesOut > 0)
                {
                    await _stream
                        .WriteAsync(
                            _workingBuffer,
                            0,
                            _workingBuffer.Length - _z.AvailableBytesOut,
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }

                done = _z.AvailableBytesIn == 0 && _z.AvailableBytesOut != 0;

                // If GZIP and de-compress, we're done when 8 bytes remain.
                if (_flavor == ZlibStreamFlavor.GZIP && !_wantCompress)
                {
                    done = (_z.AvailableBytesIn == 8 && _z.AvailableBytesOut != 0);
                }
            } while (!done);

            await FlushAsync(cancellationToken).ConfigureAwait(false);

            // workitem 7159
            if (_flavor == ZlibStreamFlavor.GZIP)
            {
                if (_wantCompress)
                {
                    // Emit the GZIP trailer: CRC32 and  size mod 2^32
                    byte[] intBuf = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(intBuf, crc.Crc32Result);
                    await _stream.WriteAsync(intBuf, 0, 4, cancellationToken).ConfigureAwait(false);
                    var c2 = (int)(crc.TotalBytesRead & 0x00000000FFFFFFFF);
                    BinaryPrimitives.WriteInt32LittleEndian(intBuf, c2);
                    await _stream.WriteAsync(intBuf, 0, 4, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    throw new ZlibException("Writing with decompression is not supported.");
                }
            }
        }
        // workitem 7159
        else if (_streamMode == StreamMode.Reader)
        {
            if (
                _flavor == ZlibStreamFlavor.GZIP
                && !SkipTrailerValidation
                && !_gzipTrailerRead
                && _gzipEntryName is null
            )
            {
                if (!_wantCompress)
                {
                    // workitem 8501: handle edge case (decompress empty stream)
                    // An input that ends right after the GZIP header is truncated, not empty:
                    // it falls through to the trailer read below, which reports it.
                    if (
                        _z.TotalBytesOut == 0L
                        && !_readCompleted
                        && !_isLaterGzipMember
                        && !nomoreinput
                    )
                    {
                        return;
                    }

                    // The caller stopped before the end of the data: the next input bytes are
                    // still compressed data, not the trailer, so there is nothing to validate.
                    // A truncated stream still fails in the trailer read, because its input is
                    // exhausted.
                    if (!_readCompleted && !nomoreinput)
                    {
                        return;
                    }

                    await ReadGzipTrailerAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    throw new ZlibException("Reading with compression is not supported.");
                }
            }
        }
    }

    private void ValidateGzipTrailer(ReadOnlySpan<byte> trailer)
    {
        var expectedCrc = BinaryPrimitives.ReadInt32LittleEndian(trailer);
        var actualCrc = crc.Crc32Result;
        if (actualCrc != expectedCrc)
        {
            if (_gzipEntryName is not null)
            {
                throw new InvalidFormatException(
                    $"CRC mismatch for entry '{_gzipEntryName}'. Expected 0x{expectedCrc:X8}, actual 0x{actualCrc:X8}."
                );
            }
            throw new ZlibException(
                String.Format(
                    Constants.DefaultCultureInfo,
                    "Bad CRC32 in GZIP stream. (actual({0:X8})!=expected({1:X8}))",
                    actualCrc,
                    expectedCrc
                )
            );
        }
        var expectedSize = BinaryPrimitives.ReadInt32LittleEndian(trailer.Slice(4));
        var actualSize = unchecked((int)_z.TotalBytesOut);
        if (actualSize != expectedSize)
        {
            if (_gzipEntryName is not null)
            {
                throw new InvalidFormatException(
                    $"Size mismatch for entry '{_gzipEntryName}'. Expected {(uint)expectedSize}, actual {(uint)actualSize}."
                );
            }
            throw new ZlibException(
                String.Format(
                    Constants.DefaultCultureInfo,
                    "Bad size in GZIP stream. (actual({0})!=expected({1}))",
                    actualSize,
                    expectedSize
                )
            );
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask ReadGzipTrailerAsync(CancellationToken cancellationToken)
    {
        // Also set if the trailer is bad, so that the error isn't reported again on disposal
        _gzipTrailerRead = true;
        if (!await FillInputAsync(8, cancellationToken).ConfigureAwait(false))
        {
            throw _gzipEntryName is null
                ? new ZlibException("Unexpected end-of-file reading GZIP trailer.")
                : new IncompleteArchiveException("Unexpected end of GZIP trailer.");
        }
        if (!SkipTrailerValidation)
        {
            ValidateGzipTrailer(_workingBuffer.AsSpan(_z.NextIn, 8));
        }
        _z.NextIn += 8;
        _z.AvailableBytesIn -= 8;
    }

    // Called at the end of the data. A GZIP file can hold several members, one after another, and
    // its content is that of all members together. Returns the length of the next header, or 0 if no
    // other member follows.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<int> MoveToNextGzipMemberAsync(CancellationToken cancellationToken)
    {
        if (_flavor != ZlibStreamFlavor.GZIP || _wantCompress || _gzipTrailerRead)
        {
            return 0;
        }
        if (!_readCompleted)
        {
            // The compressed data is cut off. GZipStream reports that when it is disposed.
            if (_gzipEntryName is not null)
            {
                throw new IncompleteArchiveException("Unexpected end of GZIP data.");
            }
            return 0;
        }
        // Look at the two bytes after the 8 bytes of the trailer.
        var hasNext =
            await FillInputAsync(10, cancellationToken).ConfigureAwait(false)
            && _workingBuffer[_z.NextIn + 8] == 0x1F
            && _workingBuffer[_z.NextIn + 9] == 0x8B;
        if (!hasNext && _gzipEntryName is null)
        {
            // The end, or padding or other data that isn't part of the GZIP file. The last trailer
            // is checked when the stream is disposed, also if there is only one member.
            return 0;
        }
        await ReadGzipTrailerAsync(cancellationToken).ConfigureAwait(false);
        if (!hasNext)
        {
            return 0;
        }

        // The name, comment and time of the first member stay those of the whole stream.
        var (fileName, comment, mtime) = (_GzipFileName, _GzipComment, _GzipMtime);
        // Position counts the bytes of all members.
        _gzipHeaderByteCount += _z.TotalBytesIn + 8;
        var headerLength = await _ReadAndValidateGzipHeaderAsync(cancellationToken)
            .ConfigureAwait(false);
        _gzipHeaderByteCount += headerLength;
        (_GzipFileName, _GzipComment, _GzipMtime) = (fileName, comment, mtime);

        _z.istate.Reset();
        crc = new CRC32();
        _readCompleted = false;
        _gzipTrailerRead = false;
        _isLaterGzipMember = true;
        return headerLength;
    }

    // Makes at least count bytes available in the working buffer, without reading more than that.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> FillInputAsync(int count, CancellationToken cancellationToken)
    {
        if (_z.AvailableBytesIn < count)
        {
            var buffer = workingBuffer;
            Buffer.BlockCopy(buffer, _z.NextIn, buffer, 0, _z.AvailableBytesIn);
            _z.NextIn = 0;
            while (_z.AvailableBytesIn < count)
            {
                var n = await _stream
                    .ReadAsync(
                        buffer,
                        _z.AvailableBytesIn,
                        count - _z.AvailableBytesIn,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (n == 0)
                {
                    return false;
                }
                _z.AvailableBytesIn += n;
            }
        }
        return true;
    }

    // Takes what the inflater has read ahead, so that a later header can start in it.
    private int TakeInput(Span<byte> destination)
    {
        var n = Math.Min(destination.Length, _z.AvailableBytesIn);
        _workingBuffer.AsSpan(_z.NextIn, n).CopyTo(destination);
        _z.NextIn += n;
        _z.AvailableBytesIn -= n;
        return n;
    }

    private bool ReadInputFully(Span<byte> buffer) =>
        _stream.ReadFully(buffer.Slice(TakeInput(buffer)));

    private ValueTask<bool> ReadInputFullyAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var n = TakeInput(buffer);
        return _stream.ReadFullyAsync(buffer, n, buffer.Length - n, cancellationToken);
    }

    private void end()
    {
        if (z is null)
        {
            return;
        }
        if (_wantCompress)
        {
            _z.EndDeflate();
        }
        else
        {
            _z.EndInflate();
        }
        _z = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (isDisposed)
        {
            return;
        }
        isDisposed = true;
        base.Dispose(disposing);
        if (disposing)
        {
            if (_stream is null)
            {
                return;
            }
            try
            {
                finish();
            }
            finally
            {
                end();
                ReturnWorkingBuffer();
                if (!_leaveOpen)
                {
                    _stream?.Dispose();
                }
                _stream = null;
            }
        }
    }

#if STREAM_DISPOSEASYNC
    public override async ValueTask DisposeAsync()
#else
    public async ValueTask DisposeAsync()
#endif
    {
        if (isDisposed)
        {
            return;
        }
        isDisposed = true;
#if STREAM_DISPOSEASYNC
        await base.DisposeAsync().ConfigureAwait(false);
#endif
        if (_stream is null)
        {
            return;
        }
        try
        {
            await finishAsync().ConfigureAwait(false);
        }
        finally
        {
            end();
            ReturnWorkingBuffer();
            if (_stream != null)
            {
                if (!_leaveOpen)
                {
                    if (_stream is IAsyncDisposable asyncDisposableStream)
                    {
                        await asyncDisposableStream.DisposeAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        _stream.Dispose();
                    }
                }
                _stream = null;
            }
        }
    }

    private void ReturnWorkingBuffer()
    {
        if (_workingBuffer is null)
        {
            return;
        }

        ArrayPool<byte>.Shared.Return(_workingBuffer, clearArray: true);
        _workingBuffer = null;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        // Only flush the underlying stream when in write mode
        // Flushing input streams during read operations is not meaningful
        // and can cause issues with forward-only/non-seekable streams
        if (_streamMode == StreamMode.Writer)
        {
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (z.AvailableBytesIn > 0)
        {
            // Rewind the underlying stream by the number of unconsumed bytes in the buffer
            // This handles the case where the decompressor over-read past the end of the entry
            if (_stream is IStreamStack stack)
            {
                stack.RewindBytes(z.AvailableBytesIn);
            }
            z.AvailableBytesIn = 0;
        }
    }

    public override Int64 Seek(Int64 offset, SeekOrigin origin) =>
        throw new NotSupportedException();

    //_outStream.Seek(offset, origin);
    public override void SetLength(Int64 value) => _stream.SetLength(value);

#if NOT
    public int Read()
    {
        if (Read(_buf1, 0, 1) == 0)
            return 0;
        // calculate CRC after reading
        if (crc != null)
            crc.SlurpBlock(_buf1, 0, 1);
        return (_buf1[0] & 0xFF);
    }
#endif

    private bool nomoreinput;
    private bool _readCompleted;
    private bool _gzipTrailerRead;
    private bool _isLaterGzipMember;
    private bool isDisposed;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<(string Value, int BytesRead)> ReadZeroTerminatedStringAsync(
        CancellationToken cancellationToken
    )
    {
        var list = new List<byte>();
        var done = false;
        do
        {
            // workitem 7740
            if (!await ReadInputFullyAsync(_buf1, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected EOF reading GZIP header.");
            }
            if (_buf1[0] == 0)
            {
                done = true;
            }
            else
            {
                list.Add(_buf1[0]);
            }
        } while (!done);
        var buffer = list.ToArray();
        return (_encoding.GetString(buffer, 0, buffer.Length), buffer.Length + 1);
    }

    private int _ReadAndValidateGzipHeader()
    {
        var totalBytesRead = 0;

        // read the header on the first read
        Span<byte> header = stackalloc byte[10];
        var n = TakeInput(header);
        if (n == 0)
        {
            n = _stream.Read(header);
        }

        // workitem 8501: handle edge case (decompress empty stream)
        if (n == 0)
        {
            return 0;
        }

        if (!ReadInputFully(header.Slice(n)))
        {
            throw new ZlibException("Not a valid GZIP stream.");
        }

        if (header[0] != 0x1F || header[1] != 0x8B || header[2] != 8)
        {
            throw new ZlibException("Bad GZIP header.");
        }

        var timet = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4));
        _GzipMtime = GZipStream.DecodeMtime(timet);
        totalBytesRead += header.Length;
        if ((header[3] & 0x04) == 0x04)
        {
            // read and discard extra field
            if (!ReadInputFully(header.Slice(0, 2)))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += 2;

            var extraLength = header[0] + (header[1] * 256);
            var extra = new byte[extraLength];
            if (!ReadInputFully(extra))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += extraLength;
        }
        if ((header[3] & 0x08) == 0x08)
        {
            (_GzipFileName, var bytesRead) = ReadZeroTerminatedString();
            totalBytesRead += bytesRead;
        }
        if ((header[3] & 0x10) == 0x010)
        {
            (_GzipComment, var bytesRead) = ReadZeroTerminatedString();
            totalBytesRead += bytesRead;
        }
        if ((header[3] & 0x02) == 0x02)
        {
            Span<byte> headerCrc = stackalloc byte[2];
            if (!ReadInputFully(headerCrc))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header CRC.");
            }
            totalBytesRead += 2;
        }

        return totalBytesRead;
    }

    private async ValueTask<int> _ReadAndValidateGzipHeaderAsync(
        CancellationToken cancellationToken
    )
    {
        var totalBytesRead = 0;

        // read the header on the first read
        byte[] header = new byte[10];
        var n = TakeInput(header);
        if (n == 0)
        {
            n = await _stream.ReadAsync(header, 0, 10, cancellationToken).ConfigureAwait(false);
        }

        // workitem 8501: handle edge case (decompress empty stream)
        if (n == 0)
        {
            return 0;
        }

        if (
            !await _stream
                .ReadFullyAsync(header, n, header.Length - n, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            throw new ZlibException("Not a valid GZIP stream.");
        }

        if (header[0] != 0x1F || header[1] != 0x8B || header[2] != 8)
        {
            throw new ZlibException("Bad GZIP header.");
        }

        var timet = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        _GzipMtime = GZipStream.DecodeMtime(timet);
        totalBytesRead += header.Length;
        if ((header[3] & 0x04) == 0x04)
        {
            // read and discard extra field
            var lengthField = new byte[2];
            if (!await ReadInputFullyAsync(lengthField, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += 2;

            var extraLength = lengthField[0] + (lengthField[1] * 256);
            var extra = new byte[extraLength];
            if (!await ReadInputFullyAsync(extra, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += extraLength;
        }
        if ((header[3] & 0x08) == 0x08)
        {
            (_GzipFileName, var bytesRead) = await ReadZeroTerminatedStringAsync(cancellationToken)
                .ConfigureAwait(false);
            totalBytesRead += bytesRead;
        }
        if ((header[3] & 0x10) == 0x010)
        {
            (_GzipComment, var bytesRead) = await ReadZeroTerminatedStringAsync(cancellationToken)
                .ConfigureAwait(false);
            totalBytesRead += bytesRead;
        }
        if ((header[3] & 0x02) == 0x02)
        {
            var headerCrc = new byte[2];
            if (!await ReadInputFullyAsync(headerCrc, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header CRC.");
            }
            totalBytesRead += 2;
        }

        return totalBytesRead;
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await ReadCoreAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            ClearOutputBuffer();
        }
    }

    private void ClearOutputBuffer()
    {
        if (_z is not null)
        {
            _z.OutputBuffer = null;
        }
    }

    // The core retains the existing sync Read logic while memory-based callers
    // can await it without materializing a Task for each decoded output buffer.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<int> ReadCoreAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        // According to MS documentation, any implementation of the IO.Stream.Read function must:
        // (a) throw an exception if offset & count reference an invalid part of the buffer,
        //     or if count < 0, or if buffer is null
        // (b) return 0 only upon EOF, or if count = 0
        // (c) if not EOF, then return at least 1 byte, up to <count> bytes

        if (_streamMode == StreamMode.Undefined)
        {
            if (!_stream.CanRead)
            {
                throw new ZlibException("The stream is not readable.");
            }

            // for the first read, set up some controls.
            _streamMode = StreamMode.Reader;

            // (The first reference to _z goes through the private accessor which
            // may initialize it.)
            z.AvailableBytesIn = 0;
            if (_flavor == ZlibStreamFlavor.GZIP && !_gzipHeaderRead)
            {
                _gzipHeaderByteCount = await _ReadAndValidateGzipHeaderAsync(cancellationToken)
                    .ConfigureAwait(false);

                // workitem 8501: handle edge case (decompress empty stream)
                if (_gzipHeaderByteCount == 0)
                {
                    return 0;
                }
            }
        }

        if (_streamMode != StreamMode.Reader)
        {
            throw new ZlibException("Cannot Read after Writing.");
        }

        if (count == 0)
        {
            return 0;
        }

        // 0 at the end of a member. Members can be empty, so this can be needed several times.
        var rc = _readCompleted ? 0 : 1;
        NextMember:
        if (rc == 0)
        {
            rc = await MoveToNextGzipMemberAsync(cancellationToken).ConfigureAwait(false);
            if (rc == 0)
            {
                return 0;
            }
        }

        // set up the output of the deflate/inflate codec:
        _z.OutputBuffer = buffer;
        _z.NextOut = offset;
        _z.AvailableBytesOut = count;

        if (nomoreinput && _wantCompress)
        {
            // no more input data available; therefore we flush to
            // try to complete the read
            rc = _z.Deflate(FlushType.Finish);

            if (rc != ZlibConstants.Z_OK && rc != ZlibConstants.Z_STREAM_END)
            {
                throw new ZlibException(
                    String.Format(
                        Constants.DefaultCultureInfo,
                        "Deflating:  rc={0}  msg={1}",
                        rc,
                        _z.Message
                    )
                );
            }

            rc = (count - _z.AvailableBytesOut);

            // calculate CRC after reading
            if (crc != null)
            {
                crc.SlurpBlock(buffer, offset, rc);
            }

            return rc;
        }
        ThrowHelper.ThrowIfNull(buffer);
        ThrowHelper.ThrowIfNegative(count);
        ThrowHelper.ThrowIfLessThan(offset, buffer.GetLowerBound(0));
        if ((offset + count) > buffer.GetLength(0))
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }

        // This is necessary in case _workingBuffer has been resized. (new byte[])
        // (The first reference to _workingBuffer goes through the private accessor which
        // may initialize it.)
        _z.InputBuffer = workingBuffer;

        do
        {
            // need data in _workingBuffer in order to deflate/inflate.  Here, we check if we have any.
            if ((_z.AvailableBytesIn == 0) && (!nomoreinput))
            {
                // No data available, so try to Read data from the captive stream.
                _z.NextIn = 0;
#if SYNC_ONLY
                _z.AvailableBytesIn = _stream.Read(_workingBuffer, 0, _workingBuffer.Length);
#else
                _z.AvailableBytesIn = await _stream
#if LEGACY_DOTNET
                    .ReadAsync(_workingBuffer, 0, _workingBuffer.Length, cancellationToken)
#else
                    .ReadAsync(_workingBuffer.AsMemory(), cancellationToken)
#endif
                    .ConfigureAwait(false);
#endif
                if (_z.AvailableBytesIn == 0)
                {
                    nomoreinput = true;
                }
            }

            // we have data in InputBuffer; now compress or decompress as appropriate
            rc = (_wantCompress) ? _z.Deflate(_flushMode) : _z.Inflate(_flushMode);

            if (nomoreinput && (rc == ZlibConstants.Z_BUF_ERROR))
            {
                rc = 0;
                goto NextMember;
            }

            if (rc != ZlibConstants.Z_OK && rc != ZlibConstants.Z_STREAM_END)
            {
                throw new ZlibException(
                    String.Format(
                        Constants.DefaultCultureInfo,
                        "{0}flating:  rc={1}  msg={2}",
                        (_wantCompress ? "de" : "in"),
                        rc,
                        _z.Message
                    )
                );
            }

            if (
                (nomoreinput || rc == ZlibConstants.Z_STREAM_END) && (_z.AvailableBytesOut == count)
            )
            {
                break; // nothing more to read
            }
        } //while (_z.AvailableBytesOut == count && rc == ZlibConstants.Z_OK);
        while (_z.AvailableBytesOut > 0 && !nomoreinput && rc == ZlibConstants.Z_OK);

        // workitem 8557
        // is there more room in output?
        if (_z.AvailableBytesOut > 0)
        {
            if (rc == ZlibConstants.Z_OK && _z.AvailableBytesIn == 0)
            {
                // deferred
            }

            // are we completely done reading?
            if (nomoreinput)
            {
                // and in compression?
                if (_wantCompress)
                {
                    // no more input data available; therefore we flush to
                    // try to complete the read
                    rc = _z.Deflate(FlushType.Finish);

                    if (rc != ZlibConstants.Z_OK && rc != ZlibConstants.Z_STREAM_END)
                    {
                        throw new ZlibException(
                            String.Format(
                                Constants.DefaultCultureInfo,
                                "Deflating:  rc={0}  msg={1}",
                                rc,
                                _z.Message
                            )
                        );
                    }
                }
            }
        }

        _readCompleted = !_wantCompress && rc == ZlibConstants.Z_STREAM_END;
        rc = (count - _z.AvailableBytesOut);

        // calculate CRC after reading
        if (crc != null && !SkipTrailerValidation)
        {
            crc.SlurpBlock(buffer, offset, rc);
        }

        if (rc == 0)
        {
            goto NextMember;
        }

        // Preserve read-ahead bytes, as in the synchronous path.

        return rc;
    }

#if !LEGACY_DOTNET
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var segment))
        {
            try
            {
                return await ReadCoreAsync(
                        segment.Array,
                        segment.Offset,
                        segment.Count,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                // Neither caller memory nor returned rentals may escape this read.
                ClearOutputBuffer();
            }
        }

        // The codec requires an array; non-array memory keeps a bounded rental fallback.
        byte[] array = System.Buffers.ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            int read = await ReadCoreAsync(array, 0, buffer.Length, cancellationToken)
                .ConfigureAwait(false);
            array.AsSpan(0, read).CopyTo(buffer.Span);
            return read;
        }
        finally
        {
            ClearOutputBuffer();
            System.Buffers.ArrayPool<byte>.Shared.Return(array);
        }
    }
#endif

    public override Boolean CanRead => _stream.CanRead;

    public override Boolean CanSeek => _stream.CanSeek;

    public override Boolean CanWrite => _stream.CanWrite;

    public override Int64 Length => _stream.Length;

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal enum StreamMode
    {
        Writer,
        Reader,
        Undefined,
    }
}
