using System;
using System.IO;
using System.Text;
using SharpCompress.Common;
using SharpCompress.Compressors.Xz;
using SharpCompress.IO;
using SharpCompress.Readers;
using SharpCompress.Test.Mocks;
using SharpCompress.Writers;
using SharpCompress.Writers.Zip;
using Xunit;

namespace SharpCompress.Test.Zip;

public class ZipDataDescriptorStreamTests
{
    [Theory]
    [InlineData(false, 4, 1)]
    [InlineData(false, 4, 64)]
    [InlineData(true, 4, 1)]
    [InlineData(true, 4, 64)]
    [InlineData(true, 16, 1)]
    [InlineData(true, 16, 64)]
    public void Stored_Entry_Rejects_False_Empty_Descriptor(
        bool zip64,
        int nonzeroOffset,
        int bufferSize
    )
    {
        // The prefix has either a nonzero CRC or a nonzero ZIP64 uncompressed size.
        var payload = new byte[24];
        var marker = new byte[] { 0x50, 0x4b, 0x07, 0x08 };
        marker.CopyTo(payload, 0);
        payload[nonzeroOffset] = 1;

        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input, Encoding.UTF8, leaveOpen: true);
        writer.Write(payload);
        writer.Write(marker);
        writer.Write(Crc32.Compute(payload));
        if (zip64)
        {
            writer.Write(payload.LongLength);
            writer.Write(payload.LongLength);
        }
        else
        {
            writer.Write(payload.Length);
            writer.Write(payload.Length);
        }
        input.Position = 0;

        using var stream = new DataDescriptorStream(input, zip64);
        Assert.Equal(payload, ReadEntry(stream, bufferSize));
        Assert.Equal(payload.LongLength, input.Position);
    }

    private static byte[] WriteStoredStreamingZip(params (string Name, byte[] Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var forwardOnly = new ForwardOnlyStream(output))
        using (
            var writer = WriterFactory.OpenWriter(
                forwardOnly,
                ArchiveType.Zip,
                new ZipWriterOptions(CompressionType.None) { LeaveStreamOpen = true }
            )
        )
        {
            foreach (var (name, content) in entries)
            {
                using var source = new MemoryStream(content);
                writer.Write(name, source, new DateTime(2024, 5, 15, 10, 30, 0));
            }
        }
        return output.ToArray();
    }

    private static byte[] ReadEntry(Stream entryStream, int bufferSize)
    {
        using var extracted = new MemoryStream();
        var buffer = new byte[bufferSize];
        int read;
        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            extracted.Write(buffer, 0, read);
        }
        return extracted.ToArray();
    }

    [Theory]
    [InlineData("HELP", 81920)]
    [InlineData("HELP", 1)]
    [InlineData("A PKZIP file", 1)]
    [InlineData("A PKZIP file", 3)]
    [InlineData("PPPPPPPP", 81920)]
    [InlineData("PPPPPPPP", 2)]
    public void Zip_Stored_DataDescriptor_Reads_Whole_Entry(string text, int bufferSize)
    {
        var first = Encoding.ASCII.GetBytes(text);
        var second = Encoding.ASCII.GetBytes("second entry");
        var zip = WriteStoredStreamingZip(("first.txt", first), ("second.txt", second));

        using var input = new ForwardOnlyStream(new MemoryStream(zip));
        using var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream);

        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("first.txt", reader.Entry.Key);
        using (var entryStream = reader.OpenEntryStream())
        {
            Assert.Equal(first, ReadEntry(entryStream, bufferSize));
        }

        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("second.txt", reader.Entry.Key);
        using (var entryStream = reader.OpenEntryStream())
        {
            Assert.Equal(second, ReadEntry(entryStream, bufferSize));
        }

        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData(65536)]
    [InlineData(4096)]
    [InlineData(1)]
    public void Zip_Stored_DataDescriptor_Reads_Entry_Of_Marker_Bytes(int bufferSize)
    {
        var content = new byte[70000];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)'P';
        }
        // Bytes that start like a descriptor but are not one.
        content[100] = (byte)'K';
        content[101] = 0x07;
        content[102] = 0x08;
        var zip = WriteStoredStreamingZip(("first.bin", content));

        using var input = new ForwardOnlyStream(new MemoryStream(zip));
        using var reader = ReaderFactory.OpenReader(input, ReaderOptions.ForExternalStream);

        Assert.True(reader.MoveToNextEntry());
        using (var entryStream = reader.OpenEntryStream())
        {
            Assert.Equal(content, ReadEntry(entryStream, bufferSize));
        }
        Assert.False(reader.MoveToNextEntry());
    }
}
