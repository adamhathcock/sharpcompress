using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SharpCompress.Common;
using SharpCompress.Compressors.Lzx;
using Xunit;

namespace SharpCompress.Test.Cab;

/// <summary>
/// Streams that makecab rarely or never writes. They use uncompressed blocks only.
/// </summary>
public class LzxDecoderTests
{
    private const int FrameSize = 0x8000;

    [Theory]
    [InlineData("abc", "de")]
    [InlineData("abcd", "e")]
    [InlineData("a", "b", "c")]
    [InlineData("", "abc", "", "d")]
    public void Lzx_UncompressedBlocks_OddSizesArePadded(params string[] blocks)
    {
        var frame = new FrameWriter().Bits(0, 1);
        foreach (var block in blocks)
        {
            frame.Block(Encoding.ASCII.GetBytes(block));
        }
        var expected = string.Concat(blocks);
        Assert.Equal(expected, Encoding.ASCII.GetString(Decode((frame, expected.Length))));
    }

    [Fact]
    public void Lzx_UncompressedBlock_SpansFrames()
    {
        var data = CreateData(FrameSize + 1);
        var first = new FrameWriter()
            .Bits(0, 1)
            .BlockHeader(data.Length)
            .Bytes(data.Take(FrameSize));
        var second = new FrameWriter().Bytes(data.Skip(FrameSize)).Bytes([0]).Block([1, 2, 3]);

        Assert.Equal(data.Concat(new byte[] { 1, 2, 3 }), Decode((first, FrameSize), (second, 4)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lzx_UncompressedBlock_PaddingAtTheEndOfAFrame(bool isInSameFrame)
    {
        var data = CreateData(FrameSize);
        var first = new FrameWriter()
            .Bits(0, 1)
            .Block(data.Take(1).ToArray())
            .BlockHeader(FrameSize - 1)
            .Bytes(data.Skip(1));
        var second = new FrameWriter();
        (isInSameFrame ? first : second).Bytes([0]);
        second.Block([1, 2]);

        Assert.Equal(data.Concat(new byte[] { 1, 2 }), Decode((first, FrameSize), (second, 2)));
    }

    [Fact]
    public void Lzx_CallsAreTranslated()
    {
        const int size = 1000;
        var data = new byte[40];
        // Absolute targets: after the call, before it, and not in the file.
        WriteCall(data, 4, 100);
        WriteCall(data, 10, -3);
        WriteCall(data, 16, size);
        // The last 10 bytes are never translated.
        WriteCall(data, 30, 100);
        var frame = new FrameWriter().Bits(1, 1).Bits(0, 16).Bits(size, 16).Block(data);

        var expected = (byte[])data.Clone();
        WriteCall(expected, 4, 100 - 4);
        WriteCall(expected, 10, size - 3);
        Assert.Equal(expected, Decode((frame, data.Length)));
    }

    [Theory]
    [InlineData(14)]
    [InlineData(22)]
    public void Lzx_InvalidWindowSize_Throws(int windowBits) =>
        Assert.Throws<InvalidFormatException>(() => new LzxDecoder(windowBits));

    [Fact]
    public void Lzx_InvalidBlockType_Throws() =>
        Assert.Throws<InvalidFormatException>(() =>
            Decode((new FrameWriter().Bits(0, 1).Bits(4, 3).Bits(0, 8).Bits(1, 16), 1))
        );

    [Fact]
    public void Lzx_BlockLongerThanItsData_Throws() =>
        Assert.Throws<InvalidFormatException>(() =>
            Decode((new FrameWriter().Bits(0, 1).BlockHeader(3).Bytes([1, 2]), 3))
        );

    [Fact]
    public void Lzx_EmptyInput_Throws() =>
        Assert.Throws<InvalidFormatException>(() => Decode((new FrameWriter(), 1)));

    [Fact]
    public void Lzx_FrameAfterAShortOne_Throws() =>
        Assert.Throws<InvalidFormatException>(() =>
            Decode(
                (new FrameWriter().Bits(0, 1).Block([1, 2]), 2),
                (new FrameWriter().Block([3, 4]), 2)
            )
        );

    private static byte[] Decode(params (FrameWriter Frame, int Length)[] frames)
    {
        var decoder = new LzxDecoder(LzxDecoder.MinWindowBits);
        var output = new List<byte>();
        foreach (var (frame, length) in frames)
        {
            var buffer = new byte[length];
            var input = frame.ToArray();
            decoder.DecodeFrame(input, input.Length, buffer);
            output.AddRange(buffer);
        }
        return output.ToArray();
    }

    private static byte[] CreateData(int length) =>
        Enumerable.Range(0, length).Select(x => (byte)(x * 31 >> 3)).ToArray();

    private static void WriteCall(byte[] data, int position, int target)
    {
        data[position] = 0xE8;
        BitConverter.GetBytes(target).CopyTo(data, position + 1);
    }

    private sealed class FrameWriter
    {
        private readonly List<byte> _bytes = [];
        private int _word;
        private int _bitCount;

        internal FrameWriter Bits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                _word = (_word << 1) | ((value >> i) & 1);
                if (++_bitCount == 16)
                {
                    _bytes.Add((byte)_word);
                    _bytes.Add((byte)(_word >> 8));
                    _word = 0;
                    _bitCount = 0;
                }
            }
            return this;
        }

        internal FrameWriter Bytes(IEnumerable<byte> bytes)
        {
            Assert.Equal(0, _bitCount);
            _bytes.AddRange(bytes);
            return this;
        }

        internal FrameWriter BlockHeader(int size)
        {
            Bits(3, 3).Bits(size >> 8, 16).Bits(size & 0xFF, 8);
            // 1 to 16 bits of padding, then the three last distances
            Bits(0, 16 - _bitCount);
            return Bytes([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]);
        }

        internal FrameWriter Block(byte[] data) =>
            BlockHeader(data.Length).Bytes(data).Bytes(new byte[data.Length & 1]);

        internal byte[] ToArray() => _bytes.ToArray();
    }
}
