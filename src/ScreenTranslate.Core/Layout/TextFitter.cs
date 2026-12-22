namespace ScreenTranslate.Core.Layout;

public readonly record struct TextSize(double Width, double Height);

/// <summary>Measures text wrapped to a maximum width.</summary>
public delegate TextSize MeasureText(string text, double fontSize, double maxWidth);

public readonly record struct FittedText(double FontSize, double Width, double Height);

/// <summary>Chooses font size and box so a translation fits where the original was.</summary>
public static class TextFitter
{
    private const double SmallestReadable = 9;

    /// <param name="maxWidth">How wide the box may grow before touching neighbouring text.</param>
    public static FittedText Fit(string text, double width, double height, double maxWidth, double fontSize, MeasureText measure)
    {
        maxWidth = Math.Max(width, maxWidth);
        double floor = Math.Min(fontSize, Math.Max(SmallestReadable, fontSize * 0.6));

        // Prefer the original box at nearly the original size, then a wider box, and shrink further only as a last resort.
        foreach (double boxWidth in new[] { width, maxWidth })
            for (double size = fontSize; size >= Math.Max(floor, fontSize * 0.85); size -= 0.5)
                if (TryFit(size, boxWidth) is { } fit) return fit;
        for (double size = fontSize * 0.85; size >= floor; size -= 0.5)
            if (TryFit(size, maxWidth) is { } fit) return fit;

        var last = measure(text, floor, maxWidth);
        return new FittedText(floor, Math.Max(width, Math.Min(maxWidth, last.Width)), Math.Max(height, last.Height));

        FittedText? TryFit(double size, double boxWidth)
        {
            var needed = measure(text, size, boxWidth);
            // Glyphs rarely use the full line spacing, so a slightly taller layout still looks right.
            if (needed.Height > height * 1.12 || needed.Width > boxWidth + 0.5) return null;
            return new FittedText(size, Math.Max(width, needed.Width), height);
        }
    }
}
