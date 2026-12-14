using System;
using System.Security.Cryptography;
using SharpCompress.Common.Zip.Headers;
using SharpCompress.Compressors.Deflate;

namespace SharpCompress.Common.Zip;

internal class PkwareTraditionalEncryptionData
{
    private static readonly CRC32 CRC32 = new();
    private readonly uint[] _keys = { 0x12345678, 0x23456789, 0x34567890 };
    private readonly IArchiveEncoding _archiveEncoding;

    private PkwareTraditionalEncryptionData(string password, IArchiveEncoding archiveEncoding)
    {
        _archiveEncoding = archiveEncoding;
        Initialize(password);
    }

    private byte MagicByte
    {
        get
        {
            var t = (ushort)((ushort)(_keys[2] & 0xFFFF) | 2);
            return (byte)((t * (t ^ 1)) >> 8);
        }
    }

    public static PkwareTraditionalEncryptionData ForRead(
        string password,
        ZipFileEntry header,
        byte[] encryptionHeader
    )
    {
        var encryptor = new PkwareTraditionalEncryptionData(password, header.ArchiveEncoding);
        encryptor.Decrypt(encryptionHeader);
        if (encryptionHeader[11] != (byte)((header.Crc >> 24) & 0xff))
        {
            if (!FlagUtility.HasFlag(header.Flags, HeaderFlags.UsePostDataDescriptor))
            {
                throw new CryptographicException("The password did not match.");
            }
            if (encryptionHeader[11] != (byte)((header.OriginalLastModifiedTime >> 8) & 0xff))
            {
                throw new CryptographicException("The password did not match.");
            }
        }
        return encryptor;
    }

    internal static PkwareTraditionalEncryptionData ForWrite(
        string password,
        IArchiveEncoding archiveEncoding,
        uint dosTime,
        out byte[] header
    )
    {
        var encryptor = new PkwareTraditionalEncryptionData(password, archiveEncoding);
        header = new byte[12];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(header);
        // With a data descriptor, the verifier is the high byte of the DOS time.
        header[11] = (byte)(dosTime >> 8);
        encryptor.Encrypt(header, header);
        return encryptor;
    }

    internal void Decrypt(Span<byte> data)
    {
        for (var i = 0; i < data.Length; i++)
        {
            var c = (byte)(data[i] ^ MagicByte);
            UpdateKeys(c);
            data[i] = c;
        }
    }

    internal void Encrypt(ReadOnlySpan<byte> plainText, Span<byte> cipherText)
    {
        for (var i = 0; i < plainText.Length; i++)
        {
            var c = plainText[i];
            cipherText[i] = (byte)(c ^ MagicByte);
            UpdateKeys(c);
        }
    }

    private void Initialize(string password)
    {
        var p = StringToByteArray(password);
        for (var i = 0; i < p.Length; i++)
        {
            UpdateKeys(p[i]);
        }
    }

    internal byte[] StringToByteArray(string value)
    {
        var a = _archiveEncoding.Password.GetBytes(value);
        return a;
    }

    private void UpdateKeys(byte byteValue)
    {
        _keys[0] = (uint)CRC32.ComputeCrc32((int)_keys[0], byteValue);
        _keys[1] = _keys[1] + (byte)_keys[0];
        _keys[1] = (_keys[1] * 0x08088405) + 1;
        _keys[2] = (uint)CRC32.ComputeCrc32((int)_keys[2], (byte)(_keys[1] >> 24));
    }
}
