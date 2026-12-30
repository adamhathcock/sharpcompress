using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Cab;
using SharpCompress.Readers;
using SharpCompress.Readers.Cab;

namespace SharpCompress.Factories;

/// <summary>
/// Represents the foundation factory of Microsoft cabinets.
/// </summary>
public partial class CabFactory : Factory, IReaderFactory
{
    public override string Name => "Cab";

    public override ArchiveType? KnownArchiveType => ArchiveType.Cab;

    public override IEnumerable<string> GetSupportedExtensions()
    {
        yield return "cab";
    }

    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async ValueTask<bool> IsArchiveAsync(
        Stream stream,
        ReaderOptions readerOptions,
        CancellationToken cancellationToken = default
    )
    {
        var signature = new byte[CabHeader.SignatureSize];
        return await stream.ReadFullyAsync(signature, cancellationToken).ConfigureAwait(false)
            && CabHeader.IsSignature(signature);
    }

    public IReader OpenReader(Stream stream, ReaderOptions? options) =>
        CabReader.OpenReader(stream, options);

    public ValueTask<IAsyncReader> OpenAsyncReader(
        Stream stream,
        ReaderOptions? options,
        CancellationToken cancellationToken = default
    ) => CabReader.OpenAsyncReader(stream, options, cancellationToken);
}
