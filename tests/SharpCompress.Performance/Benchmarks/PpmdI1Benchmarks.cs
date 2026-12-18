using System;
using System.IO;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using SharpCompress.Compressors.PPMd;

namespace SharpCompress.Performance.Benchmarks;

[MemoryDiagnoser]
public class PpmdI1Benchmarks
{
    [Params(1, 16)]
    public int DictionaryMiB { get; set; }

    private readonly byte[] data = new byte[32768];
    private readonly byte[] decoded = new byte[32769];
    private readonly byte[] compressed = new byte[65536];
    private byte[] header = null!;
    private int length;

    [GlobalSetup]
    public void Setup()
    {
        // Repeated substrings among new contexts exercise both model update paths.
        new Random(42).NextBytes(data);
        for (var i = 0; i < data.Length; i++)
        {
            data[i] &= 31;
        }
        header = Properties();
        length = Encode();
        if (Decode() != data.Length || !decoded.AsSpan(0, data.Length).SequenceEqual(data))
        {
            throw new InvalidDataException();
        }
        Console.WriteLine(Convert.ToHexString(SHA256.HashData(compressed.AsSpan(0, length))));
    }

    [Benchmark]
    public byte[] Properties() => new PpmdProperties(DictionaryMiB << 20, 6).Properties;

    [Benchmark]
    public int Encode()
    {
        using var output = new MemoryStream(compressed);
        using (var encoder = PpmdStream.Create(new PpmdProperties(header), output, true))
        {
            encoder.Write(data, 0, data.Length);
        }
        return (int)output.Position;
    }

    [Benchmark]
    public int Decode()
    {
        using var source = new MemoryStream(compressed, 0, length);
        using var decoder = PpmdStream.Create(new PpmdProperties(header), source, false);
        return decoder.ReadAtLeast(decoded, decoded.Length, throwOnEndOfStream: false);
    }
}
