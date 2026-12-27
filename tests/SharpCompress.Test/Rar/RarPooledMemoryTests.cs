using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Reflection;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common.Rar;
using SharpCompress.Compressors.Rar.VM;
using Xunit;
using Rar5Input = SharpCompress.Compressors.Rar.UnpackV2017.BitInput;

namespace SharpCompress.Test.Rar;

public class RarPooledMemoryTests : TestBase
{
    [Theory]
    [InlineData("Rar.rar", false)]
    [InlineData("Rar5.rar", true)]
    public void Unwritten_Window_Starts_Cleared(string name, bool rar5)
    {
        using var archive = (RarArchive)
            RarArchive.OpenArchive(Path.Combine(TEST_ARCHIVES_PATH, name));
        var entry = archive.Entries.First(e => !e.IsDirectory);
        var size = rar5
            ? Math.Max(0x40000, (int)((RarEntry)entry).FileHeader.WindowSize)
            : 0x400000;
        Assert.InRange(entry.Size, 1, size - 1);
        FillRental(size);
        entry.WriteTo(Stream.Null);

        var unpack = (rar5 ? archive.UnpackV2017 : archive.UnpackV1).Value;
        var field = unpack
            .GetType()
            .GetField(rar5 ? "Window" : "window", BindingFlags.NonPublic | BindingFlags.Instance);
        var window = Assert.IsType<byte[]>(field!.GetValue(unpack));
        Assert.Equal(0, window[size - 1]);
    }

    [Fact]
    public void Vm_And_Input_Start_Cleared()
    {
        FillRental(BitInput.MAX_SIZE);
        FillRental(RarVM.VM_MEMSIZE + 4);
        using var vm = new RarVM();
        Assert.True(vm.InBuf.Take(BitInput.MAX_SIZE).All(b => b == 0));
        Assert.True(vm.Mem.Take(RarVM.VM_MEMSIZE + 4).All(b => b == 0));
    }

    [Fact]
    public void Rar5_Input_And_Lookahead_Start_Cleared()
    {
        const int size = Rar5Input.MAX_SIZE + 3;
        FillRental(size);
        using var input = new Rar5Input(true);
        Assert.True(input.InBuf.Take(size).All(b => b == 0));
    }

    private static void FillRental(int size)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        buffer.AsSpan().Fill(0xAA);
        ArrayPool<byte>.Shared.Return(buffer);
    }
}
