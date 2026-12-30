using System;

namespace SharpCompress.Common.Cab;

internal sealed record CabFileHeader(
    string Name,
    uint Size,
    uint Offset,
    CabFolder Folder,
    DateTime Modified,
    ushort Attributes,
    bool ContinuedFromPrevious,
    bool ContinuedToNext,
    int Index
)
{
    private const int NameIsUtf8 = 0x80;

    internal bool HasSameData(CabFileHeader other) =>
        Size != 0
        && Size == other.Size
        && Offset == other.Offset
        && ReferenceEquals(Folder, other.Folder);

    internal static string DecodeName(
        byte[] buffer,
        int length,
        ushort attributes,
        IArchiveEncoding encoding
    )
    {
        var type = (attributes & NameIsUtf8) != 0 ? EncodingType.UTF8 : EncodingType.Default;
        return encoding.Decode(buffer, 0, length, type).Replace('\\', '/');
    }
}
