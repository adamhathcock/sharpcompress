using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using Xunit;

namespace SharpCompress.Test.SevenZip;

public class SevenZipDeflate64Tests
{
    // Written with py7zr and FILTER_DEFLATE64. Both files share one solid folder.
    private const string Archive =
        "N3q8ryccAAQ9P3oESgMAAAAAAAAVAAAAAAAAAHyHPdHtwc1HGAwcAOAdJslMkg4dZpLJTH7fH5kkSZIkSYdMJpl0mGSSJMkOkw6TJEkmmSSTSaZDMkky2WmSTIckSTKZmXn/kfd57j159+zB07ePfz98+evr90cfX7/58vzvH/v06sX7+58/fIufe5ctVwfndT/Wd0uXB8f228rKu0/mZ4+a/t1WztRXd+30NQ8c9jf2bLVWyGTJ6QVsjoxu19zdVC22NwydTQ8vFaxOrRWtjM9dT3T0btQWFnceLywcdxYX1m70dkxcz42vFK1NrRYsDU+fDTW0L1bd3NVsj45swsVpyaRUtG71NPYfDjT37XRV189U3v5rOpqdP+kuL2vbHxtcLt1d/1F3fnDVcrn3897/PZyevHv24Onbx78fvvz19fujj6/ffHn+9499evXi/f3PH77Fz73LlquD87of67uly4Nj+21l5d0n87NHTf9uK2fqq7t2+poHDvsbe7ZaK2Sy5PQCNkdGt2vubqoW2xuGzqaHlwpWp9aKVsbnric6ejdqC4s7jxcWjjuLC2s3ejsmrufGV4rWplYLloanz4Ya2herbu5qtkdHNuHitGRSKlq3ehr7Dwea+3a6qutnKm//NR3Nzp90l5e17Y8NLpfurv+oOz+4arnc+wlILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah4JSCxqHglILGoeCUgsah75H+AAcgBqXQAAgTMHrg/VR5unFyTT/rKXftJbyFF9nLIE+14KViiDYJUG3dP4kbE7HjJvox2bK91GSLPKaBfXThILQw4jtPC48w8mCUGb3pISMp0j1xC4G+cVkKZnWTzYex602tdzNjQ1OFQW26vEAAAAABcGgtgBCXIABwsBAAEhIQEYDHMAAA==";

    // The second marker is 40200 bytes behind the first one, out of reach for plain Deflate.
    private static byte[] CreateFar()
    {
        var marker = Enumerable.Range(0, 200).Select(i => (byte)(i * i * 31 + i * 7)).ToArray();
        return marker.Concat(new byte[40000]).Concat(marker).ToArray();
    }

    private static byte[] CreateText() =>
        Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0123456789", 50)));

    [Fact]
    public void SevenZipArchive_Deflate64()
    {
        using var archive = SevenZipArchive.OpenArchive(
            new MemoryStream(Convert.FromBase64String(Archive))
        );
        var entries = archive.Entries.ToArray();
        Assert.Equal(new[] { "far.bin", "text.txt" }, entries.Select(e => e.Key));

        foreach (
            var (entry, expected) in entries.Zip(new[] { CreateFar(), CreateText() }, (e, x) =>
                (e, x)
            )
        )
        {
            using var output = new MemoryStream();
            using var stream = entry.OpenEntryStream();
            stream.CopyTo(output);
            Assert.Equal(CompressionType.Deflate64, entry.CompressionType);
            Assert.Equal(expected, output.ToArray());
        }
    }

    [Fact]
    public async Task SevenZipArchive_Deflate64_Async()
    {
        await using var archive = await SevenZipArchive.OpenAsyncArchive(
            new MemoryStream(Convert.FromBase64String(Archive))
        );
        var entries = await archive.EntriesAsync.ToListAsync();
        Assert.Equal(2, entries.Count);

        for (var i = 0; i < entries.Count; i++)
        {
            using var output = new MemoryStream();
            using var stream = await entries[i].OpenEntryStreamAsync();
            await stream.CopyToAsync(output);
            Assert.Equal(i == 0 ? CreateFar() : CreateText(), output.ToArray());
        }
    }

    [Fact]
    public void SevenZipArchive_Deflate64_ExtractAllEntries()
    {
        using var archive = SevenZipArchive.OpenArchive(
            new MemoryStream(Convert.FromBase64String(Archive))
        );
        using var reader = archive.ExtractAllEntries();

        foreach (var expected in new[] { CreateFar(), CreateText() })
        {
            Assert.True(reader.MoveToNextEntry());
            using var output = new MemoryStream();
            reader.WriteEntryTo(output);
            Assert.Equal(expected, output.ToArray());
        }
        Assert.False(reader.MoveToNextEntry());
    }
}
