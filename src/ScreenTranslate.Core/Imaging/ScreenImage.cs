namespace ScreenTranslate.Core.Imaging;

/// <summary>A captured screen as tightly packed 32-bit BGRA pixels, top row first.</summary>
public sealed class ScreenImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public ScreenImage(int width, int height, byte[] pixels)
    {
        if (pixels.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} bytes, got {pixels.Length}.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public ScreenImage Crop(PixelRect area)
    {
        var pixels = new byte[area.Width * area.Height * 4];
        for (int y = 0; y < area.Height; y++)
            Pixels.AsSpan(((area.Y + y) * Width + area.X) * 4, area.Width * 4).CopyTo(pixels.AsSpan(y * area.Width * 4));
        return new ScreenImage(area.Width, area.Height, pixels);
    }

    /// <summary>
    /// Resamples a region into a planar BGR float tensor, applying (v / 255 - mean) / std.
    /// Shrinking averages the covered source pixels so thin strokes survive; enlarging is bilinear.
    /// </summary>
    internal void ResampleTo(PixelRect source, Span<float> destination, int planeWidth, int planeHeight,
        int targetWidth, int targetHeight, ReadOnlySpan<float> mean, ReadOnlySpan<float> std)
    {
        var xs = Weights(source.X, source.Width, targetWidth, Width);
        var ys = Weights(source.Y, source.Height, targetHeight, Height);
        int plane = planeWidth * planeHeight;

        // Horizontal pass into a row cache, vertical pass on top of it.
        var rows = new float[ys.Last - ys.First + 1][];
        for (int r = 0; r < rows.Length; r++)
        {
            var row = new float[targetWidth * 3];
            int srcRow = (ys.First + r) * Width * 4;
            for (int x = 0; x < targetWidth; x++)
            {
                float b = 0, g = 0, rr = 0;
                for (int k = xs.Start[x]; k < xs.Start[x + 1]; k++)
                {
                    int p = srcRow + xs.Index[k] * 4;
                    float w = xs.Weight[k];
                    b += Pixels[p] * w;
                    g += Pixels[p + 1] * w;
                    rr += Pixels[p + 2] * w;
                }
                row[x * 3] = b;
                row[x * 3 + 1] = g;
                row[x * 3 + 2] = rr;
            }
            rows[r] = row;
        }

        Span<float> scale = stackalloc float[3], offset = stackalloc float[3];
        for (int c = 0; c < 3; c++)
        {
            scale[c] = 1f / (255f * std[c]);
            offset[c] = -mean[c] / std[c];
        }

        for (int y = 0; y < targetHeight; y++)
        for (int x = 0; x < targetWidth; x++)
        for (int c = 0; c < 3; c++)
        {
            float v = 0;
            for (int k = ys.Start[y]; k < ys.Start[y + 1]; k++)
                v += rows[ys.Index[k] - ys.First][x * 3 + c] * ys.Weight[k];
            destination[c * plane + y * planeWidth + x] = v * scale[c] + offset[c];
        }
    }

    private sealed record AxisWeights(int[] Start, int[] Index, float[] Weight, int First, int Last);

    private static AxisWeights Weights(int origin, int length, int target, int limit)
    {
        double ratio = (double)length / target;
        var start = new int[target + 1];
        var index = new List<int>(target * 2);
        var weight = new List<float>(target * 2);
        int lo = origin, hi = Math.Min(limit, origin + length) - 1;
        for (int i = 0; i < target; i++)
        {
            start[i] = index.Count;
            if (ratio > 1)
            {
                double a = origin + i * ratio, b = a + ratio;
                for (int s = (int)Math.Floor(a); s < b; s++)
                {
                    double cover = Math.Min(b, s + 1) - Math.Max(a, s);
                    if (cover <= 1e-6) continue;
                    index.Add(Math.Clamp(s, lo, hi));
                    weight.Add((float)(cover / ratio));
                }
            }
            else
            {
                double c = origin + (i + 0.5) * ratio - 0.5;
                int s = (int)Math.Floor(c);
                float f = (float)(c - s);
                index.Add(Math.Clamp(s, lo, hi));
                weight.Add(1 - f);
                index.Add(Math.Clamp(s + 1, lo, hi));
                weight.Add(f);
            }
        }
        start[target] = index.Count;
        return new AxisWeights(start, [.. index], [.. weight], index.Min(), index.Max());
    }
}
