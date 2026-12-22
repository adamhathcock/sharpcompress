using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.Performance;

internal static class ImageFixtures
{
    private const int Width = 2400;
    private const int Height = 3600;
    internal const int PageCount = 22;

    internal static async Task GenerateAsync(string directory, CancellationToken cancellationToken)
    {
        directory = Path.GetFullPath(directory);
        if (Directory.CreateDirectory(directory).EnumerateFileSystemInfos().Any())
        {
            throw new IOException($"Use an empty directory for image fixtures: {directory}");
        }

        var random = new Random(1984);
        var pixels = new int[Width * Height];
        var names = Enumerable.Range(1, PageCount).Select(i => $"{i:000}.jpg").ToArray();
        var source = Path.Combine(directory, "page.ppm");
        try
        {
            foreach (var name in names)
            {
                RenderPage(source, pixels, random);
                // libjpeg-turbo encodes the RGB raster and checks that it decodes.
                await RunAsync("cjpeg", ["-quality", "93", "-outfile", name, source]);
                await RunAsync("djpeg", ["-outfile", "decoded.ppm", name]);
                var size = new FileInfo(Path.Combine(directory, name)).Length;
                Console.WriteLine($"{name}: {size:N0} bytes");
                if (size is < 4_500_000 or > 5_500_000)
                {
                    throw new InvalidDataException($"Unexpected JPEG size: {name} ({size})");
                }
            }
        }
        finally
        {
            File.Delete(source);
            File.Delete(Path.Combine(directory, "decoded.ppm"));
        }

        // p7zip's Zstandard encoder is absent from the standard 7zz build.
        foreach (
            var method in new[]
            {
                "None",
                "Deflate",
                "BZip2",
                "LZMA",
                "PPMd",
                "Deflate64",
                "Xz",
                "ZStandard",
            }
        )
        {
            var codec = method switch
            {
                "None" => "Copy",
                "ZStandard" => "ZSTD",
                _ => method,
            };
            var tool = method == "ZStandard" ? "7z" : "7zz";
            var archive = $"local-{method}.cbz";
            await RunAsync(tool, ["a", "-tzip", $"-mm={codec}", archive, .. names], archive);
        }
        await RunAsync("rar", ["a", "-m0", "local-Rar.cbr", .. names], "local-Rar.cbr");

        async Task RunAsync(string tool, string[] arguments, string? optionalArchive = null)
        {
            var start = new ProcessStartInfo(tool) { WorkingDirectory = directory };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }
            try
            {
                using var process = Process.Start(start)!;
                await process.WaitForExitAsync(cancellationToken);
                if (process.ExitCode != 0)
                {
                    throw new InvalidOperationException($"{tool} exited with {process.ExitCode}.");
                }
            }
            catch (Win32Exception e) when (optionalArchive is not null && e.NativeErrorCode == 2)
            {
                Console.Error.WriteLine($"Skipping {optionalArchive}: {tool} unavailable.");
            }
        }
    }

    private static void RenderPage(string path, int[] pixels, Random random)
    {
        Array.Fill(pixels, 0xFFFFF0);
        ReadOnlySpan<int> colors = [0xFF6347, 0x008080, 0x4682B4, 0xDA70D6, 0xDAA520];
        for (var y = 100; y <= 2400; y += 1150)
        {
            var split = random.Next(850, 1550);
            foreach (var (left, right) in new[] { (80, split - 20), (split + 20, 2320) })
            {
                Fill(left, y, right - left, 1100, 0);
                Fill(
                    left + 18,
                    y + 18,
                    right - left - 36,
                    1064,
                    colors[random.Next(colors.Length)]
                );
                var moon = random.Next(left + 210, right - 210);
                for (var dy = -180; dy <= 180; dy++)
                {
                    var radius = (int)Math.Sqrt(180 * 180 - dy * dy);
                    Fill(moon - radius, y + 260 + dy, radius * 2, 1, 0xFFFACD);
                }
                for (var x = left + 18; x < right - 138; x += 120)
                {
                    var top = y + random.Next(350, 900);
                    Fill(x, top, 120, y + 1082 - top, 0x191970);
                    for (var row = top + 20; row < y + 1040; row += 60)
                    {
                        if (random.Next(10) < 6)
                        {
                            Fill(x + 24, row, 60, 30, 0xFFD700);
                        }
                    }
                }
            }
        }

        // Repeat the paper texture in the top margin so 7-Zip doesn't silently
        // switch nearly incompressible JPEGs to Store for LZMA and Zstandard.
        using var output = File.Create(path);
        output.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{Width} {Height}\n255\n"));
        var line = new byte[Width * 3];
        for (var y = 0; y < Height; y++)
        {
            var tileWidth = y < 96 ? 80 : Width;
            for (var x = 0; x < tileWidth; x++)
            {
                var color = pixels[y * Width + x];
                var grain = random.Next(-45, 46);
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = (color >> (16 - channel * 8)) & 255;
                    line[x * 3 + channel] = (byte)Math.Clamp(value + grain, 0, 255);
                }
            }
            for (var offset = tileWidth * 3; offset < line.Length; offset += tileWidth * 3)
            {
                Array.Copy(line, 0, line, offset, tileWidth * 3);
            }
            output.Write(line);
        }

        void Fill(int x, int y, int width, int height, int color)
        {
            for (var row = y; row < y + height; row++)
            {
                Array.Fill(pixels, color, row * Width + x, width);
            }
        }
    }
}
