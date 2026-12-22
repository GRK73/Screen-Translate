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
public sealed class TextRecognizer : IDisposable
{
    private const int LineHeight = 48;
    private const int MaxLineWidth = 3200;
    private const int MaxBatch = 8;
    private static readonly float[] Half = [0.5f, 0.5f, 0.5f];

    private readonly InferenceSession _session;
    private readonly string[] _characters;

    public TextRecognizer(string modelDirectory, SessionOptions options)
    {
        _session = new InferenceSession(Path.Combine(modelDirectory, "inference.onnx"), options);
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

    public Recognition[] Recognize(ScreenImage image, IReadOnlyList<PixelRect> lines)
    {
        var output = new Recognition[lines.Count];
        var widths = lines.Select(TargetWidth).ToArray();
        // Batching lines of similar width keeps padding, and therefore wasted work, small.
        var order = Enumerable.Range(0, lines.Count).OrderBy(i => widths[i]).ToArray();
        foreach (var batch in order.Chunk(MaxBatch))
        {
            int width = (batch.Max(i => widths[i]) + 7) / 8 * 8;
            var tensor = new DenseTensor<float>([batch.Length, 3, LineHeight, width]);
            int size = 3 * LineHeight * width;
            for (int b = 0; b < batch.Length; b++)
                image.ResampleTo(lines[batch[b]], tensor.Buffer.Span.Slice(b * size, size), width, LineHeight,
                    widths[batch[b]], LineHeight, Half, Half);

            using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_session.InputNames[0], tensor)]);
            var probs = results[0].AsTensor<float>() as DenseTensor<float> ?? results[0].AsTensor<float>().ToDenseTensor();
            int steps = probs.Dimensions[1], classes = probs.Dimensions[2];
            if (classes != _characters.Length)
                throw new InvalidDataException($"Model predicts {classes} classes but the dictionary has {_characters.Length}.");
            for (int b = 0; b < batch.Length; b++)
                output[batch[b]] = Decode(probs.Buffer.Span.Slice(b * steps * classes, steps * classes), steps, classes,
                    (double)width / steps, widths[batch[b]]);
        }
        return output;
    }

    private static int TargetWidth(PixelRect line) =>
        Math.Clamp((int)Math.Ceiling((double)LineHeight * line.Width / Math.Max(1, line.Height)), 16, MaxLineWidth);

    private Recognition Decode(ReadOnlySpan<float> probs, int steps, int classes, double stepWidth, int contentWidth)
    {
        var glyphs = new List<Glyph>();
        int previous = 0;
        for (int t = 0; t < steps; t++)
        {
            var row = probs.Slice(t * classes, classes);
            int best = System.Numerics.Tensors.TensorPrimitives.IndexOfMax(row);
            if (best != 0 && best != previous)
                glyphs.Add(new Glyph(_characters[best], (float)(Math.Min(contentWidth, (t + 0.5) * stepWidth) / LineHeight), row[best]));
            previous = best;
        }
        return new Recognition(glyphs, (float)contentWidth / LineHeight);
    }

    public void Dispose() => _session.Dispose();
}
