using System.Collections.Concurrent;
using System.Diagnostics;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Core.Live;

/// <param name="Frames">Screen updates received.</param>
/// <param name="TextChanges">Updates in which a text area had changed.</param>
/// <param name="Reads">Times part of the screen was read, the first full pass included.</param>
/// <param name="CompareTime">Average time spent comparing hashes per update.</param>
public sealed record LiveStats(int Frames, int TextChanges, int Reads, TimeSpan CompareTime);

/// <summary>
/// Keeps the translations of one screen up to date. The capture side writes into <see cref="Frame"/> and reports what
/// was redrawn; only text areas that changed are read again, and only sentences not seen before are translated.
/// </summary>
public sealed class LiveTranslation
{
    // Small areas are read with some surroundings, which the text detector needs to work well.
    private const int Margin = 8, MinimumReadWidth = 320, MinimumReadHeight = 96;

    private readonly OcrEngine _ocr;
    private readonly Glossary _glossary;
    private readonly ITranslator _translator;
    private readonly ConcurrentDictionary<string, string> _cache;
    private readonly Func<(double X, double Y)> _focus;
    private readonly Action<TranslatedBlock> _onShow, _onHide;
    private readonly CancellationToken _cancellation;

    private readonly Lock _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TextChangeDetector _detector;
    private readonly ScreenImage _snapshot;
    private readonly HashSet<string> _inProgress = [];
    private List<Entry> _entries = [];
    private List<TextLine> _lines = [];
    private Task _reading = Task.CompletedTask, _translating = Task.CompletedTask;
    private bool _isReading, _isTranslating;
    private Exception? _failure;

    private readonly TaskCompletionSource<TranslationStats> _firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _detectTime, _recognizeTime, _modelStart;
    private TimeSpan? _firstShown;
    private int _fromGlossary, _fromCache, _fromModel;
    private int _frames, _textChanges, _reads;
    private TimeSpan _compareTime;

    internal LiveTranslation(OcrEngine ocr, Glossary glossary, ITranslator translator, ConcurrentDictionary<string, string> cache,
        int width, int height, Func<(double X, double Y)> focus, Action<TranslatedBlock> onShow, Action<TranslatedBlock> onHide,
        CancellationToken cancellation)
    {
        (_ocr, _glossary, _translator, _cache) = (ocr, glossary, translator, cache);
        (_focus, _onShow, _onHide, _cancellation) = (focus, onShow, onHide, cancellation);
        Frame = new ScreenImage(width, height, new byte[width * height * 4]);
        _snapshot = new ScreenImage(width, height, new byte[width * height * 4]);
        _detector = new TextChangeDetector(width, height);
        cancellation.Register(() => _firstPass.TrySetCanceled(cancellation));
    }

    /// <summary>The current screen content. Written by the capture side between calls to <see cref="Update"/>.</summary>
    public ScreenImage Frame { get; }

    /// <summary>Completes when everything that was on the screen at the start is translated.</summary>
    public Task<TranslationStats> FirstPass => _firstPass.Task;

    public LiveStats Stats
    {
        get
        {
            lock (_lock) return new LiveStats(_frames, _textChanges, _reads, _compareTime / Math.Max(1, _frames));
        }
    }

    /// <summary>
    /// Compares the redrawn areas of <see cref="Frame"/> and starts whatever work is due. Has to be called regularly,
    /// also with no areas, because changes are only read once they have settled.
    /// </summary>
    public void Update(IReadOnlyList<PixelRect> redrawn)
    {
        lock (_lock)
        {
            if (_failure is not null) throw new InvalidOperationException(_failure.Message, _failure);
            if (_cancellation.IsCancellationRequested) return;

            long now = _clock.ElapsedMilliseconds;
            if (redrawn.Count > 0)
            {
                long start = Stopwatch.GetTimestamp();
                bool changed = false;
                foreach (var area in redrawn) changed |= _detector.Update(Frame.Pixels, area, now);
                _compareTime += Stopwatch.GetElapsedTime(start);
                _frames++;
                if (changed)
                {
                    _textChanges++;
                    HideVanished();
                }
            }

            if (_isReading) return;
            List<PixelRect> areas = _reads == 0 ? [new PixelRect(0, 0, Frame.Width, Frame.Height)] : _detector.TakeReady(now);
            if (areas.Count == 0) return;
            Frame.Pixels.CopyTo(_snapshot.Pixels, 0);
            _isReading = true;
            _reads++;
            _reading = Task.Run(() => Guard(() => Read(areas)));
        }
    }

