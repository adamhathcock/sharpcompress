using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace SharpCompress.Test.Cab;

/// <summary>
/// Builds small cabinets, also ones that makecab does not write.
/// </summary>
internal sealed class CabTestArchive
{
    internal const ushort ContinuedFromPrevious = 0xFFFD;
    internal const ushort ContinuedToNext = 0xFFFE;

    private readonly List<(ushort Method, byte[][] Blocks)> _folders = [];
    private readonly List<(
        byte[] Name,
        int Size,
        int Offset,
        ushort Folder,
        ushort Attributes
    )> _files = [];

    internal byte[] BlockReserve { get; set; } = [];

    internal bool WriteChecksums { get; set; } = true;

    /// <summary>
    /// Uncompressed size to write for all blocks instead of the real one.
    /// </summary>
    internal ushort? BlockSize { get; set; }

    internal bool HasNextCabinet { get; set; }

    internal CabTestArchive Stored(params string[] blocks) =>
        Folder(0, blocks.Select(Encoding.ASCII.GetBytes).ToArray());

    internal CabTestArchive MsZip(params string[] blocks) =>
        Folder(1, blocks.Select(Encoding.ASCII.GetBytes).ToArray());

    internal CabTestArchive Folder(ushort method, params byte[][] blocks)
    {
        _folders.Add((method, blocks));
        return this;
    }

    internal CabTestArchive File(
        string name,
        int size,
        int offset = 0,
        ushort folder = 0,
        ushort attributes = 0x20
    )
    {
        _files.Add((Encoding.UTF8.GetBytes(name), size, offset, folder, attributes));
        return this;
    }

    internal MemoryStream Build()
    {
        var hasReserve = BlockReserve.Length > 0;
        var next = HasNextCabinet ? "next.cab\0Disk 2\0" : "";
        var filesOffset = 36 + (hasReserve ? 4 : 0) + next.Length + _folders.Count * 8;
        var dataOffset = filesOffset + _files.Sum(x => 16 + x.Name.Length + 1);

        var data = new MemoryStream();
        var folderOffsets = new List<int>();
        foreach (var (method, blocks) in _folders)
        {
            folderOffsets.Add(dataOffset + (int)data.Length);
            foreach (var block in blocks)
            {
                WriteBlock(data, method == 1 ? Deflate(block) : block, block.Length);
            }
        }

        var output = new MemoryStream();
        var writer = new BinaryWriter(output);
        writer.Write(Encoding.ASCII.GetBytes("MSCF"));
        writer.Write(0);
        writer.Write(dataOffset + (int)data.Length);
        writer.Write(0);
        writer.Write(filesOffset);
        writer.Write(0);
        writer.Write((byte)3);
        writer.Write((byte)1);
        writer.Write((ushort)_folders.Count);
        writer.Write((ushort)_files.Count);
        writer.Write((ushort)((HasNextCabinet ? 2 : 0) | (hasReserve ? 4 : 0)));
        writer.Write(0);
        if (hasReserve)
        {
            writer.Write((ushort)0);
            writer.Write((byte)0);
            writer.Write((byte)BlockReserve.Length);
        }
        writer.Write(Encoding.ASCII.GetBytes(next));
        for (var i = 0; i < _folders.Count; i++)
        {
            writer.Write(folderOffsets[i]);
            writer.Write((ushort)_folders[i].Blocks.Length);
            writer.Write(_folders[i].Method);
        }
        foreach (var file in _files)
        {
            writer.Write(file.Size);
            writer.Write(file.Offset);
            writer.Write(file.Folder);
            writer.Write((ushort)0x5A21); // 2025-01-01
            writer.Write((ushort)0x6000); // 12:00
            writer.Write(file.Attributes);
            writer.Write(file.Name);
            writer.Write((byte)0);
        }
        data.WriteTo(output);
        output.Position = 0;
        return output;
    }

    private void WriteBlock(Stream data, byte[] packed, int length)
    {
        var sizes = BitConverter
            .GetBytes((ushort)packed.Length)
            .Concat(BitConverter.GetBytes(BlockSize ?? (ushort)length))
            .Concat(BlockReserve)
            .ToArray();
        var checksum = WriteChecksums ? Checksum(packed) ^ Checksum(sizes) : 0;
        var bytes = BitConverter.GetBytes(checksum).Concat(sizes).Concat(packed).ToArray();
        data.Write(bytes, 0, bytes.Length);
    }

    private static uint Checksum(byte[] data)
    {
        uint checksum = 0;
        var whole = data.Length / 4 * 4;
        for (var i = 0; i < whole; i += 4)
        {
            checksum ^= BitConverter.ToUInt32(data, i);
        }
        return data.Skip(whole).Aggregate(0u, (rest, x) => (rest << 8) | x) ^ checksum;
    }

    private static byte[] Deflate(byte[] block)
    {
        var output = new MemoryStream();
        output.WriteByte((byte)'C');
        output.WriteByte((byte)'K');
        using (var deflate = new DeflateStream(output, CompressionMode.Compress))
        {
            deflate.Write(block, 0, block.Length);
        }
        return output.ToArray();
    }
}
