using System;
using System.Collections.Generic;
using System.IO;
using SharpCompress.Common;

namespace SharpCompress.Compressors.Xz.Filters;

public abstract partial class BlockFilter : ReadOnlyStream
{
    private const ulong MaxBlockHeaderSize = 1024;

    private Stream? _ownedStream;

    internal void SetOwnedStream(Stream stream)
    {
        _ownedStream?.Dispose();
        BaseStream = _ownedStream = stream;
    }

    internal int ReadBase(byte[] buffer, int offset, int count) =>
        BaseStream.Read(buffer, offset, count);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var stream = _ownedStream;
            _ownedStream = null;
            stream?.Dispose();
        }
        base.Dispose(disposing);
    }

    private enum FilterTypes : ulong
    {
        Delta = 0x03,
        ArchX86Filter = 0x04,
        ArchPowerPcFilter = 0x05,
        ArchIa64Filter = 0x06,
        ArchArmFilter = 0x07,
        ArchArmThumbFilter = 0x08,
        ArchSparcFilter = 0x09,
        ArchArm64Filter = 0x0A,
        ArchRiscVFilter = 0x0B,
        Lzma2 = 0x21,
    }

    private static readonly Dictionary<FilterTypes, Func<BlockFilter>> FILTER_MAP = new()
    {
        { FilterTypes.Delta, () => new DeltaFilter() },
        { FilterTypes.ArchX86Filter, () => new X86Filter() },
        { FilterTypes.ArchPowerPcFilter, () => new PowerPCFilter() },
        { FilterTypes.ArchIa64Filter, () => new IA64Filter() },
        { FilterTypes.ArchArmFilter, () => new ArmFilter() },
        { FilterTypes.ArchArmThumbFilter, () => new ArmThumbFilter() },
        { FilterTypes.ArchSparcFilter, () => new SparcFilter() },
        { FilterTypes.ArchArm64Filter, () => new Arm64Filter() },
        { FilterTypes.ArchRiscVFilter, () => new RiscVFilter() },
        { FilterTypes.Lzma2, () => new Lzma2Filter() },
    };

    public abstract bool AllowAsLast { get; }
    public abstract bool AllowAsNonLast { get; }
    public abstract bool ChangesDataSize { get; }

    public abstract void Init(byte[] properties);
    public abstract void ValidateFilter();

    public static BlockFilter Read(BinaryReader reader)
    {
        var filterType = (FilterTypes)reader.ReadXZInteger();
        if (!FILTER_MAP.TryGetValue(filterType, out var createFilter))
        {
            // Same exception as for other unsupported compression methods (ZIP, 7z coders).
            throw new NotSupportedException($"XZ filter 0x{(ulong)filterType:X2} is not supported");
        }

        var filter = createFilter();

        var sizeOfProperties = reader.ReadXZInteger();
        // Filter Properties live inside the Block Header, which is at most 1024 bytes long.
        // Check the size before BinaryReader.ReadBytes allocates an array of that length.
        if (sizeOfProperties > MaxBlockHeaderSize)
        {
            throw new InvalidFormatException("Block filter information too large");
        }

        var properties = reader.ReadBytesExact((int)sizeOfProperties);
        filter.Init(properties);
        return filter;
    }

    public abstract void SetBaseStream(Stream stream);
}
