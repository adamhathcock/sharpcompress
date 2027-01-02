using System;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.Rar.Headers;

namespace SharpCompress.Compressors.Rar;

internal partial class RarCrcStream : RarStream, IEntryChecksum
{
    private readonly string? _key;
    private readonly MultiVolumeReadOnlyStreamBase _readStream;
    private uint _currentCrc;
    private bool _disableCrc;

    void IEntryChecksum.DisableCheck() => _disableCrc = true;

    internal RarCrcStream(
        IRarUnpack unpack,
        FileHeader fileHeader,
        MultiVolumeReadOnlyStreamBase readStream
    )
        : base(unpack, fileHeader, readStream)
    {
        this._readStream = readStream;
        _key = fileHeader.FileName;
        ResetCrc();
    }

    // Async methods moved to RarCrcStream.Async.cs
    public uint GetCrc() => ~_currentCrc;

    public void ResetCrc() => _currentCrc = 0xffffffff;

    private void VerifyCrc()
    {
        // NOTE: we use the last FileHeader in a multipart volume to check CRC
        if (_disableCrc || _readStream.CurrentCrc is not { } expected)
        {
            return;
        }

        // RAR 2.9 - 4.x stores the plain CRC32 of encrypted files too, and it is the only way to
        // detect a wrong password there.
        var crc = GetCrc();
        if (_readStream.GetHashKey() is { } hashKey)
        {
            crc = Rar5ChecksumMac.Convert(crc, hashKey);
        }

        if (crc != BitConverter.ToUInt32(expected, 0))
        {
            throw ChecksumMismatch("file crc mismatch: " + _key);
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var result = base.Read(buffer, offset, count);
        if (result != 0)
        {
            _currentCrc = RarCRC.CheckCrc(_currentCrc, buffer, offset, result);
        }
        else if (count != 0)
        {
            VerifyCrc();
        }

        return result;
    }
}
