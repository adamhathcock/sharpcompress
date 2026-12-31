using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using Xunit;

namespace SharpCompress.Test.Arc;

public class ArcReaderAsyncTests : ReaderTests
{
    public ArcReaderAsyncTests()
    {
        UseExtensionInsteadOfNameToVerify = true;
        UseCaseInsensitiveToVerify = true;
    }

    [Fact]
    public async ValueTask Arc_Uncompressed_Read_Async() =>
        await ReadAsync("Arc.uncompressed.arc", CompressionType.None);

    [Fact]
    public async ValueTask Arc_Squeezed_Read_Async() => await ReadAsync("Arc.squeezed.arc");

    [Fact]
    public async ValueTask Arc_Crunched_Read_Async() => await ReadAsync("Arc.crunched.arc");

    [Fact]
    public async Task Arc_Squeezed_Reads_Fragmented_Input_Async()
    {
        var token = TestContext.Current.CancellationToken;
        using var stream = new ShortReadStream(
            File.OpenRead(Path.Combine(TEST_ARCHIVES_PATH, "Arc.squeezed.arc"))
        );
        await using var reader = await ReaderFactory.OpenAsyncReader(
            stream,
            ReaderOptions.ForExternalStream,
            token
        );
        while (await reader.MoveToNextEntryAsync(token))
        {
            using var output = new MemoryStream();
            await reader.WriteEntryToAsync(output, token);
            Assert.Equal(reader.Entry.Size, output.Length);
        }
    }
}
