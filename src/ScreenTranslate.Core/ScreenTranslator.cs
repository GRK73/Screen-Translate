using System.Collections.Concurrent;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Live;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Core;

public enum TranslationSource { Glossary, Cache, Model }

/// <param name="IsComplete">False while the model is still writing the translation.</param>
/// <param name="Centre">Vertical position of the middle of the original letters, which is not the middle of the bounds.</param>
/// <param name="FreeRight">Plain background to the right that a longer translation may use, in pixels.</param>
/// <param name="FreeLeft">The same on the left, for labels with no room on the right.</param>
/// <param name="FreeVertical">Plain background both above and below that a second line may use.</param>
public sealed record TranslatedBlock(
    string Original, string Korean, bool IsComplete, PixelRect Bounds, double Centre, bool Centred,
    int FreeLeft, int FreeRight, int FreeVertical, Appearance Appearance, TranslationSource Source)
{
    /// <summary>
    /// Position, size and font size for the translation, relative to the captured image. TextY is where its first
    /// line begins so that its letters are level with the original ones.
    /// </summary>
    /// <param name="drop">How far the middle of Korean letters lies below the middle of their line, as a share of the font size.</param>
    public (double X, double Y, double TextY, FittedText Text) Fit(MeasureText measure, double drop)
    {
        // Centred text grows equally to both sides.
        int free = Centred ? 2 * Math.Min(FreeLeft, FreeRight) : FreeLeft + FreeRight;
        var fit = TextFitter.Fit(Korean, Bounds.Width, Bounds.Height,
            Bounds.Width + free, Bounds.Height + 2 * FreeVertical, Appearance.FontSize, measure);
        double extra = fit.Width - Bounds.Width, left = Centred ? extra / 2 : Math.Max(0, extra - FreeRight);
        double textHeight = measure(Korean, fit.FontSize, fit.Width).Height;
        return (Bounds.X - left, Bounds.Y - (fit.Height - Bounds.Height) / 2, Centre - textHeight / 2 - drop * fit.FontSize, fit);
    }
}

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