    /// <summary>Waits until no work is running any more. Cancel first.</summary>
    public async Task StopAsync()
    {
        Task reading, translating;
        lock (_lock) (reading, translating) = (_reading, _translating);
        await reading;
        lock (_lock) translating = _translating;
        await translating;
    }

    private void HideVanished()
    {
        foreach (var entry in _entries)
            if (entry.Shown is { } shown && _detector.IsPending(entry.Block.Bounds) && !entry.Ink.IsStillThere(Frame.Pixels))
            {
                entry.Shown = null;
                _onHide(shown);
            }
    }

    private Task Read(List<PixelRect> changed)
    {
        var areas = Expand(changed, _lines, Frame.Width, Frame.Height);
        var lines = new List<TextLine>(_lines);
        foreach (var area in areas)
        {
            bool everything = area.Width == Frame.Width && area.Height == Frame.Height;
            var result = _ocr.Read(everything ? _snapshot : _snapshot.Crop(area), _cancellation);
            if (!_firstPass.Task.IsCompleted && _reads == 1) (_detectTime, _recognizeTime) = (result.DetectTime, result.RecognizeTime);
            lines.RemoveAll(l => l.Bounds.Overlaps(area));
            lines.AddRange(result.Lines.Select(l => l with { Bounds = l.Bounds.Offset(area.X, area.Y) }));
        }

        var focus = _focus();
        var old = _entries;
        var entries = BlockBuilder.Build(lines).OrderBy(b => b.Bounds.DistanceTo(focus))
            .AsParallel().AsOrdered().Select(block => Describe(block, areas, old)).ToList();

        lock (_lock)
        {
            var kept = entries.ToHashSet();
            foreach (var entry in old)
                if (!kept.Contains(entry) && entry.Shown is { } shown) _onHide(shown);
            _lines = lines;
            _entries = entries;
            _detector.SetText(lines.Select(l => l.Bounds), entries.Select(e => e.Block.Bounds));
            foreach (var entry in entries)
            {
                if (entry.Fixed is not null) _fromGlossary++;
                else if (_cache.ContainsKey(entry.Block.Text)) _fromCache++;
                Show(entry);
            }
            _isReading = false;
            StartTranslating();
        }
        return Task.CompletedTask;
    }

    /// <summary>Widens changed areas until no known line is cut and joins the ones that then overlap.</summary>
    internal static List<PixelRect> Expand(List<PixelRect> changed, List<TextLine> lines, int width, int height)
    {
        var areas = changed.ConvertAll(a =>
        {
            int x = Math.Max(Margin, (MinimumReadWidth - a.Width) / 2), y = Math.Max(Margin, (MinimumReadHeight - a.Height) / 2);
            return PixelRect.FromEdges(a.X - x, a.Y - y, a.Right + x, a.Bottom + y).Clamp(width, height);
        });
        for (bool grew = true; grew;)
        {
            grew = false;
            for (int i = 0; i < areas.Count; i++)
            {
                foreach (var line in lines)
                {
                    if (!areas[i].Overlaps(line.Bounds)) continue;
                    var wider = areas[i].Union(line.Bounds);
                    grew |= wider != areas[i];
                    areas[i] = wider;
                }
                for (int k = areas.Count - 1; k > i; k--)
                {
                    if (!areas[i].Overlaps(areas[k])) continue;
                    areas[i] = areas[i].Union(areas[k]);
                    areas.RemoveAt(k);
                    grew = true;
                }
            }
        }
        return areas;
    }

