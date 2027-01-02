using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SharpCompress.Common.Rar;

/// <summary>
/// RAR5 stores a MAC instead of the checksum of an encrypted file when the headers are not
/// encrypted, because the plain checksum would tell something about the contents.
/// </summary>
/// <remarks>
/// See ConvertHashToMAC in reference/unrar/crypt5.cpp.
/// </remarks>
internal static class Rar5ChecksumMac
{
    internal static uint Convert(uint crc, byte[] hashKey)
    {
        var bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, crc);
        ReadOnlySpan<byte> mac = Convert(bytes, hashKey);

        uint result = 0;
        for (; !mac.IsEmpty; mac = mac.Slice(sizeof(uint)))
        {
            result ^= BinaryPrimitives.ReadUInt32LittleEndian(mac);
        }
        return result;
    }

    internal static byte[] Convert(byte[] hash, byte[] hashKey)
    {
        using var hmac = new HMACSHA256(hashKey);
        return hmac.ComputeHash(hash);
    }
}
