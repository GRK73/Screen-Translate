using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;

namespace ScreenTranslate.Core.Live;

/// <summary>
/// Remembers some pixels belonging to the strokes of a text, to tell cheaply whether that text is still there. This
/// works even when the background changes, as under a mouse highlight or behind subtitles.
/// </summary>
internal sealed class InkProbe
{
    private const int Tolerance = 40, MaxPoints = 256;

    private readonly Rgb _ink;
    private readonly List<int> _offsets = [];

    public InkProbe(ScreenImage image, TextBlock block, Rgb ink)
    {
        _ink = ink;
        foreach (var line in block.Lines)
            for (int y = line.Bounds.Y; y < line.Bounds.Bottom; y++)
            for (int x = line.Bounds.X; x < line.Bounds.Right; x++)
            {
                int offset = (y * image.Width + x) * 4;
                if (IsInk(image.Pixels, offset)) _offsets.Add(offset);
            }
        if (_offsets.Count <= MaxPoints) return;
        double step = (double)_offsets.Count / MaxPoints;
        _offsets = [.. Enumerable.Range(0, MaxPoints).Select(i => _offsets[(int)(i * step)])];
    }

    public bool IsStillThere(ReadOnlySpan<byte> pixels)
    {
        int found = 0;
        foreach (int offset in _offsets)
            if (IsInk(pixels, offset)) found++;
        return found >= _offsets.Count * 0.85;
    }

    private bool IsInk(ReadOnlySpan<byte> pixels, int offset) =>
        Math.Abs(pixels[offset] - _ink.B) <= Tolerance && Math.Abs(pixels[offset + 1] - _ink.G) <= Tolerance
        && Math.Abs(pixels[offset + 2] - _ink.R) <= Tolerance;
}
