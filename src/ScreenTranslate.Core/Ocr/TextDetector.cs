using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.Core.Ocr;

/// <summary>
/// Finds text lines with a PP-OCR DB detection model. Screen text is practically always upright,
/// so regions are reported as axis-aligned boxes.
/// </summary>
public sealed class TextDetector : IDisposable
{
    private const float PixelThreshold = 0.2f;
    private const float BoxThreshold = 0.45f;
    private const float UnclipRatio = 1.4f;
    private const int MaxSide = 2560;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    private readonly InferenceSession _session;

    public TextDetector(string modelPath, SessionOptions options) => _session = new InferenceSession(modelPath, options);

    public List<PixelRect> Detect(ScreenImage image)
    {
        double scale = Math.Min(1.0, (double)MaxSide / Math.Max(image.Width, image.Height));
        int contentW = Math.Max(1, (int)Math.Round(image.Width * scale));
        int contentH = Math.Max(1, (int)Math.Round(image.Height * scale));
        // Pad to a multiple of 32 instead of stretching, so glyphs keep their exact pixels at scale 1.
        int w = (contentW + 31) / 32 * 32, h = (contentH + 31) / 32 * 32;

        var tensor = new DenseTensor<float>([1, 3, h, w]);
        image.ResampleTo(new PixelRect(0, 0, image.Width, image.Height), tensor.Buffer.Span, w, h, contentW, contentH, Mean, Std);

        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputNames[0], tensor)]);
        var map = results[0].AsTensor<float>() as DenseTensor<float> ?? results[0].AsTensor<float>().ToDenseTensor();
        return Boxes(map.Buffer.Span, w, contentW, contentH, scale, image.Width, image.Height);
    }

    private static List<PixelRect> Boxes(ReadOnlySpan<float> map, int stride, int w, int h, double scale, int imageW, int imageH)
    {
        var visited = new bool[w * h];
        var stack = new Stack<int>();
        var boxes = new List<PixelRect>();

        for (int start = 0; start < visited.Length; start++)
        {
            int sx = start % w, sy = start / w;
            if (visited[start] || map[sy * stride + sx] <= PixelThreshold) continue;

            int left = sx, right = sx, top = sy, bottom = sy, count = 0;
            double sum = 0;
            visited[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % w, y = p / w;
                count++;
                sum += map[y * stride + x];
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                {
                    int n = ny * w + nx;
                    if (visited[n] || map[ny * stride + nx] <= PixelThreshold) continue;
                    visited[n] = true;
                    stack.Push(n);
                }
            }

            int bw = right - left + 1, bh = bottom - top + 1;
            if (count < 12 || bh < 3 || sum / count < BoxThreshold) continue;

            // The network predicts shrunken text kernels; grow them back to the full glyph extent.
            double grow = (double)bw * bh * UnclipRatio / (2.0 * (bw + bh));
            boxes.Add(PixelRect.FromEdges(
                (int)Math.Floor((left - grow) / scale), (int)Math.Floor((top - grow) / scale),
                (int)Math.Ceiling((right + 1 + grow) / scale), (int)Math.Ceiling((bottom + 1 + grow) / scale))
                .Clamp(imageW, imageH));
        }
        return boxes;
    }

    public void Dispose() => _session.Dispose();
}
