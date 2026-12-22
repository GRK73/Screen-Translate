using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ScreenTranslate.Core.Imaging;
using YamlDotNet.RepresentationModel;

namespace ScreenTranslate.Core.Ocr;

/// <param name="Text">The character as emitted by the model.</param>
/// <param name="Position">Horizontal centre, in line heights from the left edge of the line.</param>
public readonly record struct Glyph(string Text, float Position, float Probability);

/// <param name="Width">Width of the line in line heights.</param>
public sealed record Recognition(IReadOnlyList<Glyph> Glyphs, float Width)
{
    public string Text { get; } = string.Concat(Glyphs.Select(g => g.Text)).Trim();

    public float Confidence { get; } = Glyphs.Count == 0 ? 0 : Glyphs.Average(g => g.Probability);

    /// <summary>
    /// Widest stretch without any character, in line heights. A large gap means the model skipped glyphs it has no
    /// class for, even when it is confident about the ones it did emit.
    /// </summary>
    public float MaxGap { get; } = Glyphs.Select(g => g.Position).Append(Width)
        .Zip(Glyphs.Select(g => g.Position).Prepend(0), (next, previous) => next - previous).Max();
}

/// <summary>Reads detected lines with one PP-OCR recognition model (CTC decoding).</summary>
internal sealed class TextRecognizer : IDisposable
{
    private const int LineHeight = 48;
    private const int MaxLineWidth = 3200;
    private const int MaxRemembered = 20_000;
    private const double MinimumFill = 0.6;
    private static readonly float[] Half = [0.5f, 0.5f, 0.5f];

    // One thread per line keeps all cores busy when there are many lines, which is a third faster than splitting every
    // line over all cores. For a line on its own it is the other way round.
    private readonly InferenceSession _perLine, _allCores;
    private readonly InferenceSession? _onGpu;
    private readonly GpuDevice? _gpu;
    private readonly string[] _characters;
    private readonly ConcurrentDictionary<UInt128, Recognition> _remembered = new();
    private readonly RunOptions _defaultRun = new();

    public TextRecognizer(string modelDirectory, GpuDevice? gpu)
    {
        string model = Path.Combine(modelDirectory, "inference.onnx");
        _perLine = OcrEngine.CreateSession(model, 1);
        _allCores = OcrEngine.CreateSession(model, Cpu.PhysicalCores);
        _gpu = gpu;
        _onGpu = gpu?.CreateSession(GpuDevice.WithBestCharacter(File.ReadAllBytes(model), _perLine.OutputNames[0]));
        _characters = LoadCharacters(Path.Combine(modelDirectory, "inference.yml"));
    }

    private static string[] LoadCharacters(string path)
    {
        var yaml = new YamlStream();
        using (var reader = new StreamReader(path)) yaml.Load(reader);
        var post = (YamlMappingNode)((YamlMappingNode)yaml.Documents[0].RootNode)["PostProcess"];
        var dict = ((YamlSequenceNode)post["character_dict"]).Select(n => ((YamlScalarNode)n).Value ?? "");
        // CTC layout: index 0 is the blank, the space character is appended last.
        return ["", .. dict, " "];
    }

    /// <param name="alone">Whether no other lines are read at the same time, so that all cores can work on this one.</param>
    public Recognition Recognize(ScreenImage image, PixelRect line, bool alone, RunOptions? run = null)
    {
        // The same line at another place, as after scrolling, needs no second look.
        var key = Fingerprint(image, line);
        if (_remembered.TryGetValue(key, out var known)) return known;
        var result = Read(alone ? _allCores : _perLine, image, line, run);
        Remember(key, result);
        return result;
    }

    private void Remember(UInt128 key, Recognition result)
    {
        if (_remembered.Count >= MaxRemembered) _remembered.Clear();
        _remembered[key] = result;
    }

    /// <summary>Total width of the lines that were not read before, in pixels of the model's input.</summary>
    public int UnreadWidth(ScreenImage image, IEnumerable<PixelRect> lines) =>
        lines.AsParallel().Where(l => !_remembered.ContainsKey(Fingerprint(image, l))).Sum(TargetWidth);

    /// <summary>Reads several lines together on the graphics card.</summary>
    public Recognition[] RecognizeOnGpu(ScreenImage image, IReadOnlyList<PixelRect> lines, RunOptions? run = null)
    {
        var output = new Recognition[lines.Count];
        var keys = new UInt128[lines.Count];
        Parallel.For(0, lines.Count, i => keys[i] = Fingerprint(image, lines[i]));
        var unread = new List<int>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (_remembered.TryGetValue(keys[i], out var known)) output[i] = known;
            else unread.Add(i);
        }

