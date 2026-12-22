using System.Collections.Concurrent;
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

    private readonly TextDetector _detector;
    private readonly TextRecognizer _main;
    private readonly TextRecognizer _korean;

    public OcrEngine(string modelRoot)
    {
        _detector = new TextDetector(Path.Combine(modelRoot, ModelCatalog.Detector, "inference.onnx"));
        _main = new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.MainRecognizer));
        _korean = new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.KoreanRecognizer));
    }

    internal static InferenceSession CreateSession(string model, int threads)
    {
        using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, IntraOpNumThreads = threads };
        // By default idle threads keep spinning for a while, which takes cores from whatever runs next.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return new InferenceSession(model, options);
    }

    /// <summary>Lines read at the same time, chosen by speed.</summary>
    public int LinesAtOnce { get; private set; } = Cpu.PhysicalCores;

    /// <summary>Runs everything once, because the first run of each model takes several times as long.</summary>
    public void WarmUp()
    {
        var noise = new ScreenImage(640, 384, new byte[640 * 384 * 4]);
        new Random(1).NextBytes(noise.Pixels);
        _detector.Detect(noise);
        foreach (var recognizer in new[] { _main, _korean })
        {
            ReadLines(recognizer, Environment.ProcessorCount, 0);
            recognizer.Recognize(noise, new PixelRect(0, 340, 300, 24), alone: true);
        }

        if (Cpu.ThreadChoices.Count == 1) return;
        var best = TimeSpan.MaxValue;
        int offset = 1;
        for (int round = 0; round < 2; round++)
            foreach (int threads in Cpu.ThreadChoices)
            {
                long start = Stopwatch.GetTimestamp();
                ReadLines(_main, threads, offset++);
                var time = Stopwatch.GetElapsedTime(start);
                if (time < best) (best, LinesAtOnce) = (time, threads);
            }

        // Another offset gives other pixels, so that no line is remembered from before.
        void ReadLines(TextRecognizer recognizer, int threads, int offset) =>
            Parallel.For(0, Environment.ProcessorCount * 4, new ParallelOptions { MaxDegreeOfParallelism = threads },
                i => recognizer.Recognize(noise, new PixelRect(offset, i * 5 % 350, 400, 24), alone: false));
    }

    /// <param name="displayScale">Windows display scaling, 1.5 for 150 %.</param>
    /// <param name="focus">Lines closest to this point are read first.</param>
    /// <param name="onGroup">
    /// Receives lines as soon as all others that could belong to the same paragraph are read as well. Called on
    /// several threads at once.
    /// </param>
    public OcrResult Read(ScreenImage image, double displayScale = 1, (double X, double Y) focus = default,
        Action<List<TextLine>>? onGroup = null, CancellationToken cancellation = default)
    {
        using var run = new RunOptions();
        using var stop = cancellation.Register(() => run.Terminate = true);
        try
        {
            var clock = Stopwatch.StartNew();
            var boxes = _detector.Detect(image, displayScale, run);
            var detectTime = clock.Elapsed;
            cancellation.ThrowIfCancellationRequested();

            clock.Restart();
            var lines = new List<TextLine>[boxes.Count];
            var groups = Neighbours(boxes).ConvertAll(g => new Group(g, g.Count)).OrderBy(g => g.Boxes.Min(i => boxes[i].DistanceTo(focus))).ToList();
            var work = groups.SelectMany(g => g.Boxes.Select(i => (Group: g, Box: i)));
            if (boxes.Count <= Math.Max(1, Cpu.PhysicalCores / 4))
                foreach (var (group, box) in work) ReadLine(group, box, alone: true);
            else
                Parallel.ForEach(Partitioner.Create(work, EnumerablePartitionerOptions.NoBuffering),
                    new ParallelOptions { MaxDegreeOfParallelism = LinesAtOnce, CancellationToken = cancellation },
                    w => ReadLine(w.Group, w.Box, alone: false));
            return new OcrResult([.. lines.SelectMany(l => l)], boxes.Count, detectTime, clock.Elapsed);

            void ReadLine(Group group, int box, bool alone)
            {
                lines[box] = this.ReadLine(image, boxes[box], alone, run);
                if (Interlocked.Decrement(ref group.Unread) == 0) onGroup?.Invoke([.. group.Boxes.SelectMany(i => lines[i])]);
            }
        }
        catch (Exception e) when (cancellation.IsCancellationRequested && e is OnnxRuntimeException or AggregateException)
        {
            throw new OperationCanceledException(cancellation);
        }
    }

    private List<TextLine> ReadLine(ScreenImage image, PixelRect box, bool alone, RunOptions run)
    {
        var result = _main.Recognize(image, box, alone, run);
        if (result.Confidence < MainAccept || result.MaxGap > SuspiciousGap)
        {
            var korean = _korean.Recognize(image, box, alone, run);
            if (korean.Confidence >= KoreanAccept && Scripts.Count(korean.Text, Script.Hangul) > 0) result = korean;
        }
        return [.. Split(box, result).Where(l => l.Text.Length > 0 && l.Confidence >= MinimumConfidence)];
    }

    /// <summary>Groups boxes that are close enough above each other to be lines of one paragraph.</summary>
    private static List<List<int>> Neighbours(List<PixelRect> boxes)
    {
        var parent = Enumerable.Range(0, boxes.Count).ToArray();
        for (int i = 0; i < boxes.Count; i++)
        for (int k = 0; k < i; k++)
        {
            PixelRect a = boxes[i], b = boxes[k];
            int gap = Math.Max(a.Y, b.Y) - Math.Min(a.Bottom, b.Bottom);
            // A little more generous than BlockBuilder, which decides in the end.
            if (gap <= (a.Height + b.Height) * 0.3 && a.HorizontalOverlap(b) > 0) parent[Root(i)] = Root(k);
        }
        return [.. Enumerable.Range(0, boxes.Count).GroupBy(Root).Select(g => g.ToList())];

        int Root(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
    }

    private sealed class Group(List<int> boxes, int unread)
    {
        public readonly List<int> Boxes = boxes;
        public int Unread = unread;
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
    }
}
