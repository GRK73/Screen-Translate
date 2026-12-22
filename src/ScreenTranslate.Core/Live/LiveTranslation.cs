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
    // Reading is given up when this much of the text has changed again meanwhile.
    private const double Outdated = 0.25;
    private const int IdleCheck = 100, BusyCheck = 5;

    private readonly OcrEngine _ocr;
    private readonly Glossary _glossary;
    private readonly ITranslator _translator;
    private readonly ConcurrentDictionary<string, string> _cache;
    private readonly Func<(double X, double Y)> _focus;
    private readonly double _displayScale;
    private readonly BlockChange _onChange;
    private readonly CancellationToken _cancellation;

    private readonly Lock _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TextChangeDetector _detector;
    private readonly ScreenImage _snapshot;
    private readonly HashSet<string> _inProgress = [];
    private List<Entry> _entries = [];
    private List<TextLine> _lines = [];
    private Task _reading = Task.CompletedTask, _translating = Task.CompletedTask;
    private List<ChangedArea> _beingRead = [];
    private CancellationTokenSource _readCancel = new();
    private bool _isStarted, _isReading, _isTranslating;
    private Exception? _failure;

    private readonly TaskCompletionSource<TranslationStats> _firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _detectTime, _recognizeTime, _modelStart;
    private TimeSpan? _firstShown;
    private int _fromGlossary, _fromCache, _fromModel;
    private int _frames, _textChanges, _reads;
    private TimeSpan _compareTime;

    internal LiveTranslation(OcrEngine ocr, Glossary glossary, ITranslator translator, ConcurrentDictionary<string, string> cache,
        int width, int height, double displayScale, Func<(double X, double Y)> focus, BlockChange onChange,
        CancellationToken cancellation)
    {
        (_ocr, _glossary, _translator, _cache) = (ocr, glossary, translator, cache);
        (_displayScale, _focus, _onChange, _cancellation) = (displayScale, focus, onChange, cancellation);
        Frame = new ScreenImage(width, height, new byte[width * height * 4]);
        _snapshot = new ScreenImage(width, height, new byte[width * height * 4]);
        _detector = new TextChangeDetector(width, height);
        cancellation.Register(() => _firstPass.TrySetCanceled(cancellation));
    }

    /// <summary>The current screen content. Written by the capture side between calls to <see cref="Update"/>.</summary>
    public ScreenImage Frame { get; }

    /// <summary>Completes when everything that was on the screen at the start is translated.</summary>
    public Task<TranslationStats> FirstPass => _firstPass.Task;

    /// <summary>Milliseconds after which <see cref="Update"/> should be called again even if nothing is redrawn.</summary>
    public int NextCheck { get; private set; } = IdleCheck;

    public LiveStats Stats
    {
        get
        {
            lock (_lock) return new LiveStats(_frames, _textChanges, _reads, _compareTime / Math.Max(1, _frames));
        }
    }

    /// <summary>
    /// Compares the redrawn areas of <see cref="Frame"/> and starts whatever work is due. Has to be called regularly,
    /// also with no areas, because some changes are only read once they have settled.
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

            NextCheck = BusyCheck;
            if (_isReading)
            {
                // Something that never stands still has to be read as it is.
                if (_beingRead.TrueForAll(a => a.IsSettled) && _beingRead.Exists(a => _detector.PendingShare(a.Bounds) >= Outdated)) _readCancel.Cancel();
                return;
            }
            int nextCheck = 0;
            var areas = _isStarted ? _detector.TakeReady(now, out nextCheck) : [new ChangedArea(new PixelRect(0, 0, Frame.Width, Frame.Height), now, true)];
            NextCheck = Math.Clamp(nextCheck, 1, IdleCheck);
            if (areas.Count == 0) return;
            NextCheck = BusyCheck;
            Frame.Pixels.CopyTo(_snapshot.Pixels, 0);
            _isStarted = _isReading = true;
            _reads++;
            _beingRead = areas;
            _readCancel.Dispose();
            _readCancel = CancellationTokenSource.CreateLinkedTokenSource(_cancellation);
            var stop = _readCancel.Token;
            _reading = Task.Run(() => Guard(() => Read(areas, stop)));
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
            if (entry.Shown is not null && _detector.IsPending(entry.Block.Bounds) && !entry.Ink.IsStillThere(Frame.Pixels)) Hide(entry);
    }

    private Task Read(List<ChangedArea> changed, CancellationToken stop)
    {
        try
        {
            Read(changed.ConvertAll(a => a.Bounds), stop);
        }
        catch (OperationCanceledException) when (!_cancellation.IsCancellationRequested)
        {
            // The screen moved on; start again as soon as it stands still.
            lock (_lock)
            {
                foreach (var area in changed) _detector.Return(area);
                _isReading = false;
            }
        }
        return Task.CompletedTask;
    }

    private void Read(List<PixelRect> changed, CancellationToken stop)
    {
        var areas = Expand(changed, _lines, Frame.Width, Frame.Height);
        var lines = new List<TextLine>(_lines);
        var focus = _focus();
        foreach (var area in areas)
        {
            bool everything = area.Width == Frame.Width && area.Height == Frame.Height;
            var result = _ocr.Read(everything ? _snapshot : _snapshot.Crop(area), _displayScale, (focus.X - area.X, focus.Y - area.Y),
                group => ShowEarly(group.ConvertAll(l => l with { Bounds = l.Bounds.Offset(area.X, area.Y) }), areas), stop);
            if (!_firstPass.Task.IsCompleted && everything) (_detectTime, _recognizeTime) = (result.DetectTime, result.RecognizeTime);
            lines.RemoveAll(l => l.Bounds.Overlaps(area));
            lines.AddRange(result.Lines.Select(l => l with { Bounds = l.Bounds.Offset(area.X, area.Y) }));
        }

        List<Entry> old;
        lock (_lock) old = [.. _entries];
        var entries = BlockBuilder.Build(lines).ConvertAll(block => Describe(block, areas, old));

        lock (_lock)
        {
            var kept = entries.ToHashSet();
            foreach (var entry in _entries)
                if (!kept.Contains(entry)) Hide(entry);
            _lines = lines;
            _entries = entries;
            _detector.SetText(lines.Select(l => l.Bounds), entries.Select(e => e.Block.Bounds));
            foreach (var entry in entries)
            {
                if (entry.Fixed is not null) _fromGlossary++;
                else if (entry.IsFromCache) _fromCache++;
                Show(entry);
            }
            _isReading = false;
            StartTranslating();
        }
    }

    /// <summary>Shows and translates paragraphs that are read completely while the rest is still being read.</summary>
    private void ShowEarly(List<TextLine> lines, List<PixelRect> areas)
    {
        List<Entry> old;
        lock (_lock) old = [.. _entries];
        var entries = BlockBuilder.Build(lines).ConvertAll(block => Describe(block, areas, old));
        if (entries.Count == 0) return;
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                if (!_entries.Contains(entry))
                {
                    foreach (var other in _entries.FindAll(e => e.Block.Bounds.Overlaps(entry.Block.Bounds)))
                    {
                        Hide(other);
                        _entries.Remove(other);
                    }
                    _entries.Add(entry);
                }
                Show(entry);
            }
            StartTranslating();
        }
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
        // The next message may be what tells that a box is a chat bubble and not a button.
        if (known is { Centred: true } && !Surroundings.IsCentred(_snapshot, block, known.Appearance.Background)) known = null;
        if (known is not null && !areas.Exists(a => a.Overlaps(block.Bounds))) return known;
        var appearance = Appearance.Sample(_snapshot, block);
        var letters = appearance.Locate(_snapshot, block);
        if (known is not null && known.Appearance.IsNear(appearance) && known.Letters.IsNear(letters)) return known;
        bool centred = Surroundings.IsCentred(_snapshot, block, appearance.Background);
        return new Entry(block, Surroundings.WithTails(_snapshot, block, appearance.Background), letters, appearance, centred,
            new InkProbe(_snapshot, block, appearance.Foreground), _glossary.Find(block.Text), _cache.ContainsKey(block.Text),
            Surroundings.FreeSpace(_snapshot, block, appearance.Background, centred, -1),
            Surroundings.FreeSpace(_snapshot, block, appearance.Background, centred, 1),
            Surroundings.FreeVertical(_snapshot, block, appearance.Background));
    }

    private void Hide(Entry entry)
    {
        if (entry.Shown is not { } shown) return;
        entry.Shown = null;
        _onChange(shown, null);
    }

    /// <summary>Shows the finished translation, if there is one.</summary>
    private void Show(Entry entry)
    {
        if (entry.Shown is { IsComplete: true }) return;
        if ((entry.Fixed ?? _cache.GetValueOrDefault(entry.Block.Text)) is { } korean) Show(entry, korean, true);
    }

    private void Show(Entry entry, string korean, bool isComplete)
    {
        string text = entry.Block.Text;
        // Names and codes often come back unchanged; covering them would only blur the screen.
        if (korean.Length == 0 || string.Equals(korean, text, StringComparison.OrdinalIgnoreCase))
        {
            if (isComplete) Hide(entry);
            return;
        }
        // The screen may have moved on while this was being read or translated.
        if (!entry.Ink.IsStillThere(Frame.Pixels)) return;
        var previous = entry.Shown;
        entry.Shown = new TranslatedBlock(text, korean, isComplete, entry.Cover, entry.Letters, entry.Centred,
            entry.FreeLeft, entry.FreeRight, entry.FreeVertical, entry.Appearance,
            entry.Fixed is not null ? TranslationSource.Glossary : entry.IsFromCache ? TranslationSource.Cache : TranslationSource.Model);
        _firstShown ??= _clock.Elapsed;
        _onChange(previous, entry.Shown);
    }

    /// <summary>The most urgent text that still needs the model and is still on the screen.</summary>
    internal string? NextText()
    {
        var focus = _focus();
        lock (_lock) return _entries
            .Where(e => e.Fixed is null && !_cache.ContainsKey(e.Block.Text) && !_inProgress.Contains(e.Block.Text))
            .OrderBy(e => e.Block.Bounds.DistanceTo(focus))
            .FirstOrDefault(e => e.Ink.IsStillThere(Frame.Pixels))?.Block.Text;
    }

    private void StartTranslating()
    {
        if (_isTranslating) return;
        _isTranslating = true;
        if (_modelStart == default) _modelStart = _clock.Elapsed;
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
                    // Reading starts another round when it is done.
                    if (_isReading) return;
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
            }, (text, korean, isComplete) =>
            {
                lock (_lock)
                {
                    if (isComplete)
                    {
                        _cache[text] = korean;
                        _inProgress.Remove(text);
                        _fromModel++;
                    }
                    bool isVisible = false;
                    foreach (var entry in _entries)
                    {
                        if (entry.Block.Text != text) continue;
                        Show(entry, korean, isComplete);
                        isVisible |= entry.Ink.IsStillThere(Frame.Pixels);
                    }
                    if (isComplete || isVisible || NextText() is null) return true;
                    // Scrolled away while other text is waiting.
                    _inProgress.Remove(text);
                    return false;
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

    private sealed class Entry(TextBlock block, PixelRect cover, LetterPosition letters, Appearance appearance, bool centred, InkProbe ink, string? fixedText, bool isFromCache, int freeLeft, int freeRight, int freeVertical)
    {
        public TextBlock Block { get; } = block;
        /// <summary>What the translation has to hide.</summary>
        public PixelRect Cover { get; } = cover;
        public LetterPosition Letters { get; } = letters;
        public Appearance Appearance { get; } = appearance;
        public bool Centred { get; } = centred;
        public InkProbe Ink { get; } = ink;
        /// <summary>Translation from the glossary.</summary>
        public string? Fixed { get; } = fixedText;
        public bool IsFromCache { get; } = isFromCache;
        public int FreeLeft { get; } = freeLeft;
        public int FreeRight { get; } = freeRight;
        public int FreeVertical { get; } = freeVertical;
        public TranslatedBlock? Shown { get; set; }
    }
}
