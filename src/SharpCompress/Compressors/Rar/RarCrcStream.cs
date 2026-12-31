using System;
using SharpCompress.Common;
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
        // RAR 2.9 - 4.x stores the plain CRC32 of encrypted files, and it is the only way to
        // detect a wrong password there. RAR5 can store checksums tweaked with the encryption
        // key, which is not done here; RAR5 has a password check value for wrong passwords.
        _disableCrc = fileHeader.IsEncrypted && fileHeader.IsRar5;
        ResetCrc();
    }

    // Async methods moved to RarCrcStream.Async.cs
    public uint GetCrc() => ~_currentCrc;

    public void ResetCrc() => _currentCrc = 0xffffffff;

    public override int Read(byte[] buffer, int offset, int count)
    {
        var result = base.Read(buffer, offset, count);
        if (result != 0)
        {
            _currentCrc = RarCRC.CheckCrc(_currentCrc, buffer, offset, result);
        }
        else if (
            !_disableCrc
            && count != 0
            && _readStream.CurrentCrc is { } crc
            && GetCrc() != BitConverter.ToUInt32(crc, 0)
        )
        {
            // NOTE: we use the last FileHeader in a multipart volume to check CRC
            throw ChecksumMismatch("file crc mismatch: " + _key);
        }

        return result;
    }
}
