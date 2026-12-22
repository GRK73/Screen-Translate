using System.Runtime.InteropServices;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Core.Layout;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public bool IsNear(Rgb o, int tolerance) =>
        Math.Abs(R - o.R) <= tolerance && Math.Abs(G - o.G) <= tolerance && Math.Abs(B - o.B) <= tolerance;
}

/// <param name="Middle">Halfway up a capital letter, or the middle of a full-width character.</param>
public readonly record struct LetterPosition(double Left, double Right, double Middle)
{
    public bool IsNear(LetterPosition o) => Math.Abs(Left - o.Left) < 1 && Math.Abs(Right - o.Right) < 1 && Math.Abs(Middle - o.Middle) < 1;
}

/// <summary>Colours and font size of the original text, so the translation can blend in.</summary>
public readonly record struct Appearance(Rgb Background, Rgb Foreground, double FontSize)
{
    public bool IsNear(Appearance o) =>
        Background.IsNear(o.Background, 6) && Foreground.IsNear(o.Foreground, 16) && Math.Abs(FontSize - o.FontSize) <= 1;

    public static Appearance Sample(ScreenImage image, TextBlock block)
    {
        var line = block.Lines[0];
        var background = DominantColour(image, line.Bounds);
        var foreground = FarthestColour(image, line.Bounds, background, out double contrast);
        var sizes = block.Lines.Select(l => FontSizeOf(image, l, background, contrast)).Order().ToList();
        return new Appearance(background, foreground, sizes[sizes.Count / 2]);
    }

    private static Rgb DominantColour(ScreenImage image, PixelRect rect)
    {
        Span<int> count = stackalloc int[4096];
        count.Clear();
        for (int y = rect.Y; y < rect.Bottom; y++)
            foreach (uint pixel in Row(image, rect, y)) count[Bin(pixel)]++;
        int best = 0;
        for (int i = 1; i < count.Length; i++) if (count[i] > count[best]) best = i;

        long r = 0, g = 0, b = 0;
        for (int y = rect.Y; y < rect.Bottom; y++)
            foreach (uint pixel in Row(image, rect, y))
            {
                if (Bin(pixel) != best) continue;
                r += pixel >> 16 & 0xFF;
                g += pixel >> 8 & 0xFF;
                b += pixel & 0xFF;
            }
        int n = Math.Max(1, count[best]);
        return new Rgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    private static ReadOnlySpan<uint> Row(ScreenImage image, PixelRect rect, int y) =>
        MemoryMarshal.Cast<byte, uint>(image.Pixels.AsSpan((y * image.Width + rect.X) * 4, rect.Width * 4));

    private static int Bin(uint bgra) => (int)(bgra >> 12 & 0xF00 | bgra >> 8 & 0xF0 | bgra >> 4 & 0xF);

    private static int SquaredDistance(uint bgra, Rgb from)
    {
        int dr = (int)(bgra >> 16 & 0xFF) - from.R, dg = (int)(bgra >> 8 & 0xFF) - from.G, db = (int)(bgra & 0xFF) - from.B;
        return dr * dr + dg * dg + db * db;
    }

    /// <summary>Glyph cores differ most from the background; antialiased edges lie in between and are ignored.</summary>
    private static Rgb FarthestColour(ScreenImage image, PixelRect rect, Rgb from, out double maximum)
    {
        int farthest = 0;
        for (int y = rect.Y; y < rect.Bottom; y++)
            foreach (uint pixel in Row(image, rect, y)) farthest = Math.Max(farthest, SquaredDistance(pixel, from));
        maximum = Math.Sqrt(farthest);
        if (maximum < 30) return from.R * 299 + from.G * 587 + from.B * 114 > 128000 ? new Rgb(20, 20, 20) : new Rgb(240, 240, 240);

        double core = farthest * 0.85 * 0.85;
        long r = 0, g = 0, b = 0, n = 0;
        for (int y = rect.Y; y < rect.Bottom; y++)
            foreach (uint pixel in Row(image, rect, y))
            {
                if (SquaredDistance(pixel, from) < core) continue;
                r += pixel >> 16 & 0xFF;
                g += pixel >> 8 & 0xFF;
                b += pixel & 0xFF;
                n++;
            }
        return new Rgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    /// <summary>Derives the font size from the inked rows and from which parts of the em box the text can reach.</summary>
    private static double FontSizeOf(ScreenImage image, TextLine line, Rgb background, double contrast)
    {
        var rect = line.Bounds;
        var (top, bottom) = InkedRows(image, rect, background, contrast);
        return top < 0 ? rect.Height * 0.68 : Math.Clamp((bottom - top) / EmShare(line), rect.Height * 0.5, rect.Height * 1.0);
    }

    /// <summary>Finds the letters inside the detected box, which is not equally far from them on all sides.</summary>
    public LetterPosition Locate(ScreenImage image, TextBlock block)
    {
        var (background, foreground, _) = this;
        int r = foreground.R - background.R, g = foreground.G - background.G, b = foreground.B - background.B;
        double contrast = Math.Sqrt(r * r + g * g + b * b);
        int left = int.MaxValue, right = 0;
        foreach (var line in block.Lines)
        {
            var (first, last) = InkedColumns(image, line.Bounds, background, contrast);
            (left, right) = (Math.Min(left, first), Math.Max(right, last));
        }
        double middle = Middle(block.Lines[0]);
        return new LetterPosition(left, right, block.Lines.Count == 1 ? middle : (middle + Middle(block.Lines[^1])) / 2);

        double Middle(TextLine line)
        {
            var rect = Surroundings.WithTails(image, line.Bounds, line.Bounds.Height, background);
            var (top, bottom) = InkedRows(image, rect, background, contrast);
            if (top < 0) return rect.CenterY;
            if (line.Script != Script.Latin) return (top + bottom) / 2.0;
            var (above, below) = Reach(line);
            // Capitals are about 0.72 em high.
            return bottom - (below + 0.36) * (bottom - top) / (above + below);
        }
    }

    /// <summary>First column with text and the column after the last one, or the whole width.</summary>
    private static (int Left, int Right) InkedColumns(ScreenImage image, PixelRect rect, Rgb background, double contrast)
    {
        double threshold = contrast * contrast * 0.16;
        var pixels = MemoryMarshal.Cast<byte, uint>(image.Pixels.AsSpan());
        int left = rect.X, right = rect.Right;
        while (left < right && !HasText(pixels, left)) left++;
        if (left == right) return (rect.X, rect.Right);
        while (!HasText(pixels, right - 1)) right--;
        return (left, right);

        bool HasText(ReadOnlySpan<uint> pixels, int x)
        {
            int ink = 0;
            for (int y = rect.Y; y < rect.Bottom; y++)
                if (SquaredDistance(pixels[y * image.Width + x], background) > threshold) ink++;
            // A column of full height is the edge of something, not text.
            return ink > 0 && ink <= rect.Height * 0.9;
        }
    }

    /// <summary>First row with text and the row after the last one, or -1.</summary>
    private static (int Top, int Bottom) InkedRows(ScreenImage image, PixelRect rect, Rgb background, double contrast)
    {
        double threshold = contrast * contrast * 0.16;
        int top = rect.Y, bottom = rect.Bottom;
        while (top < bottom && !HasText(top)) top++;
        if (top == bottom) return (-1, -1);
        while (!HasText(bottom - 1)) bottom--;
        return (top, bottom);

        bool HasText(int y)
        {
            int ink = 0;
            foreach (uint pixel in Row(image, rect, y))
                if (SquaredDistance(pixel, background) > threshold) ink++;
            // A full-width row is a border or underline, not text.
            return ink > 0 && ink <= rect.Width * 0.9;
        }
    }

    private static double EmShare(TextLine line)
    {
        if (line.Script != Script.Latin) return 0.9;
        var (above, below) = Reach(line);
        return above + below;
    }

    /// <summary>How far the letters of a Latin line reach above and below the baseline, in em.</summary>
    private static (double Above, double Below) Reach(TextLine line)
    {
        bool tall = line.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhklt".Contains(c));
        bool deep = line.Text.Any(c => "gjpqy,;()".Contains(c));
        return (tall ? 0.74 : 0.55, deep ? 0.21 : 0);
    }
}
