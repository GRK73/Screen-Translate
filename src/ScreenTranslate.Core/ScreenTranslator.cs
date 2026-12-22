using System.Collections.Concurrent;
using System.Diagnostics;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Core;

public enum TranslationSource { Glossary, Cache, Model }

/// <param name="MaxWidth">Width the translation may use before it would touch neighbouring text.</param>
public sealed record TranslatedBlock(
    string Original, string Korean, PixelRect Bounds, int LineCount, double MaxWidth, bool Centred,
    Appearance Appearance, TranslationSource Source);

public sealed record TranslationStats(
    TimeSpan Detect, TimeSpan Recognize, TimeSpan FirstShown, TimeSpan Total,
    int FromGlossary, int FromCache, int FromModel, TimeSpan ModelTime);

/// <summary>Screen image in, Korean blocks out: reads, groups, looks up, translates.</summary>
public sealed class ScreenTranslator(OcrEngine ocr, Glossary glossary, ITranslator translator)
{
    private readonly ConcurrentDictionary<string, string> _cache = new();

    /// <param name="focus">Blocks closest to this point (normally the mouse) are translated first.</param>
    /// <param name="onBlock">Called for every finished block, on a worker thread.</param>
    public async Task<TranslationStats> TranslateAsync(ScreenImage image, (double X, double Y) focus,
        Action<TranslatedBlock> onBlock, CancellationToken cancellation = default)
    {
        var clock = Stopwatch.StartNew();
        var read = await Task.Run(() => ocr.Read(image, cancellation), cancellation);
        var blocks = BlockBuilder.Build(read.Lines)
            .OrderBy(b => DistanceTo(b.Bounds, focus)).ToList();

        TimeSpan? first = null;
        int fromGlossary = 0, fromCache = 0;
        var waiting = new List<(string Text, List<TextBlock> Blocks)>();
        foreach (var block in blocks)
        {
            if (glossary.Find(block.Text) is { } fixedText)
            {
                fromGlossary++;
                Emit(block, fixedText, TranslationSource.Glossary);
            }
            else if (_cache.TryGetValue(block.Text, out var known))
            {
                fromCache++;
                Emit(block, known, TranslationSource.Cache);
            }
            else if (waiting.FirstOrDefault(w => w.Text == block.Text) is { Blocks: { } same }) same.Add(block);
            else waiting.Add((block.Text, [block]));
        }

        var modelClock = Stopwatch.StartNew();
        if (waiting.Count > 0)
        {
            await Task.Run(() => translator.TranslateAsync(waiting.ConvertAll(w => w.Text), (index, korean) =>
            {
                var (text, targets) = waiting[index];
                if (korean.Length == 0) return;
                _cache[text] = korean;
                foreach (var block in targets) Emit(block, korean, TranslationSource.Model);
            }, cancellation), cancellation);
        }

        return new TranslationStats(read.DetectTime, read.RecognizeTime, first ?? clock.Elapsed, clock.Elapsed,
            fromGlossary, fromCache, waiting.Count, modelClock.Elapsed);

        void Emit(TextBlock block, string korean, TranslationSource source)
        {
            // Names and codes often come back unchanged; covering them would only blur the screen.
            if (string.Equals(korean, block.Text, StringComparison.OrdinalIgnoreCase)) return;
            var appearance = Appearance.Sample(image, block);
            onBlock(new TranslatedBlock(block.Text, korean, block.Bounds, block.Lines.Count,
                FreeWidth(image, block, appearance.Background), IsCentred(block), appearance, source));
            first ??= clock.Elapsed;
        }
    }

    private static double DistanceTo(PixelRect r, (double X, double Y) p)
    {
        double dx = Math.Max(0, Math.Max(r.X - p.X, p.X - r.Right)), dy = Math.Max(0, Math.Max(r.Y - p.Y, p.Y - r.Bottom));
        return dx * dx + dy * dy;
    }

    /// <summary>
    /// The box may grow to the right over plain background only, so it stops at other text and at the edge of
    /// the button, bubble or panel it sits on.
    /// </summary>
    internal static double FreeWidth(ScreenImage image, TextBlock block, Rgb background)
    {
        var b = block.Bounds;
        int margin = (int)(block.LineHeight * 0.35);
        int limit = Math.Min(image.Width, b.X + (int)Math.Max(b.Width * 1.6, b.Width + block.LineHeight * 3) + margin);
        int x = b.Right;
        while (x < limit && IsPlain(x)) x++;
        return Math.Max(b.Width, x - margin - b.X);

        bool IsPlain(int column)
        {
            for (int y = b.Y; y < b.Bottom; y++)
            {
                int p = (y * image.Width + column) * 4;
                if (Math.Abs(image.Pixels[p] - background.B) > 12 || Math.Abs(image.Pixels[p + 1] - background.G) > 12
                    || Math.Abs(image.Pixels[p + 2] - background.R) > 12) return false;
            }
            return true;
        }
    }

    private static bool IsCentred(TextBlock block)
    {
        if (block.Lines.Count < 2) return false;
        double height = block.LineHeight;
        return block.Lines.All(l => Math.Abs(l.Bounds.CenterX - block.Bounds.CenterX) < height * 0.5)
               && block.Lines.Any(l => l.Bounds.X - block.Bounds.X > height);
    }
}
