using System.Buffers;
using System.Numerics.Tensors;
using System.Runtime.Intrinsics;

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
    internal unsafe void ResampleTo(PixelRect source, Memory<float> destination, int planeWidth, int planeHeight,
        int targetWidth, int targetHeight, float[] mean, float[] std)
    {
        var xs = Weights(source.X, source.Width, targetWidth, Width);
        var ys = Weights(source.Y, source.Height, targetHeight, Height);
        int plane = planeWidth * planeHeight, rowCount = ys.Last - ys.First + 1, rowSize = targetWidth * 3;

        // Horizontal pass into a cache of planar rows, vertical pass on top of it.
        var cache = ArrayPool<float>.Shared.Rent(rowCount * rowSize);
        try
        {
            Repeat(rowCount, r =>
            {
                var row = cache.AsSpan(r * rowSize, rowSize);
                fixed (float* start = row)
                fixed (byte* pixels = &Pixels[(ys.First + r) * Width * 4])
                {
                    float* b = start, g = start + targetWidth, red = g + targetWidth;
                    for (int x = 0; x < targetWidth; x++)
                    {
                        var sum = Vector128<float>.Zero;
                        for (int k = xs.Start[x]; k < xs.Start[x + 1]; k++)
                        {
                            var pixel = Vector128.CreateScalarUnsafe(*(uint*)(pixels + xs.Index[k] * 4)).AsByte();
                            var wide = Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(pixel)).AsInt32());
                            sum += wide * xs.Weight[k];
                        }
                        b[x] = sum[0];
                        g[x] = sum[1];
                        red[x] = sum[2];
                    }
                }
            });

            Repeat(targetHeight, y =>
            {
                for (int c = 0; c < 3; c++)
                {
                    var target = destination.Span.Slice(c * plane + y * planeWidth, targetWidth);
                    float scale = 1f / (255f * std[c]);
                    target.Fill(-mean[c] / std[c]);
                    for (int k = ys.Start[y]; k < ys.Start[y + 1]; k++)
                        TensorPrimitives.MultiplyAdd(cache.AsSpan((ys.Index[k] - ys.First) * rowSize + c * targetWidth, targetWidth),
                            ys.Weight[k] * scale, target, target);
                }
            });
        }
        finally
        {
            ArrayPool<float>.Shared.Return(cache);
        }

        // Lines of text are resampled side by side already; only a whole screen is worth splitting up.
        void Repeat(int count, Action<int> action)
        {
            if (targetWidth * targetHeight > 200_000)
                Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Cpu.PhysicalCores }, action);
            else
                for (int i = 0; i < count; i++) action(i);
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
