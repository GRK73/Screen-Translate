using System.Runtime.Intrinsics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.Core.Ocr;

/// <summary>
/// Finds text lines with a PP-OCR DB detection model. Screen text is practically always upright,
/// so regions are reported as axis-aligned boxes.
/// </summary>
internal sealed class TextDetector : IDisposable
{
    private const float PixelThreshold = 0.2f;
    private const float BoxThreshold = 0.45f;
    private const float UnclipRatio = 1.4f;
    /// <summary>
    /// Detection only has to tell where lines are, which works on a smaller picture than reading them. At two thirds
    /// 11 pixel text is still found reliably in less than half the time; at half size some lines get lost.
    /// </summary>
    private const double Shrink = 0.67;
    private const double KernelExcess = 1.3;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    // A whole screen is searched in horizontal bands side by side, which uses the cores better than one large picture.
    // Neighbouring bands share some rows so that text at a seam is seen in context.
    private const int MaxBands = 4, MinimumBandHeight = 160, SharedRows = 16;

    private readonly InferenceSession _allCores, _perBand;
    private readonly InferenceSession? _onGpu;
    private readonly GpuDevice? _gpu;
    private readonly RunOptions _defaultRun = new();

    public TextDetector(string modelPath, GpuDevice? gpu)
    {
        _gpu = gpu;
        _onGpu = gpu?.CreateSession(File.ReadAllBytes(modelPath));
        _allCores = OcrEngine.CreateSession(modelPath, Cpu.PhysicalCores);
        _perBand = OcrEngine.CreateSession(modelPath, Math.Max(1, Cpu.PhysicalCores / MaxBands));
    }

    /// <param name="displayScale">Windows display scaling, 1.5 for 150 %. Larger text can be found at a smaller size.</param>
    public List<PixelRect> Detect(ScreenImage image, double displayScale, bool useGpu, RunOptions? run = null)
    {
        double scale = Shrink / Math.Max(1, displayScale);
        int contentW = Math.Max(1, (int)Math.Round(image.Width * scale));
        int contentH = Math.Max(1, (int)Math.Round(image.Height * scale));
        // Pad to a multiple of 32 instead of stretching, so glyphs keep their exact pixels at scale 1.
        int w = (contentW + 31) / 32 * 32, h = (contentH + 31) / 32 * 32;

        var tensor = new DenseTensor<float>([1, 3, h, w]);
        image.ResampleTo(new PixelRect(0, 0, image.Width, image.Height), tensor.Buffer, w, h, contentW, contentH, Mean, Std);

        int bands = Math.Min(Math.Min(MaxBands, Cpu.PhysicalCores), contentH / MinimumBandHeight);
        if (useGpu || bands < 2)
        {
            var map = new float[w * h];
            if (useGpu)
                lock (_gpu!.Lock) Run(_onGpu!, tensor, map, 0, h);
            else Run(_allCores, tensor, map, 0, h);
            return Boxes(map, w, contentW, contentH, scale, image.Width, image.Height);
        }

        var joined = new float[w * h];
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = bands }, band =>
        {
            int first = h * band / bands, last = h * (band + 1) / bands;
            // The network needs a multiple of 32 rows; whatever that adds beyond the shared rows is extra context.
            int needed = Math.Min(h, last + SharedRows) - Math.Max(0, first - SharedRows);
            int rows = Math.Min(h, (needed + 31) / 32 * 32);
            int top = Math.Clamp(first - (rows - (last - first)) / 2, 0, h - rows);
            var part = new DenseTensor<float>([1, 3, rows, w]);
            for (int c = 0; c < 3; c++)
                tensor.Buffer.Span.Slice((c * h + top) * w, rows * w).CopyTo(part.Buffer.Span[(c * rows * w)..]);
            Run(_perBand, part, joined.AsSpan(first * w, (last - first) * w), first - top, last - first);
        });
        return Boxes(joined, w, contentW, contentH, scale, image.Width, image.Height);

        // Copies the given rows of the resulting text probability map.
        void Run(InferenceSession session, DenseTensor<float> input, Span<float> target, int from, int count)
        {
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputNames[0], input)], session.OutputNames, run ?? _defaultRun);
            var map = results[0].AsTensor<float>() as DenseTensor<float> ?? results[0].AsTensor<float>().ToDenseTensor();
            map.Buffer.Span.Slice(from * w, count * w).CopyTo(target);
        }
    }

    private static List<PixelRect> Boxes(ReadOnlySpan<float> map, int stride, int w, int h, double scale, int imageW, int imageH)
    {
        var visited = new bool[w * h];
        var stack = new Stack<int>();
        var boxes = new List<PixelRect>();

        for (int sy = 0; sy < h; sy++)
        for (int sx = 0; sx < w; sx++)
        {
            // Most of the map is empty, so step over it eight pixels at a time.
            var row = map.Slice(sy * stride, w);
            while (sx + Vector256<float>.Count <= w
                   && !Vector256.GreaterThanAny(Vector256.LoadUnsafe(in row[sx]), Vector256.Create(PixelThreshold))) sx += Vector256<float>.Count;
            if (sx >= w) break;
            int start = sy * w + sx;
            if (visited[start] || row[sx] <= PixelThreshold) continue;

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

            // The network predicts shrunken text kernels; grow them back to the full glyph extent. In the small picture
            // the kernels are relatively thicker. Too tall boxes would close the gaps that keep paragraphs apart.
            double grow = (double)bw * bh * UnclipRatio / (2.0 * (bw + bh)), growY = grow - KernelExcess;
            boxes.Add(PixelRect.FromEdges(
                (int)Math.Floor((left - grow) / scale), (int)Math.Floor((top - growY) / scale),
                (int)Math.Ceiling((right + 1 + grow) / scale), (int)Math.Ceiling((bottom + 1 + growY) / scale))
                .Clamp(imageW, imageH));
        }
        return boxes;
    }

    public void Dispose()
    {
        _allCores.Dispose();
        _perBand.Dispose();
        _onGpu?.Dispose();
        _defaultRun.Dispose();
    }
}
