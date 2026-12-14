using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;

namespace SharpCompress.Archives.Rar;

public partial class RarArchive
{
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            DisposeUnpackers();
            _disposed = true;
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override async ValueTask<IAsyncReader> CreateReaderForSolidExtractionAsync()
    {
        if (await this.IsMultipartVolumeAsync().ConfigureAwait(false))
        {
            var streams = await VolumesAsync
                .Select(volume =>
                {
                    volume.Stream.Position = 0;
                    return volume.Stream;
                })
                .ToListAsync()
                .ConfigureAwait(false);
            var reader = (RarReader)RarReader.OpenReader(streams, ReaderOptions);
            reader.SplitFileCrcs = GetSplitFileCrcs(
                await EntriesAsync.ToListAsync().ConfigureAwait(false)
            );
            return reader;
        }

        var stream = (await VolumesAsync.FirstAsync().ConfigureAwait(false)).Stream;
        stream.Position = 0;
        return (RarReader)RarReader.OpenReader(stream, ReaderOptions);
    }

    public override async ValueTask<bool> IsSolidAsync() =>
        await (await VolumesAsync.CastAsync<RarVolume>().FirstAsync().ConfigureAwait(false))
            .IsSolidArchiveAsync()
            .ConfigureAwait(false);
}
