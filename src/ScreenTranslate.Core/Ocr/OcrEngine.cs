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

        var lines = new List<TextLine>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var r = results[i];
            if (r.Text.Length == 0 || r.Confidence < MinimumConfidence) continue;
            // A scrap of text in a long, mostly unread box is an icon, a picture or an unsupported language.
            if (r.MaxGap > 3) continue;
            lines.Add(new TextLine(r.Text, r.Confidence, boxes[i], Scripts.Dominant(r.Text)));
        }
        return new OcrResult(lines, boxes.Count, detectTime, clock.Elapsed);
    }

    public void Dispose()
    {
        _detector.Dispose();
        _main.Dispose();
        _korean.Dispose();
        _options.Dispose();
    }
}
