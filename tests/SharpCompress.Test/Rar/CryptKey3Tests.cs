using System;
using System.Linq;
using System.Security.Cryptography;
using SharpCompress.Common.Rar;
using Xunit;

namespace SharpCompress.Test.Rar;

public class CryptKey3Tests
{
    // Expected values come from a separate implementation of unrar's SetKey30 (crypt3.cpp) and
    // sha1_process_rar29 (sha1.cpp). Stored RAR 2.9 archives encrypted with each salt, key and IV
    // were extracted by 7-Zip 26.06 with the same password, which it accepted.
    // 28 and 29 UTF-16 code units are the boundary where the password and salt reach 65 bytes and
    // unrar starts rewriting the password buffer while hashing it.
    [Theory]
    [InlineData(
        "Secret12",
        "D2BB56E32127151D",
        "8F4EA1F18B67DD5D1B4CA74732D8C28A",
        "6E236A637428952DAD5ECDF3215376C1"
    )]
    [InlineData(
        "Abcdefghij0123456789KLMNOPQR",
        "A8190E36717AF5E0",
        "92B3087F56F95C6F92E5E5E1D8D7F7B6",
        "A37816E0DFB240E5460A3922415C1556"
    )]
    [InlineData(
        "Abcdefghij0123456789KLMNOPQRS",
        "87C80FC938281C6B",
        "F8CDB469F42EF66E55AD27123D96B685",
        "6EBEBDBCE1AA61EE5A4E5950DCB329B1"
    )]
    [InlineData(
        "Abcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij0123456789KLMN",
        "2D44FBD4115EBC87",
        "41C1F168E8CBA450AD43A299C3314A28",
        "3C2228A8BD1DED2EA48EB1EA38340907"
    )]
    [InlineData(
        "Abcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij012345678",
        "3ED3EBE03F1D3177",
        "EE4AAEF5D90FCDA99F46F375E036CC5D",
        "9678113A51B21EFC817A3E5868452E38"
    )]
    [InlineData(
        "パスワード",
        "154C3D186E48775B",
        "6C8E5F07226321EC452E111E255343E6",
        "1112F280D31069CC3495E4838AEE76DA"
    )]
    [InlineData(
        "日本語のパスワード日本語のパスワード日本語のパスワード日",
        "8AD29847032D1A1E",
        "057A60200CECEA83125D05EF3EE356F7",
        "6D89A36566223C07E8A39ACC346BAD99"
    )]
    [InlineData(
        "日本語のパスワード日本語のパスワード日本語のパスワード日本",
        "A54BFCC27516B773",
        "F19CA2829EDA2F3A2510CECBF5C90B12",
        "C3577E0D4941BD8702CB349686E22C55"
    )]
    [InlineData(
        "café-Paßwort",
        "D2ECD2D3EFA7EBFE",
        "1318E16A6AE7A99FF56B33C440331FF6",
        "FA79C825556714C14D18BB6BCA1EC613"
    )]
    [InlineData(
        "鍵🔑テスト",
        "F5E0AC4DF8EB1011",
        "E96749870584E78E26DD6E345F1F9BAB",
        "B20312D38523C58DBA5F4934838F1E99"
    )]
    [InlineData(
        "鍵🔑テスト鍵🔑テスト鍵🔑テスト鍵🔑テスト鍵🔑テス",
        "F8C148F5D0CF3C11",
        "CE895C06FD8A883E84B2F85D2BAAA8C1",
        "6AD78D02CC924393B7748415FCEDF3E6"
    )]
    public void Rar3_DerivedKey_MatchesUnrar(string password, string salt, string key, string iv)
    {
        var saltBytes = FromHex(salt);
        var (actualKey, actualIV) = CryptKey3.DeriveKey(password, saltBytes);

        Assert.Equal(FromHex(key), actualKey);
        Assert.Equal(FromHex(iv), actualIV);
        Assert.Equal(FromHex(salt), saltBytes);
    }

    [Fact]
    public void Rar3_DerivedKey_IgnoresCharactersAfter127()
    {
        var salt = FromHex("3ED3EBE03F1D3177");
        var password = string.Concat(Enumerable.Repeat("Abcdefghij0123456789KLMNOPQRSTuvwxyz", 6));

        var (key, iv) = CryptKey3.DeriveKey(password, salt);

        Assert.Equal(FromHex("EE4AAEF5D90FCDA99F46F375E036CC5D"), key);
        Assert.Equal(FromHex("9678113A51B21EFC817A3E5868452E38"), iv);
    }

    [Fact]
    public void Rar3_DerivedKey_KeepsHalfOfSurrogatePairCutAt127()
    {
        // The 127-character cut leaves only the high surrogate of the emoji. unrar and 7-Zip hash
        // that code unit as is, not as U+FFFD; 7-Zip extracted an archive made with this key when
        // given the whole password.
        var salt = FromHex("BC2417829890E0D0");
        var password =
            "Abcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij0123456789KLMNOPQRSTuvwxyzAbcdefghij01234567🔑tail";

        var (key, iv) = CryptKey3.DeriveKey(password, salt);

        Assert.Equal(FromHex("214CB11104FC6774D7C40A03340FAB3E"), key);
        Assert.Equal(FromHex("DBC69A6625D765709634DD0DF6ADEB6A"), iv);
    }

    [Fact]
    public void Rar3_Transformer_DecryptsWithDerivedKey()
    {
        var salt = FromHex("154C3D186E48775B");
        var plain = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] cipher;
        using (var aes = Aes.Create())
        {
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            aes.Key = FromHex("6C8E5F07226321EC452E111E255343E6");
            aes.IV = FromHex("1112F280D31069CC3495E4838AEE76DA");
            using var encryptor = aes.CreateEncryptor();
            cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
        }

        using var decryptor = new CryptKey3("パスワード").Transformer(salt);

        Assert.Equal(plain, decryptor.TransformFinalBlock(cipher, 0, cipher.Length));
    }

    [Fact]
    public void Rar3_KeyCache_MatchesInputs_AndBoundsRetention()
    {
        var cache = new RarKeyCache();
        var salt = new byte[8];
        var original = cache.GetRar3Keys("test", salt);
        Assert.Same(original, cache.GetRar3Keys("test", (byte[])salt.Clone()));
        Assert.NotSame(original, cache.GetRar3Keys("other", salt));
        Assert.NotSame(original, cache.GetKeys("test", salt, 0));
        salt[0] = 1;
        Assert.NotEqual(original[0], cache.GetRar3Keys("test", salt)[0]);
        Assert.Same(original, cache.GetRar3Keys("test", new byte[8]));
        salt[0] = 2;
        cache.GetRar3Keys("test", salt);
        Assert.NotSame(original, cache.GetRar3Keys("test", new byte[8]));
    }

    [Fact]
    public void Rar3_Key_DecryptsTheSame_OnCacheHit()
    {
        var cache = new RarKeyCache();
        var salt = FromHex("154C3D186E48775B");
        using var first = new CryptKey3("test", cache).Transformer(salt);
        using var second = new CryptKey3("test", cache).Transformer(salt);
        using var fresh = new CryptKey3("test").Transformer(salt);
        var expected = fresh.TransformFinalBlock(new byte[32], 0, 32);

        Assert.Equal(expected, first.TransformFinalBlock(new byte[32], 0, 32));
        Assert.Equal(expected, second.TransformFinalBlock(new byte[32], 0, 32));
    }

    private static byte[] FromHex(string hex) =>
        Enumerable
            .Range(0, hex.Length / 2)
            .Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16))
            .ToArray();
}
