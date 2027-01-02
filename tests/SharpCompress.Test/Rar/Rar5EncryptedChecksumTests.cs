using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Rar;

/// <summary>
/// RAR5 stores a MAC instead of the checksum of an encrypted file (-p), unless the headers are
/// encrypted too (-hp). Both have to be checked, or damaged data is returned without an error.
/// </summary>
public class Rar5EncryptedChecksumTests : TestBase
{
    [Theory]
    [InlineData("-p")]
    [InlineData("-hp")]
    [InlineData("-htb -p")]
    [InlineData("-htb -hp")]
    public async Task Rar5_Encrypted_ReadsContents(string switches)
    {
        var (archive, _) = GetArchive(switches);
        await ForEachApi(
            async (useReader, useAsync) =>
                Assert.Equal("hello", await ReadAsync(archive, useReader, useAsync))
        );
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("-hp")]
    [InlineData("-htb -p")]
    [InlineData("-htb -hp")]
    public async Task Rar5_Encrypted_DamagedData_Throws(string switches)
    {
        var (archive, dataPosition) = GetArchive(switches);
        archive[dataPosition] ^= 1;
        await ForEachApi(
            (useReader, useAsync) =>
                Assert.ThrowsAsync<InvalidFormatException>(() =>
                    ReadAsync(archive, useReader, useAsync)
                )
        );
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("-htb -p")]
    public async Task Rar5_Encrypted_DamagedData_WithoutCheckCrc_IsReturned(string switches)
    {
        var (archive, dataPosition) = GetArchive(switches);
        archive[dataPosition] ^= 1;
        await ForEachApi(
            async (useReader, useAsync) =>
            {
                var contents = await ReadAsync(archive, useReader, useAsync, checkCrc: false);
                Assert.Equal(5, contents.Length);
                Assert.NotEqual("hello", contents);
            }
        );
    }

    private static async Task ForEachApi(Func<bool, bool, Task> test)
    {
        foreach (var useReader in new[] { false, true })
        {
            foreach (var useAsync in new[] { false, true })
            {
                await test(useReader, useAsync);
            }
        }
    }

    private static async Task<string> ReadAsync(
        byte[] archiveBytes,
        bool useReader,
        bool useAsync,
        bool checkCrc = true
    )
    {
        var options = new ReaderOptions { Password = "test", CheckCrc = checkCrc };
        using var input = new MemoryStream(archiveBytes);
        using var output = new MemoryStream();
        if (useReader && useAsync)
        {
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(input),
                options
            );
            Assert.True(await reader.MoveToNextEntryAsync());
            await reader.WriteEntryToAsync(output);
        }
        else if (useReader)
        {
            using var reader = ReaderFactory.OpenReader(input, options);
            Assert.True(reader.MoveToNextEntry());
            reader.WriteEntryTo(output);
        }
        else if (useAsync)
        {
            await using var archive = await RarArchive.OpenAsyncArchive(
                new AsyncOnlyStream(input),
                options
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                await entry.WriteToAsync(output);
            }
        }
        else
        {
            using var archive = RarArchive.OpenArchive(input, options);
            Assert.Single(archive.Entries).WriteTo(output);
        }
        return Encoding.GetEncoding(28591).GetString(output.ToArray());
    }

    /// <summary>
    /// Made by RAR 7.13: rar a -ma5 -m0 [switches]test a.rar a.txt (a.txt contains "hello").
    /// </summary>
    private static (byte[] Archive, int DataPosition) GetArchive(string switches) =>
        switches switch
        {
            "-p" => (Convert.FromBase64String(Crc), 110),
            "-hp" => (Convert.FromBase64String(CrcEncryptedHeaders), 190),
            "-htb -p" => (Convert.FromBase64String(Blake2), 141),
            "-htb -hp" => (Convert.FromBase64String(Blake2EncryptedHeaders), 222),
            _ => throw new ArgumentException(switches, nameof(switches)),
        };

    private const string Crc =
        "UmFyIRoHAQAzkrXlCgEFBgAFAQGAgAA1906VUgIDPJAABIUAIKYNCKWAAAAFYS50eHQwAQADD4No"
        + "JnEGyAQm9ViR3gxH9aJs7o/Ha8R8BS5e5FqE6QcDffXDKf+xipj2D8RnCgMCGEQIewSZ3QEf9+JX"
        + "XbYzwqJcUP8CD6sHHXdWUQMFBAA=";

    private const string CrcEncryptedHeaders =
        "UmFyIRoHAQD0fKthIQQAAAEPkccN6FRPYorGqR88S8nOH5x+QsgnX8BKrrYpyKa7Wf6zRzUJWE6I"
        + "s9nbxUUjrBBM93A2E9uoHPEatxEJXSvfHIBZovRimct1MmRgPwjpLhd0XT3d/BqTK++Sn3lfJcQv"
        + "yJeSXEiaAuWnSTLfyBecMlGT3op68h4Nr2hyTiiSeQNtzw06mTlYCJnNtusJpWG2mJ/uEhyr24jl"
        + "LqG+TfGKHlhlJjFPCb6qLnVrnh3bWV00pkY7Qwg/t5gb11SUPn00kWgpWmFRslABODYC5JYluTGh"
        + "x0fCJj3/c6BDhw==";

    private const string Blake2 =
        "UmFyIRoHAQAzkrXlCgEFBgAFAQGAgADiUhx5cQIDX5AAAIUAIIAAAAVhLnR4dDABAAMPJ272CB/E"
        + "Omjuf+PrAML7fp4p9MD0OkFr5Me2gD+mJ+9dOxCho8v3kMg1SKQiAgCLNRPvkMUGFbD3Dengj3zG"
        + "AJtdpjdNoLiShIYTyY6doQoDAhhECHsEmd0B78Jlm8pWlDXi2Mmos8zYiB13VlEDBQQA";

    private const string Blake2EncryptedHeaders =
        "UmFyIRoHAQBLKjncIQQAAAEPATPaluWyugUdkfcQTb0yUuHCfs/jEqxotVJXKu+0bS3pV+A+7EmB"
        + "yLYVQHf5BG24WjP/mapXQ0D5d0BBigeV4VYk+1DnTlufO8F8pzJPijwMFOwr3jkM1yITVqEdt6y5"
        + "SVG6mPvQtrazY/USBx7W91dxXndsjkAinmSzjH6PXW516NmJ1hKSJNVD83Q1K5NyTryShAThUQFx"
        + "fZFdPHsrXdtXGQdnNrg1dKcAXu8CgrFTPWDNBQp+JTa/iJ+7pPJWNOEQ0BjRBkUX8BKYZsU2QOsr"
        + "chDPo/bUIw6aE4rE4ba7RjfB4gpy6pBCp4pqXKbhOC/WSVFUKGpjk5P1";
}