        // Lines are padded to the widest one of a batch, so only lines of similar width go together.
        unread.Sort((a, b) => TargetWidth(lines[b]).CompareTo(TargetWidth(lines[a])));
        for (int start = 0, end; start < unread.Count; start = end)
        {
            int widest = TargetWidth(lines[unread[start]]);
            for (end = start + 1; end < unread.Count && TargetWidth(lines[unread[end]]) >= widest * MinimumFill; end++) { }
            var batch = unread[start..end];
            var results = ReadBatch(image, batch.ConvertAll(i => lines[i]), (widest + 7) / 8 * 8, run);
            for (int b = 0; b < batch.Count; b++) Remember(keys[batch[b]], output[batch[b]] = results[b]);
        }
        return output;
    }

    private Recognition[] ReadBatch(ScreenImage image, List<PixelRect> lines, int width, RunOptions? run)
    {
        int size = 3 * LineHeight * width;
        var tensor = new DenseTensor<float>([lines.Count, 3, LineHeight, width]);
        Parallel.For(0, lines.Count, i =>
            image.ResampleTo(lines[i], tensor.Buffer.Slice(i * size, size), width, LineHeight, TargetWidth(lines[i]), LineHeight, Half, Half));

        long[] best;
        float[] scores;
        lock (_gpu!.Lock)
        {
            using var results = _onGpu!.Run([NamedOnnxValue.CreateFromTensor(_onGpu.InputNames[0], tensor)],
                [GpuDevice.BestCharacter, GpuDevice.BestScore], run ?? _defaultRun);
            best = [.. results[0].AsEnumerable<long>()];
            scores = [.. results[1].AsEnumerable<float>()];
        }
        int steps = best.Length / lines.Count;
        return [.. lines.Select((line, i) => Decode(best.AsSpan(i * steps, steps), scores.AsSpan(i * steps, steps), (double)width / steps, TargetWidth(line)))];
    }

    /// <summary>
    /// Identifies a line by its inked area, because the detected box may shift by a pixel when the line moves.
    /// </summary>
    private static UInt128 Fingerprint(ScreenImage image, PixelRect line)
    {
        var background = MemoryMarshal.Cast<byte, uint>(image.Pixels.AsSpan())[line.Y * image.Width + line.X];
        int top = -1, bottom = 0, left = line.Width, right = 0;
        for (int y = 0; y < line.Height; y++)
        {
            var row = Row(y, 0, line.Width);
            int first = row.IndexOfAnyExcept(background);
            if (first < 0) continue;
            if (top < 0) top = y;
            bottom = y + 1;
            left = Math.Min(left, first);
            right = Math.Max(right, row.LastIndexOfAnyExcept(background) + 1);
        }
        if (top < 0) (top, left) = (0, 0);

        var hash = new XxHash128();
        ReadOnlySpan<int> size = [right - left, bottom - top];
        hash.Append(MemoryMarshal.AsBytes(size));
        for (int y = top; y < bottom; y++) hash.Append(MemoryMarshal.AsBytes(Row(y, left, right - left)));
        return hash.GetCurrentHashAsUInt128();

        ReadOnlySpan<uint> Row(int y, int x, int width) =>
            MemoryMarshal.Cast<byte, uint>(image.Pixels.AsSpan(((line.Y + y) * image.Width + line.X + x) * 4, width * 4));
    }

    private Recognition Read(InferenceSession session, ScreenImage image, PixelRect line, RunOptions? run)
    {
        int contentWidth = TargetWidth(line), width = (contentWidth + 7) / 8 * 8;
        var tensor = new DenseTensor<float>([1, 3, LineHeight, width]);
        image.ResampleTo(line, tensor.Buffer, width, LineHeight, contentWidth, LineHeight, Half, Half);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(session.InputNames[0], tensor)], session.OutputNames, run ?? _defaultRun);
        var probs = results[0].AsTensor<float>() as DenseTensor<float> ?? results[0].AsTensor<float>().ToDenseTensor();
        int steps = probs.Dimensions[1], classes = probs.Dimensions[2];
        if (classes != _characters.Length)
            throw new InvalidDataException($"Model predicts {classes} classes but the dictionary has {_characters.Length}.");
        var best = new long[steps];
        var scores = new float[steps];
        for (int t = 0; t < steps; t++)
        {
            var row = probs.Buffer.Span.Slice(t * classes, classes);
            best[t] = TensorPrimitives.IndexOfMax(row);
            scores[t] = row[(int)best[t]];
        }
        return Decode(best, scores, (double)width / steps, contentWidth);
    }

    private static int TargetWidth(PixelRect line) =>
        Math.Clamp((int)Math.Ceiling((double)LineHeight * line.Width / Math.Max(1, line.Height)), 16, MaxLineWidth);

    /// <param name="best">The most likely character at every step; 0 stands for none.</param>
    private Recognition Decode(ReadOnlySpan<long> best, ReadOnlySpan<float> scores, double stepWidth, int contentWidth)
    {
        var glyphs = new List<Glyph>();
        for (int t = 0; t < best.Length; t++)
            if (best[t] != 0 && (t == 0 || best[t] != best[t - 1]))
                glyphs.Add(new Glyph(_characters[best[t]], (float)(Math.Min(contentWidth, (t + 0.5) * stepWidth) / LineHeight), scores[t]));
        return new Recognition(glyphs, (float)contentWidth / LineHeight);
    }

    public void Dispose()
    {
        _perLine.Dispose();
        _allCores.Dispose();
        _onGpu?.Dispose();
        _defaultRun.Dispose();
    }
}
