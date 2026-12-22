using System.Diagnostics;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;
using SkiaSharp;
using Xunit.Abstractions;

namespace ScreenTranslate.Tests;

/// <summary>
/// Checks the alignment of everything on assets/bubbles.png. Each row of bubbles.tsv is a block: its alignment,
/// then x, y, right, bottom and text of each line.
/// </summary>
public class BubbleTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 3)]   // the detected box may be higher than the line
    [InlineData(1.5, 0)]
    [InlineData(1.5, 3)]
    [InlineData(2, 0)]
    [InlineData(2, 3)]
    public void OnlyLabelsAndHeadingsAreCentred(double scale, int higher)
    {
        var image = Load(scale);
        var blocks = Blocks(scale, higher);
        var wrong = blocks.Where(b => IsCentred(image, b.Block) != b.Centred).Select(b => $"{b.Block.Text}: should {(b.Centred ? "" : "not ")}be centred").ToList();
        output.WriteLine($"{scale:P0} +{higher}: {blocks.Count - wrong.Count} of {blocks.Count} right, {MicrosecondsPerScreen(image, blocks):F0} µs for all of them");
        wrong.ForEach(output.WriteLine);
        Assert.Empty(wrong);
    }

    internal static bool IsCentred(ScreenImage image, TextBlock block) =>
        Surroundings.IsCentred(image, block, Appearance.Sample(image, block).Background);

    private static double MicrosecondsPerScreen(ScreenImage image, List<(bool, TextBlock Block)> blocks)
    {
        var inputs = blocks.ConvertAll(b => (b.Block, Appearance.Sample(image, b.Block).Background));
        var times = new List<double>();
        for (int i = 0; i < 400; i++)
        {
            long start = Stopwatch.GetTimestamp();
            foreach (var (block, background) in inputs) Surroundings.IsCentred(image, block, background);
            times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }
        return times.Order().ElementAt(times.Count / 2);
    }

    internal static ScreenImage Load(double scale)
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "assets", "bubbles.png"));
        using var scaled = bitmap.Resize(new SKImageInfo((int)(bitmap.Width * scale), (int)(bitmap.Height * scale), SKColorType.Bgra8888), new SKSamplingOptions(SKCubicResampler.Mitchell));
        return new ScreenImage(scaled.Width, scaled.Height, scaled.Bytes);
    }

    internal static List<(bool Centred, TextBlock Block)> Blocks(double scale, int higher = 0) =>
        [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "assets", "bubbles.tsv")).Select(row =>
        {
            var fields = row.Split('\t');
            var lines = fields.Skip(1).Select(field =>
            {
                var parts = field.Split(' ', 5);
                var edges = parts.Take(4).Select(p => (int)(int.Parse(p) * scale)).ToArray();
                return new TextLine(parts[4], 1, PixelRect.FromEdges(edges[0], edges[1] - (int)(higher * scale), edges[2], edges[3] + (int)(higher * scale)), Scripts.Dominant(parts[4]));
            }).ToList();
            string text = string.Join(' ', lines.Select(l => l.Text));
            return (fields[0] == "centred", new TextBlock(text, lines, lines.Select(l => l.Bounds).Aggregate((a, b) => a.Union(b)), Scripts.Dominant(text)));
        })];
}
