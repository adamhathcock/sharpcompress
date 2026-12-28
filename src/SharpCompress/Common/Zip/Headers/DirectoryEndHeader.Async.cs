using System;
using System.IO;
using System.Threading.Tasks;
using SharpCompress.IO;

namespace SharpCompress.Common.Zip.Headers;

internal partial class DirectoryEndHeader
{
    internal override async ValueTask Read(AsyncBinaryReader reader)
    {
        VolumeNumber = await reader.ReadUInt16Async().ConfigureAwait(false);
        FirstVolumeWithDirectory = await reader.ReadUInt16Async().ConfigureAwait(false);
        TotalNumberOfEntriesInDisk = await reader.ReadUInt16Async().ConfigureAwait(false);
        TotalNumberOfEntries = await reader.ReadUInt16Async().ConfigureAwait(false);
        DirectorySize = await reader.ReadUInt32Async().ConfigureAwait(false);
        DirectoryStartOffsetRelativeToDisk = await reader.ReadUInt32Async().ConfigureAwait(false);
        CommentLength = await reader.ReadUInt16Async().ConfigureAwait(false);
        Comment = await ReadCommentAsync(reader.BaseStream, CommentLength).ConfigureAwait(false);
    }

    // Like BinaryReader.ReadBytes in the synchronous reader, keep the bytes that are present when
    // the archive ends inside the declared comment instead of rejecting the archive.
    private static async ValueTask<byte[]> ReadCommentAsync(Stream stream, int length)
    {
        var comment = new byte[length];
        var total = 0;
        while (total < length)
        {
            var read = await stream.ReadAsync(comment, total, length - total).ConfigureAwait(false);
            if (read == 0)
            {
                Array.Resize(ref comment, total);
                break;
            }
            total += read;
        }
        return comment;
    }
}
