using System.Diagnostics;
using System.Text.Json;
using ImgSmush;

namespace LithoSharp.Cards.Tests;

public sealed class CardTests
{
    [Test]
    public async Task JapaneseTitlesProduceDeterministicMatchingPngAndWebpPixels()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            byte[]? reference = null;
            foreach (var format in new[] { "png", "webp" })
            {
                var paths = Enumerable.Range(0, 3).Select(i => Path.Combine(directory.FullName, $"{i}.{format}")).ToArray();
                var cards = paths.Select((path, i) => new { path, title = i == 1 ? "田" : "日", site = "口" });
                var (exit, stderr) = await Render(format, cards);
                await Assert.That(stderr).IsEmpty();
                await Assert.That(exit).IsEqualTo(0);
                var first = File.ReadAllBytes(paths[0]);
                await Assert.That(first.AsSpan().SequenceEqual(File.ReadAllBytes(paths[2]))).IsTrue();
                var pixels = Decode(first, format);
                await Assert.That(Rgb(pixels, 113, 214)).IsEqualTo("FFFFFF");
                await Assert.That(Rgb(pixels, 113, 224)).IsEqualTo("141E30");
                await Assert.That(Rgb(pixels, 95, 527)).IsEqualTo("91E4D6");
                await Assert.That(Rgb(Decode(File.ReadAllBytes(paths[1]), format), 113, 224)).IsEqualTo("FFFFFF");
                if (reference is not null)
                    await Assert.That(reference.AsSpan().SequenceEqual(pixels)).IsTrue();
                reference = pixels;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static string Rgb(byte[] pixels, int x, int y) => Convert.ToHexString(pixels.AsSpan((y * 1200 + x) * 4, 3));

        static byte[] Decode(byte[] data, string format)
        {
            var pixels = format == "png" ? Smush.DecodePng(data, out var width, out var height) : Smush.DecodeWebp(data, out width, out height);
            if (width != 1200 || height != 630)
                throw new InvalidDataException($"Expected 1200x630, found {width}x{height}.");
            return pixels;
        }
    }

    [Test]
    public async Task MissingGlyphFailsWithoutWritingAnEmptyCard()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "image.png");
            var (exit, stderr) = await Render("png", new[] { new { path, title = "本", site = "口" } });
            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(stderr).Contains("U+672C");
            await Assert.That(File.Exists(path)).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<(int ExitCode, string Error)> Render(string format, object cards)
    {
        var font = Path.Combine(AppContext.BaseDirectory, "CardFixture.ttf");
        using var process = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "LithoSharp.Cards.dll") },
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true
        })!;
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { font, format, cards }));
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await error);
    }
}
