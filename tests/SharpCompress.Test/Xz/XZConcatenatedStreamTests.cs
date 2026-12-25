using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Compressors.Xz;
using SharpCompress.Providers;
using SharpCompress.Providers.Default;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Xz;

public class XzConcatenatedStreamTests : XzTestsBase
{
    // A tar with the entries first.txt and second.txt, compressed to two XZ streams.
    // The first stream ends between the two entries.
    private const string CutBetweenEntries =
        "/Td6WFoAAATm1rRGAgAhARwAAAAQz1jM4AP/AENdADMaSqwMcyl56jsEt7/m5qYFDPyIuxe6qpew3pshEmnoh2RfZO2fLrAheF/G7/x8hRpaeHriJMM0FLpuvzBrr3jCKAAAAOxdLugIMi/eAAFfgAgAAACC9t9KscRn+wIAAAAABFla/Td6WFoAAATm1rRGAgAhARwAAAAQz1jM4Af/AEldADmZSJGxaZZhciTsNW/Ap/gSE7NoyQfAexa9byTyqb/AbEtRRrpdP4VP1+UhLgi0kgJeV/EWwUt9LznHIvSbKvsmUpIjfSbAkgAAAAAA0qJdGu0gu1oAAWWAEAAAADmtk3qxxGf7AgAAAAAEWVo=";

    // The first stream ends inside the header of the second entry.
    private const string CutInsideEntry =
        "/Td6WFoAAATm1rRGAgAhARwAAAAQz1jM4ASvAFddADMaSqwMcyl56jsEt7/m5qYFDPyIuxe6qpew3pshEmnoh2RfZO2fLrAheF/G7/x8hRpaeHriJMM0FLpuvzBrr3sg3ghkwfGvjAV4bogcaJNI3H2bPM0AAAAAcUBYdRBgJnwAAXOwCQAAACzsLCOxxGf7AgAAAAAEWVr9N3pYWgAABObWtEYCACEBHAAAABDPWMzgB08AKV0AAG56u0fI1boT05sSw7EAaIHIMSvUv60X02fFWfA1xd+hjMavyn/JjgAAAAAANpXWlEeqbP4AAUXQDgAAAGhH6vWxxGf7AgAAAAAEWVo=";

    [Theory]
    [InlineData(0, "", false)]
    [InlineData(0, "", true)]
    [InlineData(4, "", false)]
    [InlineData(4, "", true)]
    [InlineData(12, "\0\0", false)]
    [InlineData(12, "\0\0", true)]
    [InlineData(0, "other data", false)]
    [InlineData(0, "other data", true)]
    public async Task Reads_All_Concatenated_Streams(int padding, string trailer, bool useAsync)
    {
        byte[] input =
        [
            .. Compressed,
            .. new byte[padding],
            .. CompressedEmpty,
            .. new byte[padding],
            .. CompressedIndexed,
            .. new byte[padding],
            .. Encoding.ASCII.GetBytes(trailer),
        ];

        using var output = new MemoryStream();
        using var xz = new XZStream(new MemoryStream(input));
        if (useAsync)
        {
            await xz.CopyToAsync(output, 1000, TestContext.Current.CancellationToken);
        }
        else
        {
            xz.CopyTo(output, 1000);
        }

        Assert.Equal(Original + OriginalIndexed, Encoding.ASCII.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Entry_Ends_After_One_Stream(bool useAsync)
    {
        using var input = new MemoryStream([.. Compressed, .. Compressed]);
        var provider = new XzCompressionProvider();
        var context = new CompressionContext { InputSize = -1, OutputSize = -1 };
        using var output = new MemoryStream();
        using var xz = useAsync
            ? await provider.CreateDecompressStreamAsync(
                input,
                context,
                TestContext.Current.CancellationToken
            )
            : provider.CreateDecompressStream(input, context);
        xz.CopyTo(output);

        Assert.Equal(OriginalBytes, output.ToArray());
        Assert.Equal(Compressed.Length, input.Position);
    }

    [Theory]
    [InlineData(CutBetweenEntries, false)]
    [InlineData(CutBetweenEntries, true)]
    [InlineData(CutInsideEntry, false)]
    [InlineData(CutInsideEntry, true)]
    public async Task Tar_Xz_Reads_All_Concatenated_Streams(string archive, bool useAsync)
    {
        var input = new ForwardOnlyStream(new MemoryStream(Convert.FromBase64String(archive)));
        var entries = new List<string>();
        if (useAsync)
        {
            var token = TestContext.Current.CancellationToken;
            await using var reader = await ReaderFactory.OpenAsyncReader(
                new AsyncOnlyStream(input),
                cancellationToken: token
            );
            while (await reader.MoveToNextEntryAsync(token))
            {
                using var content = new MemoryStream();
                await reader.WriteEntryToAsync(content, token);
                entries.Add(reader.Entry.Key + ": " + Encoding.ASCII.GetString(content.ToArray()));
            }
        }
        else
        {
            using var reader = ReaderFactory.OpenReader(input);
            while (reader.MoveToNextEntry())
            {
                using var content = new MemoryStream();
                reader.WriteEntryTo(content);
                entries.Add(reader.Entry.Key + ": " + Encoding.ASCII.GetString(content.ToArray()));
            }
        }

        Assert.Equal(["first.txt: first entry", "second.txt: second entry"], entries);
    }
}
