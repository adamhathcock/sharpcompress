using System;
using System.Buffers;

namespace SharpCompress.Compressors.Rar.VM;

internal class BitInput : IDisposable
{
    /// <summary> the max size of the input</summary>
    internal const int MAX_SIZE = 0x8000;

    public int inAddr;
    public int inBit;

    // TODO: rename var
    public int InAddr
    {
        get => inAddr;
        set => inAddr = value;
    }
    public int InBit
    {
        get => inBit;
        set => inBit = value;
    }

    private readonly byte[] _privateBuffer = ArrayPool<byte>.Shared.Rent(MAX_SIZE);
    private bool _disposed;

    internal BitInput() => InBuf = _privateBuffer;

    internal byte[] InBuf { get; }

    internal void InitBitInput()
    {
        inAddr = 0;
        inBit = 0;
    }

    internal void faddbits(uint bits) =>
        // TODO uint
        AddBits((int)bits);

    /// <summary>
    /// also named faddbits
    /// </summary>
    /// <param name="bits"></param>
    internal void AddBits(int bits)
    {
        bits += inBit;
        inAddr += (bits >> 3);
        inBit = bits & 7;
    }

    internal uint fgetbits() =>
        // TODO uint
        (uint)GetBits();

    internal uint getbits() =>
        // TODO uint
        (uint)GetBits();

    /// <summary>Peek at the next 16 bits without advancing the input.</summary>
    internal int GetBits()
    {
        var offset = inAddr;
        var bits = InBuf[offset] << 16;
        if (offset < MAX_SIZE - 2)
        {
            bits |= (InBuf[offset + 1] << 8) | InBuf[offset + 2];
        }
        else if (offset == MAX_SIZE - 2)
        {
            // Zero-fill missing lookahead without moving the rental into the 64 KiB pool bucket.
            bits |= InBuf[offset + 1] << 8;
        }
        return (bits >> (8 - inBit)) & 0xffff;
    }

    /// <summary> Indicates an Overfow</summary>
    /// <param name="IncPtr">how many bytes to inc
    /// </param>
    /// <returns> true if an Oververflow would occur
    /// </returns>
    internal bool Overflow(int IncPtr) => (inAddr + IncPtr >= MAX_SIZE);

    public virtual void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        ArrayPool<byte>.Shared.Return(_privateBuffer);
        _disposed = true;
    }
}
