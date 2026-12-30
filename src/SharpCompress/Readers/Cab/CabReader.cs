using System.Collections.Generic;
using System.IO;
using SharpCompress.Common;
using SharpCompress.Common.Cab;

namespace SharpCompress.Readers.Cab;

/// <summary>
/// Reads Microsoft cabinets (.cab) forward only.
/// </summary>
public partial class CabReader : AbstractReader<CabEntry, CabVolume>
{
    private CabReader(Stream stream, ReaderOptions options)
        : base(options, ArchiveType.Cab) => Volume = new CabVolume(stream, options);

    public override CabVolume Volume { get; }

    protected override IEnumerable<CabEntry> GetEntries(Stream stream)
    {
        var input = new CabInput(stream);
        Volume.Header = CabHeader.Read(input, Options.ArchiveEncoding);
        foreach (var entry in CreateEntries(input, Volume.Header.Files))
        {
            yield return entry;
        }
    }

    protected override async IAsyncEnumerable<CabEntry> GetEntriesAsync(Stream stream)
    {
        var input = new CabInput(stream);
        Volume.Header = await CabHeader
            .ReadAsync(input, Options.ArchiveEncoding, CurrentMoveCancellationToken)
            .ConfigureAwait(false);
        foreach (var entry in CreateEntries(input, Volume.Header.Files))
        {
            yield return entry;
        }
    }

    // Does not read from the stream, so sync and async readers can share it.
    private IEnumerable<CabEntry> CreateEntries(CabInput input, IReadOnlyList<CabFileHeader> files)
    {
        CabFolderDecoder? decoder = null;
        CabSharedData? sharedData = null;
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                if (decoder is null || !ReferenceEquals(files[i - 1].Folder, file.Folder))
                {
                    decoder?.Dispose();
                    decoder = new CabFolderDecoder(input, file.Folder);
                }
                if (i == 0 || !file.HasSameData(files[i - 1]))
                {
                    sharedData?.Dispose();
                    var isShared = i + 1 < files.Count && file.HasSameData(files[i + 1]);
                    sharedData = isShared ? new CabSharedData() : null;
                }
                yield return new CabEntry(
                    new CabFilePart(file, decoder, sharedData, Options.ArchiveEncoding),
                    Options
                );
            }
        }
        finally
        {
            sharedData?.Dispose();
            decoder?.Dispose();
        }
    }
}