    /// <summary>Returns the existing entry when the block still looks the same, so its translation does not flicker.</summary>
    private Entry Describe(TextBlock block, List<PixelRect> areas, List<Entry> old)
    {
        var known = old.Find(e => e.Block.Text == block.Text && e.Block.Bounds.IsNear(block.Bounds, 4));
        if (known is not null && !areas.Exists(a => a.Overlaps(block.Bounds))) return known;
        var appearance = Appearance.Sample(_snapshot, block);
        if (known is not null && known.Appearance.IsNear(appearance)) return known;
        return new Entry(block, appearance, new InkProbe(_snapshot, block, appearance.Foreground), _glossary.Find(block.Text),
            Surroundings.FreeSpace(_snapshot, block, appearance.Background, -1),
            Surroundings.FreeSpace(_snapshot, block, appearance.Background, 1),
            Surroundings.FreeVertical(_snapshot, block, appearance.Background));
    }

    private void Show(Entry entry, TranslationSource source = TranslationSource.Cache)
    {
        if (entry.Shown is not null) return;
        string text = entry.Block.Text;
        string? korean = entry.Fixed ?? _cache.GetValueOrDefault(text);
        // Names and codes often come back unchanged; covering them would only blur the screen.
        if (string.IsNullOrEmpty(korean) || string.Equals(korean, text, StringComparison.OrdinalIgnoreCase)) return;
        // The screen may have moved on while this was being read or translated.
        if (!entry.Ink.IsStillThere(Frame.Pixels)) return;
        entry.Shown = new TranslatedBlock(text, korean, entry.Block.Bounds, Surroundings.IsCentred(entry.Block),
            entry.FreeLeft, entry.FreeRight, entry.FreeVertical, entry.Appearance,
            entry.Fixed is not null ? TranslationSource.Glossary : source);
        _firstShown ??= _clock.Elapsed;
        _onShow(entry.Shown);
    }

    /// <summary>The most urgent text that still needs the model and is still on the screen.</summary>
    private string? NextText()
    {
        var focus = _focus();
        return _entries
            .Where(e => e.Fixed is null && !_cache.ContainsKey(e.Block.Text) && !_inProgress.Contains(e.Block.Text))
            .OrderBy(e => e.Block.Bounds.DistanceTo(focus))
            .FirstOrDefault(e => e.Ink.IsStillThere(Frame.Pixels))?.Block.Text;
    }

    private void StartTranslating()
    {
        if (_isTranslating) return;
        _isTranslating = true;
        _modelStart = _clock.Elapsed;
        _translating = Task.Run(() => Guard(Translate));
    }

    private async Task Translate()
    {
        while (true)
        {
            lock (_lock)
            {
                _inProgress.Clear();
                if (NextText() is null)
                {
                    _isTranslating = false;
                    _firstPass.TrySetResult(new TranslationStats(_detectTime, _recognizeTime, _firstShown ?? _clock.Elapsed, _clock.Elapsed,
                        _fromGlossary, _fromCache, _fromModel, _clock.Elapsed - _modelStart));
                    return;
                }
            }
            await _translator.TranslateAsync(() =>
            {
                lock (_lock)
                {
                    var text = NextText();
                    if (text is not null) _inProgress.Add(text);
                    return text;
                }
            }, (text, korean) =>
            {
                lock (_lock)
                {
                    _cache[text] = korean;
                    _inProgress.Remove(text);
                    _fromModel++;
                    foreach (var entry in _entries)
                        if (entry.Block.Text == text) Show(entry, TranslationSource.Model);
                }
            }, _cancellation);
        }
    }

    private async Task Guard(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested) { }
        catch (Exception e)
        {
            lock (_lock) _failure = e;
            _firstPass.TrySetException(e);
        }
    }

    private sealed class Entry(TextBlock block, Appearance appearance, InkProbe ink, string? fixedText, int freeLeft, int freeRight, int freeVertical)
    {
        public TextBlock Block { get; } = block;
        public Appearance Appearance { get; } = appearance;
        public InkProbe Ink { get; } = ink;
        /// <summary>Translation from the glossary.</summary>
        public string? Fixed { get; } = fixedText;
        public int FreeLeft { get; } = freeLeft;
        public int FreeRight { get; } = freeRight;
        public int FreeVertical { get; } = freeVertical;
        public TranslatedBlock? Shown { get; set; }
    }
}
