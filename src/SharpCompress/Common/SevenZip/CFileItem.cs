using System;

namespace SharpCompress.Common.SevenZip;

internal struct CFileItem
{
    private string? _name;
    private bool _emptyStream;

    public long Size { readonly get; internal set; }
    internal long OffsetInFolder { readonly get; set; }
    public uint? Attrib { readonly get; internal set; }
    public uint? ExtendedAttrib { readonly get; internal set; }
    public uint? Crc { readonly get; internal set; }
    public string Name
    {
        readonly get => _name ?? string.Empty;
        internal set => _name = value;
    }

    public bool HasStream
    {
        readonly get => !_emptyStream;
        internal set => _emptyStream = !value;
    }
    public bool IsDir { readonly get; internal set; }

    public DateTime? CTime { readonly get; internal set; }
    public DateTime? ATime { readonly get; internal set; }
    public DateTime? MTime { readonly get; internal set; }

    public long? StartPos { readonly get; internal set; }
    public bool IsAnti { readonly get; internal set; }
}
