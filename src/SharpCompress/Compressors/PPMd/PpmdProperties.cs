using System;
using System.Buffers.Binary;
using SharpCompress.Common;
using SharpCompress.Compressors.PPMd.I1;

namespace SharpCompress.Compressors.PPMd;

public class PpmdProperties
{
    private int _allocatorSize;
    private Allocator? _encoderAllocator;
    internal DecoderArenaCache? DecoderCache { get; set; }

    public PpmdProperties()
        : this(16 << 20, 6) { }

    public PpmdProperties(int allocatorSize, int modelOrder)
        : this(allocatorSize, modelOrder, ModelRestorationMethod.Restart) { }

    internal PpmdProperties(
        int allocatorSize,
        int modelOrder,
        ModelRestorationMethod modelRestorationMethod
    )
    {
        AllocatorSize = allocatorSize;
        ModelOrder = modelOrder;
        RestorationMethod = modelRestorationMethod;
    }

    public int ModelOrder { get; }
    public PpmdVersion Version { get; } = PpmdVersion.I1;
    internal ModelRestorationMethod RestorationMethod { get; }

    public PpmdProperties(byte[] properties)
        : this(properties.AsSpan()) { }

    public PpmdProperties(ReadOnlySpan<byte> properties)
    {
        if (properties.Length == 2)
        {
            var props = BinaryPrimitives.ReadUInt16LittleEndian(properties);
            AllocatorSize = (((props >> 4) & 0xff) + 1) << 20;
            ModelOrder = (props & 0x0f) + 1;
            RestorationMethod = (ModelRestorationMethod)(props >> 12);
        }
        else if (properties.Length >= 5)
        {
            // 7-Zip ignores the bytes after the memory size. py7zr writes two of them.
            Version = PpmdVersion.H7Z;
            AllocatorSize = BinaryPrimitives.ReadInt32LittleEndian(properties.Slice(1));
            ModelOrder = properties[0];
            // 7-Zip's PPMd7 limits (PPMD7_MIN_ORDER, PPMD7_MAX_ORDER, PPMD7_MIN_MEM_SIZE). A smaller
            // model does not fit the initial contexts. DictionarySizeLimits.Ppmd bounds larger ones.
            if (ModelOrder < 2 || ModelOrder > 64 || (uint)AllocatorSize < (1 << 11))
            {
                throw new InvalidFormatException(
                    $"Invalid 7z PPMd properties: order {ModelOrder}, memory {(uint)AllocatorSize}."
                );
            }
        }
    }

    // 7z stores the order and the memory size in 5 bytes. The 2 byte form is the ZIP encoding
    // (PPMd var. I) and must not select another variant inside a 7z folder.
    internal static PpmdProperties FromSevenZip(byte[]? properties) =>
        properties is { Length: >= 5 }
            ? new PpmdProperties(properties)
            : throw new InvalidFormatException("7z PPMd properties must be at least 5 bytes.");

    public int AllocatorSize
    {
        get => _allocatorSize;
        set
        {
            if (Version == PpmdVersion.I1)
            {
                DictionarySizeLimits.Validate(value, DictionarySizeLimits.Ppmd, "PPMd");
                if (value != _allocatorSize)
                {
                    _encoderAllocator = null;
                }
            }
            _allocatorSize = value;
        }
    }

    // ZipWriter reuses its settings across sequential entries. Decoders instead
    // own their arenas so sharing settings cannot alias two live models.
    internal Allocator GetEncoderAllocator()
    {
        var allocator = _encoderAllocator ??= new Allocator();
        allocator.Start(AllocatorSize);
        return allocator;
    }

    public byte[] Properties
    {
        get
        {
            var bytes = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(
                bytes,
                (ushort)(
                    (ModelOrder - 1)
                    + (((AllocatorSize >> 20) - 1) << 4)
                    + ((ushort)RestorationMethod << 12)
                )
            );
            return bytes;
        }
    }
}
