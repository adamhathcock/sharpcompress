using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.Common.Tar.Headers;
using SharpCompress.IO;

namespace SharpCompress.Common.Tar;

internal static partial class TarHeaderFactory
{
    internal static async IAsyncEnumerable<TarHeader?> ReadHeaderAsync(
        StreamingMode mode,
        Stream stream,
        IArchiveEncoding archiveEncoding
    )
    {
#if NET8_0_OR_GREATER
        await using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#else
        using var reader = new AsyncBinaryReader(stream, leaveOpen: true);
#endif

        var globalPaxMetadata = new TarHeader.PaxMetadata();
        var position = mode == StreamingMode.Seekable ? stream.Position : 0;

        while (true)
        {
            TarHeader? header = null;
            try
            {
                if (mode == StreamingMode.Seekable)
                {
                    stream.Position = position;
                }
                header = new TarHeader(archiveEncoding);
                if (!await header.ReadAsync(reader, globalPaxMetadata).ConfigureAwait(false))
                {
                    yield break;
                }
                // PAX metadata can replace the raw size; validate before either mode uses it.
                var paddedSize = PadTo512(header.Size);
                switch (mode)
                {
                    case StreamingMode.Seekable:
                        {
                            header.DataStartPosition = stream.Position;

                            // Reject padded sizes or end offsets that would wrap into a backward seek.
                            stream.Position = checked(stream.Position + paddedSize);
                            position = stream.Position;
                        }
                        break;
                    case StreamingMode.Streaming:
                        {
                            header.PackedStream = new TarReadOnlySubStream(
                                stream,
                                header.Size,
                                drainOnDispose: false
                            );
                        }
                        break;
                    default:
                    {
                        throw new InvalidFormatException("Invalid StreamingMode");
                    }
                }
            }
            catch
            {
                header = null;
            }
            yield return header;
        }
    }
}
