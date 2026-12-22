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
    private readonly ProcessorChoice _detecting = new(), _reading = new();
    private bool _hasGpu;

    // Read together on the GPU. Text close to the mouse comes first, so the first of these are shown early.
    private const int LinesPerRound = 16;

    /// <param name="useGpu">Whether a graphics card may be used where it is faster. <see cref="WarmUp"/> finds that out.</param>
    public OcrEngine(string modelRoot, bool useGpu = false)
    {
        var gpu = useGpu ? GpuDevice.TryOpen() : null;
        try
        {
            (_detector, _main, _korean) = Load(gpu);
        }
        catch (OnnxRuntimeException e) when (gpu is not null)
        {
            GpuFailure = e.Message;
            gpu = null;
            (_detector, _main, _korean) = Load(null);
        }
        _hasGpu = gpu is not null;
        if (useGpu) GpuFailure ??= GpuDevice.Problem;

        (TextDetector, TextRecognizer, TextRecognizer) Load(GpuDevice? device) => (
            new TextDetector(Path.Combine(modelRoot, ModelCatalog.Detector, "inference.onnx"), device),
            new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.MainRecognizer), device),
            new TextRecognizer(Path.Combine(modelRoot, ModelCatalog.KoreanRecognizer), device));
    }

    /// <summary>For tests: use the GPU without asking whether it is faster.</summary>
    internal bool AlwaysUseGpu { get; set; }

    /// <summary>Why a graphics card that was there is not used, or null.</summary>
    public string? GpuFailure { get; private set; }

    public bool UsesGpu => _hasGpu;

    /// <summary>Raised with the reason when reading stops using the graphics card, possibly on a background thread.</summary>
    public event Action<string>? GpuGivenUp;

    /// <summary>Expected times on each processor, for the log.</summary>
    public string Describe() => !_hasGpu ? $"CPU, {LinesAtOnce} lines at once" + (GpuFailure is null ? "" : $" ({GpuFailure})") :
        $"finding text {_detecting.Describe(Small.Width * Small.Height, Large.Width * Large.Height)}; " +
        $"reading {_reading.Describe(SampleWidth, SampleWidth * ManyLines)}; {LinesAtOnce} lines at once on the CPU";

    internal static InferenceSession CreateSession(string model, int threads)
    {
        using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, IntraOpNumThreads = threads };
        // By default idle threads keep spinning for a while, which takes cores from whatever runs next.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return new InferenceSession(model, options);
    }

    /// <summary>Lines read at the same time, chosen by speed.</summary>
    public int LinesAtOnce { get; private set; } = Cpu.PhysicalCores;

    private static readonly (int Width, int Height) Small = (640, 384), Large = (1920, 1080);
    private const int ManyLines = 32;
    // A line of 400 x 24 pixels becomes 800 x 48 for the model.
    private const int SampleWidth = 800;

    /// <summary>
    /// Runs everything once, because the first run of each model takes several times as long, and finds out what is
    /// fastest on this computer.
    /// </summary>
    public void WarmUp()
    {
        ScreenImage small = Noise(Small.Width, Small.Height), large = Noise(Large.Width, Large.Height);
        int next = 0;
        _detector.Detect(small, 1, useGpu: false);
        foreach (var recognizer in new[] { _main, _korean })
        {
            ReadLines(recognizer, Environment.ProcessorCount);
            ReadOne(recognizer);
        }
        if (Cpu.ThreadChoices.Count > 1)
        {
            var times = Cpu.ThreadChoices.ToDictionary(t => t, _ => double.MaxValue);
            for (int round = 0; round < 2; round++)
                foreach (int threads in Cpu.ThreadChoices) times[threads] = Math.Min(times[threads], Time(() => ReadLines(_main, threads)));
            LinesAtOnce = times.MinBy(t => t.Value).Key;
        }
        if (!_hasGpu) return;

        try
        {
            var cpuDetecting = (Best(() => _detector.Detect(small, 1, false)), Best(() => _detector.Detect(large, 1, false)));
            _detector.Detect(small, 1, true);
            double gpuSmall = Best(() => _detector.Detect(small, 1, true));
            if (gpuSmall > cpuDetecting.Item2 && !AlwaysUseGpu)
            {
                // Windows also offers a graphics card that is only imitated by the CPU.
                GiveUpGpu($"the GPU took {gpuSmall:F0} ms for a small picture");
                return;
            }
            _detector.Detect(large, 1, true);
            _detecting.Set(
                Cost.Through((Area(Small), cpuDetecting.Item1), (Area(Large), cpuDetecting.Item2)),
                Cost.Through((Area(Small), gpuSmall), (Area(Large), Best(() => _detector.Detect(large, 1, true)))));

            foreach (var recognizer in new[] { _main, _korean })
            {
                recognizer.RecognizeOnGpu(large, Lines(1));
                recognizer.RecognizeOnGpu(large, Lines(LinesPerRound));
            }
            _reading.Set(
                Cost.Through((SampleWidth, Best(() => ReadOne(_main))), (SampleWidth * ManyLines, Best(() => ReadLines(_main, LinesAtOnce)))),
                Cost.Through((SampleWidth, Best(() => _main.RecognizeOnGpu(large, Lines(1)))), (SampleWidth * ManyLines, Best(() =>
                {
                    for (int i = 0; i < ManyLines; i += LinesPerRound) _main.RecognizeOnGpu(large, Lines(LinesPerRound));
                }))));
        }
        catch (Exception e) when (e is OnnxRuntimeException)
        {
            GiveUpGpu(e.Message);
        }

        void ReadLines(TextRecognizer recognizer, int threads) =>
            Parallel.ForEach(Lines(ManyLines), new ParallelOptions { MaxDegreeOfParallelism = threads }, line => recognizer.Recognize(large, line, alone: false));

        void ReadOne(TextRecognizer recognizer) => recognizer.Recognize(large, Lines(1)[0], alone: true);

        // Always other places, so that no line is remembered from before.
        List<PixelRect> Lines(int count) =>
            [.. Enumerable.Range(0, count).Select(_ => new PixelRect(next % 1500, next++ * 7 % 1050, SampleWidth / 2, 24))];

        static double Best(Action action) => Math.Min(Time(action), Time(action));

        static double Time(Action action)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        static double Area((int Width, int Height) size) => size.Width * size.Height;

        static ScreenImage Noise(int width, int height)
        {
            var image = new ScreenImage(width, height, new byte[width * height * 4]);
            new Random(1).NextBytes(image.Pixels);
            return image;
        }
    }

    private void GiveUpGpu(string reason)
    {
        GpuFailure = reason;
        _hasGpu = false;
        _detecting.GiveUpGpu();
        _reading.GiveUpGpu();
        GpuGivenUp?.Invoke(reason);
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
            using var urgent = UrgentWork.Cpu.Begin();
            var boxes = Detect(image, displayScale, run, cancellation);
            var detectTime = clock.Elapsed;
            cancellation.ThrowIfCancellationRequested();

            clock.Restart();
            var lines = new List<TextLine>[boxes.Count];
            var groups = Neighbours(boxes).ConvertAll(g => new Group(g, g.Count)).OrderBy(g => g.Boxes.Min(i => boxes[i].DistanceTo(focus))).ToList();
            var work = groups.SelectMany(g => g.Boxes.Select(i => (Group: g, Box: i)));
            var left = work.ToList();
            if (_hasGpu) left = ReadOnGpu(left);
            if (left.Count <= Math.Max(1, Cpu.PhysicalCores / 4))
                foreach (var (group, box) in left) Finish(group, box, ReadLine(image, boxes[box], alone: true, run));
            else
                Parallel.ForEach(Partitioner.Create(left, EnumerablePartitionerOptions.NoBuffering),
                    new ParallelOptions { MaxDegreeOfParallelism = LinesAtOnce, CancellationToken = cancellation },
                    w => Finish(w.Group, w.Box, ReadLine(image, boxes[w.Box], alone: false, run)));
            return new OcrResult([.. lines.SelectMany(l => l)], boxes.Count, detectTime, clock.Elapsed);

            void Finish(Group group, int box, List<TextLine> result)
            {
                lines[box] = result;
                if (Interlocked.Decrement(ref group.Unread) == 0) onGroup?.Invoke([.. group.Boxes.SelectMany(i => lines[i])]);
            }

            // Returns what is left for the CPU: everything when that is faster, or the rest when the GPU fails.
            List<(Group Group, int Box)> ReadOnGpu(List<(Group Group, int Box)> work)
            {
                double units = _main.UnreadWidth(image, boxes);
                if (!AlwaysUseGpu && !_reading.UseGpu(units, Environment.TickCount64)) return work;
                using var urgent = UrgentWork.Gpu.Begin();
                long start = Stopwatch.GetTimestamp();
                int done = 0;
                try
                {
                    foreach (var round in work.Chunk(LinesPerRound))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var results = ReadLinesOnGpu(image, [.. round.Select(w => boxes[w.Box])], run);
                        for (int i = 0; i < round.Length; i++) Finish(round[i].Group, round[i].Box, results[i]);
                        done += round.Length;
                    }
                    _reading.Report(units, Stopwatch.GetElapsedTime(start).TotalMilliseconds, Environment.TickCount64);
                }
                catch (OnnxRuntimeException e) when (!cancellation.IsCancellationRequested)
                {
                    GiveUpGpu(e.Message);
                }
                return work[done..];
            }
        }
        catch (Exception e) when (cancellation.IsCancellationRequested && e is OnnxRuntimeException or AggregateException)
        {
            throw new OperationCanceledException(cancellation);
        }
    }

    private List<PixelRect> Detect(ScreenImage image, double displayScale, RunOptions run, CancellationToken cancellation)
    {
        double units = image.Width * image.Height / Math.Pow(Math.Max(1, displayScale), 2);
        if (!_hasGpu || !AlwaysUseGpu && !_detecting.UseGpu(units, Environment.TickCount64)) return _detector.Detect(image, displayScale, false, run);
        try
        {
            using var urgent = UrgentWork.Gpu.Begin();
            long start = Stopwatch.GetTimestamp();
            var boxes = _detector.Detect(image, displayScale, true, run);
            _detecting.Report(units, Stopwatch.GetElapsedTime(start).TotalMilliseconds, Environment.TickCount64);
            return boxes;
        }
        catch (OnnxRuntimeException e) when (!cancellation.IsCancellationRequested)
        {
            GiveUpGpu(e.Message);
            return _detector.Detect(image, displayScale, false, run);
        }
    }

    private List<TextLine> ReadLine(ScreenImage image, PixelRect box, bool alone, RunOptions run)
    {
        var result = _main.Recognize(image, box, alone, run);
        return ToLines(box, result, IsDoubtful(result) ? _korean.Recognize(image, box, alone, run) : null);
    }

    private List<TextLine>[] ReadLinesOnGpu(ScreenImage image, List<PixelRect> boxes, RunOptions run)
    {
        var results = _main.RecognizeOnGpu(image, boxes, run);
        var doubtful = Enumerable.Range(0, boxes.Count).Where(i => IsDoubtful(results[i])).ToList();
        var korean = new Recognition?[boxes.Count];
        foreach (var (i, result) in doubtful.Zip(_korean.RecognizeOnGpu(image, doubtful.ConvertAll(i => boxes[i]), run))) korean[i] = result;
        return [.. boxes.Select((box, i) => ToLines(box, results[i], korean[i]))];
    }

    private static bool IsDoubtful(Recognition result) => result.Confidence < MainAccept || result.MaxGap > SuspiciousGap;

    /// <param name="korean">What the Korean model made of the line, if it was asked.</param>
    private static List<TextLine> ToLines(PixelRect box, Recognition main, Recognition? korean)
    {
        bool isKorean = korean is not null && korean.Confidence >= KoreanAccept && Scripts.Count(korean.Text, Script.Hangul) > 0;
        return [.. Split(box, isKorean ? korean! : main).Where(l => l.Text.Length > 0 && l.Confidence >= MinimumConfidence)];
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
