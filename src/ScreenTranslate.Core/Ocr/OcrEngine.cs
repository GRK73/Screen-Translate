using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Models;

namespace ScreenTranslate.Core.Ocr;

public sealed record TextLine(string Text, float Confidence, PixelRect Bounds, Script Script);

public sealed record OcrResult(IReadOnlyList<TextLine> Lines, int DetectedCount, TimeSpan DetectTime, TimeSpan RecognizeTime);

/// <summary>
/// Reads a screen with two recognition models. PP-OCRv6 covers English, Japanese and Chinese but has no Hangul at
/// all, so lines it could not fully explain are retried with the Korean model to recognise and leave out Korean text.
/// </summary>
public sealed class OcrEngine : IDisposable
{
    // Adjacent glyph centres are at most ~0.8 line heights apart; more means a skipped character.
    private const float SuspiciousGap = 1.0f;
    private const float MainAccept = 0.85f;
    private const float KoreanAccept = 0.75f;
    private const float MinimumConfidence = 0.7f;

    private readonly SessionOptions _options;
    private readonly TextDetector _detector;
    private readonly TextRecognizer _main;
    private readonly TextRecognizer _korean;

    public OcrEngine(string modelRoot)
    {
        _options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        _detector = new TextDetector(Path.Combine(modelRoot, ModelCatalog.Detector, "inference.onnx"), _options);
        _main = new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.MainRecognizer), _options);
        _korean = new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.KoreanRecognizer), _options);
    }

    public OcrResult Read(ScreenImage image, CancellationToken cancellation = default)
    {
        var clock = Stopwatch.StartNew();
        var boxes = _detector.Detect(image);
        var detectTime = clock.Elapsed;
        cancellation.ThrowIfCancellationRequested();

        clock.Restart();
        var results = _main.Recognize(image, boxes);
        cancellation.ThrowIfCancellationRequested();

        var doubtful = Enumerable.Range(0, boxes.Count)
            .Where(i => results[i].Confidence < MainAccept || results[i].MaxGap > SuspiciousGap).ToList();
        var korean = _korean.Recognize(image, doubtful.ConvertAll(i => boxes[i]));
        for (int k = 0; k < doubtful.Count; k++)
            if (korean[k].Confidence >= KoreanAccept && Scripts.Count(korean[k].Text, Script.Hangul) > 0)
                results[doubtful[k]] = korean[k];

        var lines = boxes.Zip(results, Split).SelectMany(l => l)
            .Where(l => l.Text.Length > 0 && l.Confidence >= MinimumConfidence).ToList();
        return new OcrResult(lines, boxes.Count, detectTime, clock.Elapsed);
    }

    /// <summary>
    /// The detector joins labels standing side by side, such as tabs. This is the distance between neighbouring
    /// characters, in line heights, from which they are separate labels.
    /// </summary>
    private static float LabelGap(Recognition line)
    {
        var glyphs = line.Glyphs;
        if (glyphs.Count < 4 || !Scripts.IsCjk(Scripts.Dominant(line.Text))) return 1.65f;
        // Chinese and Japanese characters are evenly spaced, and a full-width space leaves a gap of exactly two.
        var pitches = glyphs.Zip(glyphs.Skip(1), (a, b) => b.Position - a.Position).Order().ToList();
        return pitches[pitches.Count / 2] * 2.4f;
    }

    private static IEnumerable<TextLine> Split(PixelRect box, Recognition line)
    {
        var glyphs = line.Glyphs;
        float labelGap = LabelGap(line);
        for (int start = 0, i = 1; i <= glyphs.Count; i++)
        {
            if (i < glyphs.Count && glyphs[i].Position - glyphs[i - 1].Position < labelGap) continue;
            var part = new Recognition([.. glyphs.Skip(start).Take(i - start)], line.Width);
            // The box ends half a line height beyond the outer glyph centres, or at the original edge if that is closer.
            var bounds = PixelRect.FromEdges(
                box.X + (int)(Math.Max(0, glyphs[start].Position - 0.5) * box.Height),
                box.Y,
                Math.Min(box.Right, box.X + (int)Math.Ceiling((glyphs[i - 1].Position + 0.5) * box.Height)),
                box.Bottom);
            if (start == 0 && i == glyphs.Count && line.MaxGap < labelGap) bounds = box;
            yield return new TextLine(part.Text, part.Confidence, bounds, Scripts.Dominant(part.Text));
            start = i;
        }
    }

    public void Dispose()
    {
        _detector.Dispose();
        _main.Dispose();
        _korean.Dispose();
        _options.Dispose();
    }
}
