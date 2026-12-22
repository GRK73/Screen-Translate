using System.Collections.Concurrent;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Live;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Core;

public enum TranslationSource { Glossary, Cache, Model }

/// <param name="IsComplete">False while the model is still writing the translation.</param>
/// <param name="FreeRight">Plain background to the right that a longer translation may use, in pixels.</param>
/// <param name="FreeLeft">The same on the left, for labels with no room on the right.</param>
/// <param name="FreeVertical">Plain background both above and below that a second line may use.</param>
public sealed record TranslatedBlock(
    string Original, string Korean, bool IsComplete, PixelRect Bounds, LetterPosition Letters, bool Centred,
    int FreeLeft, int FreeRight, int FreeVertical, Appearance Appearance, TranslationSource Source)
{
    /// <summary>
    /// Places the translation so that its letters are level with the original ones and start, or are centred,
    /// at the same position.
    /// </summary>
    public PlacedText Place(MeasureText measure, KoreanLetters letters)
    {
        double size = Appearance.FontSize, centre = (Letters.Left + Letters.Right) / 2, start = Letters.Left - letters.Indent * size;
        // The box around the original letters, and what may be added to it. Centred text grows equally to both sides.
        double width = Centred ? 2 * Math.Min(centre - Bounds.X, Bounds.Right - centre) : Bounds.Right - start;
        int free = Centred ? 2 * Math.Min(FreeLeft, FreeRight) : FreeLeft + FreeRight;
        var fit = TextFitter.Fit(Korean, width, Bounds.Height, width + free, Bounds.Height + 2 * FreeVertical, size, measure);

        double textX = Centred ? centre - fit.Width / 2 : start - Math.Max(0, fit.Width - width - FreeRight);
        double textY = Letters.Middle - measure(Korean, fit.FontSize, fit.Width).Height / 2 - letters.Drop * fit.FontSize;
        double x = Math.Min(Bounds.X, textX);
        return new PlacedText(x, Bounds.Y - (fit.Height - Bounds.Height) / 2, Math.Max(Bounds.Right, textX + fit.Width) - x, fit.Height,
            textX, textY, fit.Width, fit.FontSize);
    }
}

/// <summary>The background that hides the original and the text on it, relative to the captured image.</summary>
public readonly record struct PlacedText(
    double X, double Y, double Width, double Height, double TextX, double TextY, double TextWidth, double FontSize);

/// <summary>Where a font draws Korean letters, as a share of the font size.</summary>
/// <param name="Drop">Distance of the middle of the letters below the middle of their line.</param>
/// <param name="Indent">Distance of a letter from the start of its line.</param>
public readonly record struct KoreanLetters(double Drop, double Indent);

/// <summary>A block to take away, to show, or to show in place of another. Called on a worker thread.</summary>
public delegate void BlockChange(TranslatedBlock? old, TranslatedBlock? now);

/// <summary>What the first pass over the whole screen took.</summary>
public sealed record TranslationStats(
    TimeSpan Detect, TimeSpan Recognize, TimeSpan FirstShown, TimeSpan Total,
    int FromGlossary, int FromCache, int FromModel, TimeSpan ModelTime);

/// <summary>Screen image in, Korean blocks out: reads, groups, looks up, translates.</summary>
public sealed class ScreenTranslator(OcrEngine ocr, Glossary glossary, ITranslator translator)
{
    // Text to Korean for everything the model has done; an empty string means it had no answer.
    private readonly ConcurrentDictionary<string, string> _cache = new();

    /// <summary>Starts translating a screen that keeps changing.</summary>
    /// <param name="focus">Blocks closest to this point (normally the mouse) are translated first.</param>
    /// <param name="displayScale">Windows display scaling, 1.5 for 150 %.</param>
    public LiveTranslation Start(int width, int height, double displayScale, Func<(double X, double Y)> focus,
        BlockChange onChange, CancellationToken cancellation) =>
        new(ocr, glossary, translator, _cache, width, height, displayScale, focus, onChange, cancellation);

    /// <summary>Translates a single picture.</summary>
    public async Task<TranslationStats> TranslateAsync(ScreenImage image, Action<TranslatedBlock> onBlock, CancellationToken cancellation = default)
    {
        var live = Start(image.Width, image.Height, 1, () => (0, 0), (_, now) => { if (now is { IsComplete: true }) onBlock(now); }, cancellation);
        image.Pixels.CopyTo(live.Frame.Pixels, 0);
        live.Update([new PixelRect(0, 0, image.Width, image.Height)]);
        return await live.FirstPass;
    }
}
