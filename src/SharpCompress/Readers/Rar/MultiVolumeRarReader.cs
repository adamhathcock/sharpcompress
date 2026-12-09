using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.Common.Rar;

namespace SharpCompress.Readers.Rar;

internal partial class MultiVolumeRarReader : RarReader
{
    private readonly IEnumerator<Stream> streams;
    private Stream? tempStream;

    internal MultiVolumeRarReader(IEnumerable<Stream> streams, ReaderOptions options)
        : base(options) => this.streams = streams.GetEnumerator();

    protected override void ValidateArchive(RarVolume archive) { }

    protected override Stream RequestInitialStream()
    {
        if (streams.MoveNext())
        {
            return streams.Current;
        }
        throw new MultiVolumeExtractionException(
            "No stream provided when requested by MultiVolumeRarReader"
        );
    }

    internal override bool NextEntryForCurrentStream()
    {
        if (!base.NextEntryForCurrentStream())
        {
            // if we're got another stream to try to process then do so
            return streams.MoveNext() && LoadStreamForReading(streams.Current);
        }
        return true;
    }

    protected override IEnumerable<FilePart> CreateFilePartEnumerableForCurrentEntry()
    {
        var enumerator = new MultiVolumeStreamEnumerator(this, streams, tempStream);
        tempStream = null;
        return enumerator;
    }

    // Async method and MultiVolumeStreamAsyncEnumerator moved to MultiVolumeRarReader.Async.cs

    private class MultiVolumeStreamEnumerator : IEnumerable<FilePart>, IEnumerator<FilePart>
    {
        private readonly MultiVolumeRarReader reader;
        private readonly RarReaderEntry entry;
        private readonly IEnumerator<Stream> nextReadableStreams;
        private Stream? tempStream;
        private bool isFirst = true;

        internal MultiVolumeStreamEnumerator(
            MultiVolumeRarReader r,
            IEnumerator<Stream> nextReadableStreams,
            Stream? tempStream
        )
        {
            reader = r;
            entry = r.Entry;
            this.nextReadableStreams = nextReadableStreams;
            this.tempStream = tempStream;
        }

        public IEnumerator<FilePart> GetEnumerator() => this;

        IEnumerator IEnumerable.GetEnumerator() => this;

        public FilePart Current { get; private set; } = null!;

        public void Dispose() { }

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            if (isFirst)
            {
                Current = reader.Entry.Parts.First();
                isFirst = false; //first stream already to go
                return true;
            }

            if (!reader.Entry.IsSplitAfter)
            {
                return false;
            }
            if (tempStream != null)
            {
                reader.LoadStreamForReading(tempStream);
                tempStream = null;
            }
            else if (!nextReadableStreams.MoveNext())
            {
                throw new MultiVolumeExtractionException(
                    "No stream provided when requested by MultiVolumeRarReader"
                );
            }
            else
            {
                reader.LoadStreamForReading(nextReadableStreams.Current);
            }

            Current = reader.Entry.Parts.First();
            if (!reader.Entry.IsSplitAfter)
            {
                // Only the last part's header holds the CRC of the whole file. reader.Entry now
                // points at that part, so hand its header to the entry the caller already has.
                entry.LastPartFileHeader = reader.Entry.FileHeader;
            }
            return true;
        }

        public void Reset() { }
    }
}
