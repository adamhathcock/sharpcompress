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
    private readonly CRC32 crc;
    protected internal string _GzipFileName;
    protected internal string _GzipComment;
    protected internal DateTime? _GzipMtime;
    protected internal int _gzipHeaderByteCount;

    private readonly Encoding _encoding;
    private readonly bool _leaveOpen;

    internal int Crc32 => crc?.Crc32Result ?? 0;

    // Format detection reads only a prefix, so no complete GZIP trailer is available. It also stays
    // in the first member, because the bytes that it reads have to fit in the rewind buffer.
    internal bool IsFormatProbe { get; set; }

    // A GZIP file can have several members one after the other (RFC 1952, section 2.2). Raw DEFLATE
    // data can continue with them too, when GZipFilePart has read the header of the first member.
    internal bool ReadsGzipMembers { get; set; }

    // Gets the CRC32 and the size of each member that another one follows. Only raw DEFLATE data
    // needs it, the GZIP flavor checks them itself.
    internal Action<uint, uint> GzipMemberCompleted { get; set; }

    // The compressed size of the members before the current one, with their headers and trailers.
    internal long PreviousMembersByteCount { get; private set; }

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
            ReadsGzipMembers = !_wantCompress;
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
            if (_flavor == ZlibStreamFlavor.GZIP && !IsFormatProbe)
            {
                if (!_wantCompress)
                {
                    // workitem 8501: handle edge case (decompress empty stream)
                    if (_z.TotalBytesOut == 0L && !_readCompleted)
                    {
                        return;
                    }

                    // Read and potentially verify the GZIP trailer: CRC32 and  size mod 2^32
                    Span<byte> trailer = stackalloc byte[8];

                    // workitem 8679
                    if (_z.AvailableBytesIn < 8)
                    {
                        // Make sure we have read to the end of the stream
                        _z.InputBuffer.AsSpan(_z.NextIn, _z.AvailableBytesIn).CopyTo(trailer);
                        var bytesNeeded = 8 - _z.AvailableBytesIn;
                        if (!_stream.ReadFully(trailer.Slice(_z.AvailableBytesIn, bytesNeeded)))
                        {
                            throw new ZlibException("Unexpected end-of-file reading GZIP trailer.");
                        }
                    }
                    else
                    {
                        _z.InputBuffer.AsSpan(_z.NextIn, trailer.Length).CopyTo(trailer);
                    }

                    ValidateGzipTrailer(trailer);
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
            if (_flavor == ZlibStreamFlavor.GZIP && !IsFormatProbe)
            {
                if (!_wantCompress)
                {
                    // workitem 8501: handle edge case (decompress empty stream)
                    if (_z.TotalBytesOut == 0L && !_readCompleted)
                    {
                        return;
                    }

                    // Read and potentially verify the GZIP trailer: CRC32 and  size mod 2^32
                    byte[] trailer = new byte[8];

                    // workitem 8679
                    if (_z.AvailableBytesIn < 8)
                    {
                        // Make sure we have read to the end of the stream
                        _z.InputBuffer.AsSpan(_z.NextIn, _z.AvailableBytesIn).CopyTo(trailer);
                        var bytesNeeded = 8 - _z.AvailableBytesIn;
                        if (
                            !await _stream
                                .ReadFullyAsync(
                                    trailer,
                                    _z.AvailableBytesIn,
                                    bytesNeeded,
                                    cancellationToken
                                )
                                .ConfigureAwait(false)
                        )
                        {
                            throw new ZlibException("Unexpected end-of-file reading GZIP trailer.");
                        }
                    }
                    else
                    {
                        _z.InputBuffer.AsSpan(_z.NextIn, trailer.Length).CopyTo(trailer);
                    }
                    ValidateGzipTrailer(trailer);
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
    private bool isDisposed;

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<string> ReadZeroTerminatedStringAsync(
        CancellationToken cancellationToken
    )
    {
        var list = new List<byte>();
        var done = false;
        do
        {
            // workitem 7740
            var n = await _stream.ReadAsync(_buf1, 0, 1, cancellationToken).ConfigureAwait(false);
            if (n != 1)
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
        return _encoding.GetString(buffer, 0, buffer.Length);
    }

    private int _ReadAndValidateGzipHeader()
    {
        var totalBytesRead = 0;

        // read the header on the first read
        Span<byte> header = stackalloc byte[10];
        var n = _stream.Read(header);

        // workitem 8501: handle edge case (decompress empty stream)
        if (n == 0)
        {
            return 0;
        }

        if (!_stream.ReadFully(header.Slice(n)))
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
            if (!_stream.ReadFully(header.Slice(0, 2)))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += 2;

            var extraLength = header[0] + (header[1] * 256);
            var extra = new byte[extraLength];
            if (!_stream.ReadFully(extra))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += extraLength;
        }
        if ((header[3] & 0x08) == 0x08)
        {
            _GzipFileName = ReadZeroTerminatedString();
        }
        if ((header[3] & 0x10) == 0x010)
        {
            _GzipComment = ReadZeroTerminatedString();
        }
        if ((header[3] & 0x02) == 0x02)
        {
            Span<byte> headerCrc = stackalloc byte[2];
            if (!_stream.ReadFully(headerCrc))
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
        var n = await _stream.ReadAsync(header, 0, 10, cancellationToken).ConfigureAwait(false);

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
            if (
                !await _stream.ReadFullyAsync(header, 0, 2, cancellationToken).ConfigureAwait(false)
            )
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += 2;

            var extraLength = header[0] + (header[1] * 256);
            var extra = new byte[extraLength];
            if (!await _stream.ReadFullyAsync(extra, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header.");
            }
            totalBytesRead += extraLength;
        }
        if ((header[3] & 0x08) == 0x08)
        {
            _GzipFileName = await ReadZeroTerminatedStringAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        if ((header[3] & 0x10) == 0x010)
        {
            _GzipComment = await ReadZeroTerminatedStringAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        if ((header[3] & 0x02) == 0x02)
        {
            var headerCrc = new byte[2];
            if (!await _stream.ReadFullyAsync(headerCrc, cancellationToken).ConfigureAwait(false))
            {
                throw new ZlibException("Unexpected end-of-file reading GZIP header CRC.");
            }
            totalBytesRead += 2;
        }

        return totalBytesRead;
    }

    /// <summary>
    /// Prepares to read the member that follows the completed one. If there is none, the input stays
    /// at the trailer of the last member, and data after it is ignored.
    /// </summary>
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> MoveToNextGzipMemberAsync(CancellationToken cancellationToken)
    {
        const int trailerLength = 8;
        ReadsGzipMembers =
            ReadsGzipMembers
            && !IsFormatProbe
            && await FillInputAsync(trailerLength + 3, cancellationToken).ConfigureAwait(false)
            && _workingBuffer[_z.NextIn + trailerLength] == 0x1F
            && _workingBuffer[_z.NextIn + trailerLength + 1] == 0x8B
            && _workingBuffer[_z.NextIn + trailerLength + 2] == 8;
        if (!ReadsGzipMembers)
        {
            return false;
        }

        CompleteGzipMember(_workingBuffer.AsSpan(_z.NextIn, trailerLength));
        PreviousMembersByteCount += _z.TotalBytesIn;
        _z.ResetInflate();
        _readCompleted = false;
        SkipInput(trailerLength);
        await SkipGzipHeaderAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private void CompleteGzipMember(ReadOnlySpan<byte> trailer)
    {
        if (crc != null)
        {
            ValidateGzipTrailer(trailer);
            crc.Reset();
            return;
        }
        GzipMemberCompleted?.Invoke(
            BinaryPrimitives.ReadUInt32LittleEndian(trailer),
            BinaryPrimitives.ReadUInt32LittleEndian(trailer.Slice(4))
        );
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask SkipGzipHeaderAsync(CancellationToken cancellationToken)
    {
        await RequireGzipHeaderAsync(10, cancellationToken).ConfigureAwait(false);
        var flags = _workingBuffer[_z.NextIn + 3];
        SkipInput(10);
        if ((flags & 0x04) != 0) // extra field
        {
            await RequireGzipHeaderAsync(2, cancellationToken).ConfigureAwait(false);
            var length = _workingBuffer[_z.NextIn] | (_workingBuffer[_z.NextIn + 1] << 8);
            SkipInput(2);
            while (length > 0)
            {
                await RequireGzipHeaderAsync(1, cancellationToken).ConfigureAwait(false);
                var skipped = Math.Min(length, _z.AvailableBytesIn);
                SkipInput(skipped);
                length -= skipped;
            }
        }
        if ((flags & 0x08) != 0) // file name
        {
            await SkipZeroTerminatedStringAsync(cancellationToken).ConfigureAwait(false);
        }
        if ((flags & 0x10) != 0) // comment
        {
            await SkipZeroTerminatedStringAsync(cancellationToken).ConfigureAwait(false);
        }
        if ((flags & 0x02) != 0) // header CRC
        {
            await RequireGzipHeaderAsync(2, cancellationToken).ConfigureAwait(false);
            SkipInput(2);
        }
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask SkipZeroTerminatedStringAsync(CancellationToken cancellationToken)
    {
        byte value;
        do
        {
            await RequireGzipHeaderAsync(1, cancellationToken).ConfigureAwait(false);
            value = _workingBuffer[_z.NextIn];
            SkipInput(1);
        } while (value != 0);
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask RequireGzipHeaderAsync(int count, CancellationToken cancellationToken)
    {
        if (!await FillInputAsync(count, cancellationToken).ConfigureAwait(false))
        {
            throw new ZlibException("Unexpected end-of-file reading GZIP header.");
        }
    }

    // Reads until the working buffer has the requested bytes. Returns false if the input ends before.
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<bool> FillInputAsync(int count, CancellationToken cancellationToken)
    {
        if (_z.AvailableBytesIn < count)
        {
            Buffer.BlockCopy(_workingBuffer, _z.NextIn, _workingBuffer, 0, _z.AvailableBytesIn);
            _z.NextIn = 0;
        }
        while (_z.AvailableBytesIn < count)
        {
            var read = await _stream
                .ReadAsync(
                    _workingBuffer,
                    _z.AvailableBytesIn,
                    _workingBuffer.Length - _z.AvailableBytesIn,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }
            _z.AvailableBytesIn += read;
        }
        return true;
    }

    private void SkipInput(int count)
    {
        _z.NextIn += count;
        _z.AvailableBytesIn -= count;
        PreviousMembersByteCount += count;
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
            return await ReadMembersAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            ClearOutputBuffer();
        }
    }

    // Returns 0 only at the end of the last member: a member can be empty.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    private async ValueTask<int> ReadMembersAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        int read;
        do
        {
            read = await ReadCoreAsync(buffer, offset, count, cancellationToken)
                .ConfigureAwait(false);
        } while (
            read == 0
            && count != 0
            && _readCompleted
            && await MoveToNextGzipMemberAsync(cancellationToken).ConfigureAwait(false)
        );
        return read;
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
            if (_flavor == ZlibStreamFlavor.GZIP)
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

        var rc = 0;

        // set up the output of the deflate/inflate codec:
        _z.OutputBuffer = buffer;
        _z.NextOut = offset;
        _z.AvailableBytesOut = count;

        if (count == 0 || _readCompleted)
        {
            return 0;
        }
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
                return 0;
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
        if (crc != null)
        {
            crc.SlurpBlock(buffer, offset, rc);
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
                return await ReadMembersAsync(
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
            int read = await ReadMembersAsync(array, 0, buffer.Length, cancellationToken)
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
