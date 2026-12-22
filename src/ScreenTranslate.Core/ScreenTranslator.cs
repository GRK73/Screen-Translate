using System.Collections.Concurrent;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Live;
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
    /// <param name="onShow">Called for every finished block, on a worker thread.</param>
    /// <param name="onHide">Called when a shown block is no longer on the screen, on a worker thread.</param>
    public LiveTranslation Start(int width, int height, Func<(double X, double Y)> focus,
        Action<TranslatedBlock> onShow, Action<TranslatedBlock> onHide, CancellationToken cancellation) =>
        new(ocr, glossary, translator, _cache, width, height, focus, onShow, onHide, cancellation);

    /// <summary>Translates a single picture.</summary>
    public async Task<TranslationStats> TranslateAsync(ScreenImage image, Action<TranslatedBlock> onBlock, CancellationToken cancellation = default)
    {
        var live = Start(image.Width, image.Height, () => (0, 0), onBlock, _ => { }, cancellation);
        image.Pixels.CopyTo(live.Frame.Pixels, 0);
        live.Update([new PixelRect(0, 0, image.Width, image.Height)]);
        return await live.FirstPass;
    }
}
