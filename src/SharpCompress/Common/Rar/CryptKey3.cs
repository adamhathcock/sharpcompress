using System;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using SharpCompress.Common.Rar.Headers;

namespace SharpCompress.Common.Rar;

[SuppressMessage(
    "Security",
    "CA5350:Do Not Use Weak Cryptographic Algorithms",
    Justification = "RAR3 key derivation is SHA-1 based by format definition."
)]
internal class CryptKey3 : ICryptKey
{
    const int AES_128 = 128;

    // unrar cuts RAR 3.x passwords to MAXPASSWORD - 1 = 127 UTF-16 code units: SecPassword::Get
    // terminates the copy at MaxSize - 1 (reference/unrar/rardefs.hpp, crypt.cpp, secpassword.cpp).
    // 7-Zip does the same (kPasswordLen_MAX in RarHandler.cpp).
    internal const int MAX_PASSWORD_LENGTH = 127;

    private readonly string _password;
    private readonly RarKeyCache _keyCache;

    public CryptKey3(string? password, RarKeyCache? keyCache = null)
    {
        _password = password ?? string.Empty;
        _keyCache = keyCache ?? new RarKeyCache();
    }

    public ICryptoTransform Transformer(byte[] salt)
    {
        var keys = _keyCache.GetRar3Keys(_password, salt);

        var aes = Aes.Create();
        aes.KeySize = AES_128;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = keys[0];
        aes.IV = keys[1];
        return aes.CreateDecryptor();
    }

    internal static (byte[] Key, byte[] IV) DeriveKey(string password, byte[] salt)
    {
        var aesIV = new byte[EncryptionConstV5.SIZE_INITV];

        // RAR 3.x hashes the password as UTF-16LE, not as UTF-8. Like WideToRaw in
        // reference/unrar/unicode.cpp, store each code unit as is, low byte first. Encoding.Unicode
        // would replace a surrogate pair cut in half at the length limit with U+FFFD.
        var length = Math.Min(password.Length, MAX_PASSWORD_LENGTH);
        var rawLength = 2 * length;
        var rawPassword = new byte[rawLength + EncryptionConstV5.SIZE_SALT30];
        for (var i = 0; i < length; i++)
        {
            rawPassword[i * 2] = (byte)password[i];
            rawPassword[(i * 2) + 1] = (byte)(password[i] >> 8);
        }

        for (var i = 0; i < salt.Length; i++)
        {
            rawPassword[i + rawLength] = salt[i];
        }

        const int noOfRounds = (1 << 18);
        const int iblock = 3;
        var roundLength = rawPassword.Length + iblock;

#if LEGACY_DOTNET
        // These targets cannot read the digest without ending the hash, so each digest below
        // hashes all the rounds again.
        using var msgDigest = SHA1.Create();
        byte[] digest;
        var data = new byte[roundLength * noOfRounds];
#else
        using var msgDigest = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        Span<byte> digest = stackalloc byte[SHA1.HashSizeInBytes];
        var data = new byte[roundLength * 64];
#endif
        var dataLength = 0;

        // A whole block can only be hashed straight from rawPassword when it is longer than one block.
        var schedule = rawPassword.Length > 64 ? new uint[80] : null;

        for (var i = 0; i < noOfRounds; i++)
        {
            rawPassword.CopyTo(data, dataLength);
            dataLength += roundLength;

            data[dataLength - 3] = (byte)i;
            data[dataLength - 2] = (byte)(i >> 8);
            data[dataLength - 1] = (byte)(i >> 16);

            // This round hashes the copy above; the rewrite only affects the following rounds.
            if (schedule is not null)
            {
                RewriteHashedBlocks(rawPassword, i * roundLength, schedule);
            }

            var needsDigest = i % (noOfRounds / EncryptionConstV5.SIZE_INITV) == 0;
#if !LEGACY_DOTNET
            if (needsDigest || dataLength == data.Length)
            {
                msgDigest.AppendData(data, 0, dataLength);
                dataLength = 0;
            }
#endif
            if (needsDigest)
            {
#if LEGACY_DOTNET
                digest = msgDigest.ComputeHash(data, 0, dataLength);
#else
                msgDigest.GetCurrentHash(digest);
#endif
                aesIV[i / (noOfRounds / EncryptionConstV5.SIZE_INITV)] = digest[19];
            }
        }
#if LEGACY_DOTNET
        digest = msgDigest.ComputeHash(data);
#else
        msgDigest.AppendData(data, 0, dataLength);
        msgDigest.GetHashAndReset(digest);
#endif

        var aesKey = new byte[EncryptionConstV5.SIZE_INITV];
        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                aesKey[(i * 4) + j] = (byte)(
                    (
                        ((digest[i * 4] * 0x1000000) & 0xff000000)
                        | (uint)((digest[(i * 4) + 1] * 0x10000) & 0xff0000)
                        | (uint)((digest[(i * 4) + 2] * 0x100) & 0xff00)
                        | (uint)(digest[(i * 4) + 3] & 0xff)
                    ) >> (j * 8)
                );
            }
        }

        return (aesKey, aesIV);
    }

    /// <summary>
    /// Reproduces a side effect of the SHA-1 code that RAR 3.x uses for key derivation
    /// (sha1_process_rar29 in reference/unrar/sha1.cpp; 7-Zip mirrors it in UpdatePswDataSha1 in RarAes.cpp).
    /// </summary>
    /// <remarks>
    /// When a whole 64-byte block is hashed straight from the password buffer, rather than through
    /// SHA-1's internal buffer, unrar expands the block's 16 big-endian words into the 80-word message
    /// schedule and writes the last 16 words back over the password buffer. Later rounds hash the changed
    /// bytes. This happens only when the password and salt span at least 65 bytes, so passwords of
    /// 29 or more UTF-16 code units derive a different key than plain SHA-1 over repeated input.
    /// The first 64 - (position % 64) bytes of a round always go through the internal buffer, even
    /// when the round starts on a block boundary, and are never rewritten.
    /// </remarks>
    /// <param name="rawPassword">The password and salt, rewritten in place.</param>
    /// <param name="position">The number of bytes hashed before this round.</param>
    /// <param name="words">Scratch space for the 80-word message schedule.</param>
    private static void RewriteHashedBlocks(byte[] rawPassword, int position, uint[] words)
    {
        for (var offset = 64 - (position & 63); offset + 64 <= rawPassword.Length; offset += 64)
        {
            for (var k = 0; k < 16; k++)
            {
                var at = offset + (k * 4);
                words[k] =
                    ((uint)rawPassword[at] << 24)
                    | ((uint)rawPassword[at + 1] << 16)
                    | ((uint)rawPassword[at + 2] << 8)
                    | rawPassword[at + 3];
            }

            for (var k = 16; k < 80; k++)
            {
                var word = words[k - 3] ^ words[k - 8] ^ words[k - 14] ^ words[k - 16];
                words[k] = (word << 1) | (word >> 31);
            }

            // unrar (RawPut4) and 7-Zip (SetUi32) both write the words back little-endian.
            for (var k = 0; k < 16; k++)
            {
                var at = offset + (k * 4);
                var word = words[64 + k];
                rawPassword[at] = (byte)word;
                rawPassword[at + 1] = (byte)(word >> 8);
                rawPassword[at + 2] = (byte)(word >> 16);
                rawPassword[at + 3] = (byte)(word >> 24);
            }
        }
    }
}
