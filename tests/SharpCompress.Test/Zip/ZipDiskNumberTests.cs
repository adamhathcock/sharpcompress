using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Archives.Zip;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace SharpCompress.Test.Zip;

// The central directory names the disk that holds each local header. A single-volume archive
// only has disk 0; ZIP64 moves the number into the extra field when the 16-bit field is 0xFFFF.
public class ZipDiskNumberTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip64_Disk_Number_Is_Read_From_Extra_Field(bool async)
    {
        var entries = await ReadEntries(CreateZip(ushort.MaxValue, Zip64DiskExtra(0)), async);

        Assert.Equal("x", Encoding.ASCII.GetString(entries["a.txt"]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Entry_On_Missing_Disk_Throws_IncompleteArchiveException(
        bool async,
        bool zip64
    )
    {
        var zip = zip64
            ? CreateZip(ushort.MaxValue, Zip64DiskExtra(1))
            : CreateZip(1, Array.Empty<byte>());

        await Assert.ThrowsAsync<IncompleteArchiveException>(() => ReadEntries(zip, async));
    }

    private static byte[] Zip64DiskExtra(uint disk)
    {
        var extra = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x0001);
        BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(4), disk);
        return extra;
    }

    // One stored entry "a.txt" with the content "x".
    private static byte[] CreateZip(ushort diskNumberStart, byte[] centralExtra)
    {
        const uint crc = 0x8CDC1683;
        const ushort dosDate = 0x21; // 1980-01-01
        var name = Encoding.ASCII.GetBytes("a.txt");
        var local = new byte[30 + name.Length + 1];
        BinaryPrimitives.WriteUInt32LittleEndian(local, 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(12), dosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(14), crc);
        BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(18), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(local.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(local.AsSpan(26), (ushort)name.Length);
        name.CopyTo(local, 30);
        local[local.Length - 1] = (byte)'x';

        var central = new byte[46 + name.Length + centralExtra.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(central, 0x02014b50);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(6), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(14), dosDate);
        BinaryPrimitives.WriteUInt32LittleEndian(central.AsSpan(16), crc);
        BinaryPrimitives.WriteUInt32LittleEndian(central.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(central.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(28), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(30), (ushort)centralExtra.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(central.AsSpan(34), diskNumberStart);
        name.CopyTo(central, 46);
        centralExtra.CopyTo(central, 46 + name.Length);

        var end = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)central.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), (uint)local.Length);

        var zip = new byte[local.Length + central.Length + end.Length];
        local.CopyTo(zip, 0);
        central.CopyTo(zip, local.Length);
        end.CopyTo(zip, local.Length + central.Length);
        return zip;
    }

    private static async Task<Dictionary<string, byte[]>> ReadEntries(byte[] bytes, bool async)
    {
        var result = new Dictionary<string, byte[]>();
        if (async)
        {
            await using var archive = await ZipArchive.OpenAsyncArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            await foreach (var entry in archive.EntriesAsync)
            {
                using var output = new MemoryStream();
                using (var stream = await entry.OpenEntryStreamAsync())
                {
                    await stream.CopyToAsync(output);
                }
                result.Add(entry.Key!, output.ToArray());
            }
        }
        else
        {
            using var archive = ZipArchive.OpenArchive(
                new MemoryStream(bytes),
                ReaderOptions.ForExternalStream
            );
            foreach (var entry in archive.Entries)
            {
                using var output = new MemoryStream();
                using (var stream = entry.OpenEntryStream())
                {
                    stream.CopyTo(output);
                }
                result.Add(entry.Key!, output.ToArray());
            }
        }
        return result;
    }
}
