using System.Collections.Concurrent;
using System.Diagnostics;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Core;

public enum TranslationSource { Glossary, Cache, Model }

/// <param name="FreeRight">Plain background to the right that a longer translation may use, in pixels.</param>
/// <param name="FreeLeft">The same on the left, for labels with no room on the right.</param>
/// <param name="FreeVertical">Plain background both above and below that a second line may use.</param>
public sealed record TranslatedBlock(
    string Original, string Korean, PixelRect Bounds, bool Centred,
    int FreeLeft, int FreeRight, int FreeVertical, Appearance Appearance, TranslationSource Source)
{
    /// <summary>Position, size and font size for the translation, relative to the captured image.</summary>
    public (double X, double Y, FittedText Text) Fit(MeasureText measure)
    {
        var fit = TextFitter.Fit(Korean, Bounds.Width, Bounds.Height,
            Bounds.Width + FreeLeft + FreeRight, Bounds.Height + 2 * FreeVertical, Appearance.FontSize, measure);
        double left = Math.Max(0, fit.Width - Bounds.Width - FreeRight);
        return (Bounds.X - left, Bounds.Y - (fit.Height - Bounds.Height) / 2, fit);
    }
}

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
            onBlock(new TranslatedBlock(block.Text, korean, block.Bounds, IsCentred(block),
                FreeSpace(image, block, appearance.Background, -1), FreeSpace(image, block, appearance.Background, 1),
                FreeVertical(image, block, appearance.Background), appearance, source));
            first ??= clock.Elapsed;
        }
    }

    private static double DistanceTo(PixelRect r, (double X, double Y) p)
    {
        double dx = Math.Max(0, Math.Max(r.X - p.X, p.X - r.Right)), dy = Math.Max(0, Math.Max(r.Y - p.Y, p.Y - r.Bottom));
        return dx * dx + dy * dy;
    }

    /// <summary>
    /// Counts the plain background columns next to a block, so a longer translation stops at other text and at the
    /// edge of the button, bubble or panel it sits on.
    /// </summary>
    internal static int FreeSpace(ScreenImage image, TextBlock block, Rgb background, int direction)
    {
        var b = block.Bounds;
        double height = block.LineHeight;
        int margin = (int)(height * 0.3);
        // To the left only button padding is worth using; growing further would break the alignment of a column.
        int limit = margin + (int)(direction < 0 ? height * 0.8 : Math.Max(b.Width * 0.6, height * 3));
        int free = 0;
        while (free < limit)
        {
            int column = direction < 0 ? b.X - 1 - free : b.Right + free;
            if (column < 0 || column >= image.Width || !IsPlain(column)) break;
            free++;
        }
        return Math.Max(0, free - margin);

        bool IsPlain(int column)
        {
            for (int y = b.Y; y < b.Bottom; y++)
                if (!IsBackground(image, column, y, background)) return false;
            return true;
        }
    }

    internal static int FreeVertical(ScreenImage image, TextBlock block, Rgb background)
    {
        var b = block.Bounds;
        int limit = (int)(block.LineHeight * 1.6);
        // Leave half of the gap to the block on the other side, which may grow as well.
        return Math.Min(Count(b.Y - 1, -1), Count(b.Bottom, 1)) / 2;

        int Count(int row, int step)
        {
            int free = 0;
            while (free < limit && row >= 0 && row < image.Height && IsPlain(row)) (free, row) = (free + 1, row + step);
            return free;
        }

        bool IsPlain(int row)
        {
            for (int x = b.X; x < b.Right; x++)
                if (!IsBackground(image, x, row, background)) return false;
            return true;
        }
    }

    private static bool IsBackground(ScreenImage image, int x, int y, Rgb background)
    {
        int p = (y * image.Width + x) * 4;
        return Math.Abs(image.Pixels[p] - background.B) <= 12 && Math.Abs(image.Pixels[p + 1] - background.G) <= 12
            && Math.Abs(image.Pixels[p + 2] - background.R) <= 12;
    }

    private static bool IsCentred(TextBlock block)
    {
        if (block.Lines.Count < 2) return false;
        double height = block.LineHeight;
        return block.Lines.All(l => Math.Abs(l.Bounds.CenterX - block.Bounds.CenterX) < height * 0.5)
               && block.Lines.Any(l => l.Bounds.X - block.Bounds.X > height);
    }
}
