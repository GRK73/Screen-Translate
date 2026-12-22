using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Core.Layout;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public bool IsNear(Rgb o, int tolerance) =>
        Math.Abs(R - o.R) <= tolerance && Math.Abs(G - o.G) <= tolerance && Math.Abs(B - o.B) <= tolerance;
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
        Span<int> histogram = stackalloc int[4096];
        ForEach(image, rect, histogram, static (h, _, r, g, b) => h[Bin(r, g, b)]++);
        int best = 0;
        for (int i = 1; i < histogram.Length; i++) if (histogram[i] > histogram[best]) best = i;

        Span<int> sum = stackalloc int[5];
        sum[4] = best;
        ForEach(image, rect, sum, static (s, _, r, g, b) =>
        {
            if (Bin(r, g, b) != s[4]) return;
            s[0] += r; s[1] += g; s[2] += b; s[3]++;
        });
        int n = Math.Max(1, sum[3]);
        return new Rgb((byte)(sum[0] / n), (byte)(sum[1] / n), (byte)(sum[2] / n));
    }

    private static int Bin(int r, int g, int b) => (r >> 4) << 8 | (g >> 4) << 4 | b >> 4;

    /// <summary>Glyph cores differ most from the background; antialiased edges lie in between and are ignored.</summary>
    private static Rgb FarthestColour(ScreenImage image, PixelRect rect, Rgb from, out double maximum)
    {
        var pixels = new List<(double Distance, int R, int G, int B)>(rect.Width * rect.Height);
        for (int y = rect.Y; y < rect.Bottom; y++)
        for (int x = rect.X; x < rect.Right; x++)
        {
            int p = (y * image.Width + x) * 4;
            int b = image.Pixels[p], g = image.Pixels[p + 1], r = image.Pixels[p + 2];
            pixels.Add((Distance(r, g, b, from), r, g, b));
        }
        double top = pixels.Count == 0 ? 0 : pixels.Max(p => p.Distance);
        maximum = top;
        var core = pixels.Where(p => p.Distance >= top * 0.85).ToList();
        if (top < 30 || core.Count == 0)
            return from.R * 299 + from.G * 587 + from.B * 114 > 128000 ? new Rgb(20, 20, 20) : new Rgb(240, 240, 240);
        return new Rgb((byte)core.Average(p => p.R), (byte)core.Average(p => p.G), (byte)core.Average(p => p.B));
    }

    private static double Distance(int r, int g, int b, Rgb from)
    {
        int dr = r - from.R, dg = g - from.G, db = b - from.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    /// <summary>Derives the font size from the inked rows and from which parts of the em box the text can reach.</summary>
    private static double FontSizeOf(ScreenImage image, TextLine line, Rgb background, double contrast)
    {
        var rect = line.Bounds;
        int first = -1, last = -1;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            int ink = 0;
            for (int x = rect.X; x < rect.Right; x++)
            {
                int p = (y * image.Width + x) * 4;
                if (Distance(image.Pixels[p + 2], image.Pixels[p + 1], image.Pixels[p], background) > contrast * 0.4) ink++;
            }
            // A full-width row is a border or underline, not text.
            if (ink == 0 || ink > rect.Width * 0.9) continue;
            if (first < 0) first = y;
            last = y;
        }
        double fallback = rect.Height * 0.68;
        if (first < 0) return fallback;
        double size = (last - first + 1) / EmShare(line);
        return Math.Clamp(size, rect.Height * 0.5, rect.Height * 1.0);
    }

    private static double EmShare(TextLine line)
    {
        if (line.Script != Script.Latin) return 0.9;
        bool tall = line.Text.Any(c => char.IsUpper(c) || char.IsDigit(c) || "bdfhklt".Contains(c));
        bool deep = line.Text.Any(c => "gjpqy,;()".Contains(c));
        return (tall ? 0.74 : 0.55) + (deep ? 0.21 : 0);
    }

    private delegate void PixelAction(Span<int> state, int index, int r, int g, int b);

    private static void ForEach(ScreenImage image, PixelRect rect, Span<int> state, PixelAction action)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        for (int x = rect.X; x < rect.Right; x++)
        {
            int p = (y * image.Width + x) * 4;
            action(state, p, image.Pixels[p + 2], image.Pixels[p + 1], image.Pixels[p]);
        }
    }
}
