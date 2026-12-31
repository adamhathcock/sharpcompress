using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar.Headers;
using size_t = System.UInt32;

namespace SharpCompress.Compressors.Rar.UnpackV2017;

internal partial class Unpack : IRarUnpack
{
    private FileHeader fileHeader;
    private Stream readStream;
    private Stream writeStream;

    private void _UnpackCtor()
    {
        for (var i = 0; i < AudV.Length; i++)
        {
            AudV[i] = new AudioVariables();
        }
    }

    private int UnpIO_UnpRead(byte[] buf, int offset, int count) =>
        // NOTE: caller has logic to check for -1 for error we throw instead.
        readStream.Read(buf, offset, count);

    private async ValueTask<int> UnpIO_UnpReadAsync(
        byte[] buf,
        int offset,
        int count,
        CancellationToken cancellationToken = default
    ) =>
        // NOTE: caller has logic to check for -1 for error we throw instead.
        await readStream
#if !LEGACY_DOTNET || NETSTANDARD2_1
            .ReadAsync(buf.AsMemory(offset, count), cancellationToken)
#else
            .ReadAsync(buf, offset, count, cancellationToken)
#endif
            .ConfigureAwait(false);

    private void UnpIO_UnpWrite(byte[] buf, size_t offset, uint count) =>
        writeStream.Write(buf, checked((int)offset), checked((int)count));

    private async ValueTask UnpIO_UnpWriteAsync(
        byte[] buf,
        size_t offset,
        uint count,
        CancellationToken cancellationToken = default
    ) =>
        await writeStream
            .WriteAsync(buf, checked((int)offset), checked((int)count), cancellationToken)
            .ConfigureAwait(false);

    public void DoUnpack(FileHeader fileHeader, Stream readStream, Stream writeStream)
    {
        InitializeEntry(fileHeader, readStream, writeStream);
        DoUnpack();
    }

    public async ValueTask DoUnpackAsync(
        FileHeader fileHeader,
        Stream readStream,
        Stream writeStream,
        CancellationToken cancellationToken = default
    )
    {
        InitializeEntry(fileHeader, readStream, writeStream);
        await DoUnpackAsync(cancellationToken).ConfigureAwait(false);
    }

    private void InitializeEntry(FileHeader fileHeader, Stream readStream, Stream writeStream)
    {
        if (fileHeader.CompressionVersion > 1)
        {
            throw new NotSupportedException(
                $"Unsupported RAR5 compression version {fileHeader.CompressionVersion}."
            );
        }
        DestUnpSize = fileHeader.UncompressedSize;
        this.fileHeader = fileHeader;
        this.readStream = readStream;
        this.writeStream = writeStream;
        if (fileHeader.IsRar5 && !fileHeader.IsStored)
        {
            InitWindow5(fileHeader.WindowSize, fileHeader.IsSolid);
        }
        else if (!fileHeader.IsStored)
        {
            if (fileHeader.CompressionAlgorithm >= 50)
            {
                throw new InvalidFormatException("RAR5 compression requires a RAR5 header.");
            }
            InitLegacyWindow(fileHeader.WindowSize, fileHeader.IsSolid);
        }
        Suspended = false;
    }

    public void DoUnpack()
    {
        if (fileHeader.IsStored)
        {
            UnstoreFile();
        }
        else
        {
            DoUnpack(fileHeader.CompressionAlgorithm, fileHeader.IsSolid);
        }
    }

    public async ValueTask DoUnpackAsync(CancellationToken cancellationToken = default)
    {
        if (fileHeader.IsStored)
        {
            await UnstoreFileAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // TODO: When compression methods are converted to async, call them here
            // For now, fall back to synchronous version
            await DoUnpackAsync(
                    fileHeader.CompressionAlgorithm,
                    fileHeader.IsSolid,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    private void UnstoreFile()
    {
        Span<byte> b = stackalloc byte[(int)Math.Min(0x10000, DestUnpSize)];
        do
        {
            var n = readStream.Read(b);
            if (n == 0)
            {
                break;
            }
            // Encrypted data is padded to a whole AES block. The padding is not part of the file.
            n = (int)Math.Min(n, DestUnpSize);
            writeStream.Write(b.Slice(0, n));
            DestUnpSize -= n;
        } while (!Suspended);
    }

    private async ValueTask UnstoreFileAsync(CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(0x10000, DestUnpSize));
        try
        {
            do
            {
                var n = await UnpIO_UnpReadAsync(buffer, 0, buffer.Length, cancellationToken)
                    .ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }
                n = (int)Math.Min(n, DestUnpSize);
                await writeStream.WriteAsync(buffer, 0, n, cancellationToken).ConfigureAwait(false);
                DestUnpSize -= n;
            } while (!Suspended);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public bool Suspended { get; set; }

    // Bytes of the entry not handed out yet. Unpack5 counts what it hands out in WrittenFileSize and
    // leaves DestUnpSize at the entry size (UnstoreFile lowers DestUnpSize instead). RarStream resumes
    // the decoder only while this is above 0: had it stayed at the entry size, a Read after the last
    // write would run Unpack5 once more, which (not suspended) starts the entry anew and resets the
    // window that the next entry of a solid archive continues from.
    public long DestSize =>
        fileHeader.IsStored ? DestUnpSize : Math.Max(0, DestUnpSize - WrittenFileSize);

    public int ReadChar()
    {
        // TODO: coderb: not sure where the "MAXSIZE-30" comes from, ported from V1 code
        if (InAddr > MAX_SIZE - 30)
        {
            UnpReadBuf();
        }
        return InBuf[InAddr++];
    }

    public async ValueTask<int> ReadCharAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // TODO: coderb: not sure where the "MAXSIZE-30" comes from, ported from V1 code
        if (InAddr > MAX_SIZE - 30)
        {
            await UnpReadBufAsync(cancellationToken).ConfigureAwait(false);
        }
        return InBuf[InAddr++];
    }

    public int PpmEscChar
    {
        get => PPMEscChar;
        set => PPMEscChar = value;
    }

    private byte[] EnsureCapacity(byte[] array, int length)
    {
        if (array.Length >= length)
        {
            return array;
        }

        var newArray = ArrayPool<byte>.Shared.Rent(length);
        if (array.Length != 0)
        {
            ArrayPool<byte>.Shared.Return(array);
        }
        return newArray;
    }
}
