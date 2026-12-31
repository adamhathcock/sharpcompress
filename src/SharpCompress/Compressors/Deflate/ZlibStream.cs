// ZlibStream.cs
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
// Time-stamp: <2010-January-29 16:35:23>
//
// ------------------------------------------------------------------
//
// This module defines the ZlibStream class, which is similar in idea to
// the System.IO.Compression.DeflateStream and
// System.IO.Compression.GZipStream classes in the .NET BCL.
//
// ------------------------------------------------------------------

using System;
using System.IO;
using System.Text;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Deflate;

public partial class ZlibStream : Stream
#if !STREAM_DISPOSEASYNC
        , IAsyncDisposable
#endif
{
    private readonly ZlibBaseStream _baseStream;
    private bool _disposed;

    public ZlibStream(Stream stream, CompressionMode mode)
        : this(stream, mode, CompressionLevel.Default, Encoding.UTF8) { }

    public ZlibStream(Stream stream, CompressionMode mode, CompressionLevel level)
        : this(stream, mode, level, Encoding.UTF8) { }

    public ZlibStream(
        Stream stream,
        CompressionMode mode,
        CompressionLevel level,
        Encoding encoding
    )
        : this(stream, mode, level, leaveOpen: false, encoding) { }

    /// <param name="leaveOpen">
    /// <c>true</c> to leave <paramref name="stream"/> open when this stream is disposed. The
    /// final compressed block is still written on disposal.
    /// </param>
    /// <param name="encoding">The encoding to use, or <c>null</c> for UTF-8.</param>
    public ZlibStream(
        Stream stream,
        CompressionMode mode,
        CompressionLevel level,
        bool leaveOpen,
        Encoding? encoding = null
    )
    {
        _baseStream = new ZlibBaseStream(
            stream,
            mode,
            level,
            ZlibStreamFlavor.ZLIB,
            leaveOpen,
            encoding ?? Encoding.UTF8
        );
    }

    #region Zlib properties

    /// <summary>
    /// This property sets the flush behavior on the stream.
    /// Sorry, though, not sure exactly how to describe all the various settings.
    /// </summary>
    public virtual FlushType FlushMode
    {
        get => (_baseStream._flushMode);
        set
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("ZlibStream");
            }
            _baseStream._flushMode = value;
        }
    }

    /// <summary>
    ///   The size of the working buffer for the compression codec.
    /// </summary>
    ///
    /// <remarks>
    /// <para>
    ///   The working buffer is used for all stream operations.  The default size is
    ///   1024 bytes. The minimum size is 128 bytes. You may get better performance
    ///   with a larger buffer.  Then again, you might not.  You would have to test
    ///   it.
    /// </para>
    ///
    /// <para>
    ///   Set this before the first call to <c>Read()</c> or <c>Write()</c> on the
    ///   stream. If you try to set it afterwards, it will throw.
    /// </para>
    /// </remarks>
    public int BufferSize
    {
        get => _baseStream._bufferSize;
        set
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("ZlibStream");
            }
            if (_baseStream._workingBuffer != null)
            {
                throw new ZlibException("The working buffer is already set.");
            }
            if (value < ZlibConstants.WorkingBufferSizeMin)
            {
                throw new ZlibException(
                    string.Format(
                        Constants.DefaultCultureInfo,
                        "Don't be silly. {0} bytes?? Use a bigger buffer, at least {1}.",
                        value,
                        ZlibConstants.WorkingBufferSizeMin
                    )
                );
            }
            _baseStream._bufferSize = value;
        }
    }

    /// <summary> Returns the total number of bytes input so far.</summary>
    public virtual long TotalIn => _baseStream._z.TotalBytesIn;

    /// <summary> Returns the total number of bytes output so far.</summary>
    public virtual long TotalOut => _baseStream._z.TotalBytesOut;

    #endregion

    #region System.IO.Stream methods

    /// <summary>
    /// Indicates whether the stream can be read.
    /// </summary>
    /// <remarks>
    /// The return value depends on whether the captive stream supports reading.
    /// </remarks>
    public override bool CanRead
    {
        get
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("ZlibStream");
            }
            return _baseStream._stream.CanRead;
        }
    }

    /// <summary>
    /// Indicates whether the stream supports Seek operations.
    /// </summary>
    /// <remarks>
    /// Always returns false.
    /// </remarks>
    public override bool CanSeek => false;

    /// <summary>
    /// Indicates whether the stream can be written.
    /// </summary>
    /// <remarks>
    /// The return value depends on whether the captive stream supports writing.
    /// </remarks>
    public override bool CanWrite
    {
        get
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("ZlibStream");
            }
            return _baseStream._stream.CanWrite;
        }
    }

    /// <summary>
    /// Reading this property always throws a <see cref="NotSupportedException"/>.
    /// </summary>
    public override long Length => throw new NotSupportedException();

    /// <summary>
    ///   The position of the stream pointer.
    /// </summary>
    ///
    /// <remarks>
    ///   Setting this property always throws a <see
    ///   cref="NotSupportedException"/>. Reading will return the total bytes
    ///   written out, if used in writing, or the total bytes read in, if used in
    ///   reading.  The count may refer to compressed bytes or uncompressed bytes,
    ///   depending on how you've used the stream.
    /// </remarks>
    public override long Position
    {
        get
        {
            if (_baseStream._streamMode == ZlibBaseStream.StreamMode.Writer)
            {
                return _baseStream._z.TotalBytesOut;
            }
            if (_baseStream._streamMode == ZlibBaseStream.StreamMode.Reader)
            {
                return _baseStream._z.TotalBytesIn;
            }
            return 0;
        }
        set => throw new NotSupportedException();
    }

    /// <summary>
    /// Dispose the stream.
    /// </summary>
    /// <remarks>
    /// This may or may not result in a <c>Close()</c> call on the captive stream.
    /// </remarks>
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _baseStream?.Dispose();
                }
                _disposed = true;
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    public override int ReadByte()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException("ZlibStream");
        }
        return _baseStream.ReadByte();
    }

    /// <summary>
    /// Calling this method always throws a <see cref="NotSupportedException"/>.
    /// </summary>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>
    /// Calling this method always throws a <see cref="NotSupportedException"/>.
    /// </summary>
    public override void SetLength(long value) => throw new NotSupportedException();

    public override void WriteByte(byte value)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException("ZlibStream");
        }
        _baseStream.WriteByte(value);
    }

    #endregion System.IO.Stream methods
}
