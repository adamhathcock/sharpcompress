using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SharpCompress.Archives.SevenZip;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipPpmdFilterTests : TestBase
{
    // The first 4208 bytes of exe/test.exe, packed with 7z a -t7z -m0=PPMd ppmd-bcj.7z test.exe.
    // 7-Zip itself puts the BCJ filter in front of the coder for executables. The data ends inside
    // a JMP instruction, which the filter must leave alone because its operand is cut off.
    private const int Length = 4208;
    private const string PpmdBcj =
        "N3q8ryccAAR8IZ4PUAEAAAAAAABqAAAAAAAAAIJcsdMATQ+zU1gOOPLuVjtemHY0zPDL+OI6a8B6V/LY4tnUtwqkHkgS3vORycJy8q9Rg9rpW1ui0Leut74JwDZi0j5mmM/gtDTBov8qrkPqUPEKZBwDfs4DXIHNOUmKhY4ImggvZf6rp7ygjzdWewhOR+/CijSRqduC28AhO8EGdhIT/vU/IHUpL0IsV16uky41989WUlWGGwH8ysbV+bZtBm29UlMJMEX9kK63dZoAbi4gop2G/8O2G2Mks0a9tGgUF1JYBIHLM1Mbxd85elvLs2K6xRNoyj9Bx4apxedrRjvdi0JEZAKgpDHuoXBJpu3nNaswn94gaHxBdsO8GR/EIQ3KMhIsOzK8bwQhUqxycRfVrIFj7lbDWFo/ILgI5JG1+pOfsEX47EICcFJNL1Vlxy0mT8veQxi0hXL8kFZmujxuInVPHRrlGJWUo9h3qxNgWgABBAYAAQmBUAAHCwEAAiMDBAEFBgAAAgAEAwMBAwEADJBwkHAACAoBA+DYhQAABQEZCwAAAAAAAAAAAAAAERMAdABlAHMAdAAuAGUAeABlAAAAGQAUCgEAAABtxkcX2gEVBgEAIIC2gQAA";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SevenZipArchive_PPMd_Behind_Filter_Ends_At_Unpacked_Size(bool async)
    {
        using var input = new MemoryStream(Convert.FromBase64String(PpmdBcj));
        using var output = new MemoryStream();
        if (async)
        {
            await using var archive = await SevenZipArchive.OpenAsyncArchive(input);
            var entry = await archive.EntriesAsync.SingleAsync();
            using var stream = await entry.OpenEntryStreamAsync();
            await stream.CopyToAsync(output);
        }
        else
        {
            using var archive = SevenZipArchive.OpenArchive(input);
            using var stream = archive.Entries.Single().OpenEntryStream();
            stream.CopyTo(output);
        }

        var original = File.ReadAllBytes(Path.Combine(ORIGINAL_FILES_PATH, "exe", "test.exe"));
        Assert.Equal(original.Take(Length), output.ToArray());
    }
}
