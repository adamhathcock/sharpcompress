using System;
using System.Collections;
using System.IO;
using BenchmarkDotNet.Attributes;
using SharpCompress.Compressors;
using SharpCompress.Compressors.Deflate64;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class Deflate64BlockBenchmarks
{
    [Params("Stored", "Fixed", "1", "8", "64", "256")]
    public string Blocks { get; set; } = null!;

    private readonly byte[] output = new byte[32768];
    private byte[] input = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Literal-only streams keep the decoded data and symbol count constant.
        var bits = new BitArray(output.Length * 8 + 64);
        var position = 0;
        void Write(int value, int count)
        {
            for (var i = 0; i < count; i++)
            {
                bits[position++] = ((value >> i) & 1) != 0;
            }
        }

        if (Blocks == "Stored")
        {
            Write(1, 8);
            Write(output.Length, 16);
            Write(~output.Length, 16);
            position += output.Length * 8;
        }
        else if (Blocks == "Fixed")
        {
            Write(3, 3);
            for (var i = 0; i < output.Length; i++)
            {
                Write(0x0c, 8); // reversed fixed code for zero
            }
            Write(0, 7);
        }
        else
        {
            var count = int.Parse(Blocks);
            for (var block = 1; block <= count; block++)
            {
                Write(block == count ? 5 : 4, 3);
                Write(0, 10); // 257 literals, one distance
                Write(14, 4); // 18 code lengths, only symbols 18 and 1 used
                Write(1 << 6, 9);
                position += 14 * 3;
                Write(1, 3);
                Write(0, 1); // literal zero has length one
                Write(1 | (127 << 1), 8); // skip 138 + 117 unused symbols
                Write(1 | (106 << 1), 8);
                Write(0, 2); // end and distance both have length one
                position += output.Length / count;
                Write(1, 1);
            }
        }
        bits.Length = position;
        input = new byte[(position + 7) / 8];
        bits.CopyTo(input, 0);
        Array.Fill(output, (byte)255);
        if (Decode() != output.Length || output.AsSpan().ContainsAnyExcept((byte)0))
        {
            throw new InvalidDataException();
        }
    }

    [Benchmark]
    public int Decode()
    {
        using var decoder = new Deflate64Stream(
            new MemoryStream(input),
            CompressionMode.Decompress
        );
        var total = 0;
        int read;
        while ((read = decoder.Read(output, 0, output.Length)) != 0)
        {
            total += read;
        }
        return total;
    }
}
