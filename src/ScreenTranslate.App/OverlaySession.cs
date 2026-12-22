using System.Diagnostics;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Live;

namespace ScreenTranslate.App;

/// <summary>Translation of one monitor from switching it on until switching it off.</summary>
internal sealed class OverlaySession
{
    // Enough for 120 pictures a second; more often would only cost computing time.
    private const int MinimumInterval = 8;

    private readonly CancellationTokenSource _cancel = new();
    private readonly PixelRect _monitor;
    private readonly OverlayWindow _overlay;
    private readonly LiveTranslation _live;
    private readonly Task _watching;
    private int _notice;

    public OverlaySession(ScreenTranslator translator)
    {
        _monitor = ScreenCapture.MonitorUnderCursor();
        _overlay = new OverlayWindow(_monitor);
        _overlay.SetStatus("번역 중...");
        _live = translator.Start(_monitor.Width, _monitor.Height, ScreenCapture.ScaleUnderCursor(), MousePosition,
            (old, now) => Post(() => _overlay.Replace(old, now)), _cancel.Token);
        _watching = Task.Factory.StartNew(Watch, TaskCreationOptions.LongRunning);
        Completion = ReportAsync();
    }

    /// <summary>Statistics once the initial screen is translated, or null when the run was closed or failed.</summary>
    public Task<TranslationStats?> Completion { get; }

    public TranslatedBlock? Hovered => _overlay.Hovered;

    public IReadOnlyList<TranslatedBlock> Shown => _overlay.Shown;

    public LiveStats Stats => _live.Stats;

    private (double, double) MousePosition()
    {
        Native.GetCursorPos(out var cursor);
        return (cursor.X - _monitor.X, cursor.Y - _monitor.Y);
    }

    private void Post(Action action) => _overlay.Dispatcher.InvokeAsync(() =>
    {
        if (!_cancel.IsCancellationRequested) action();
    });

    private void Watch()
    {
        // Translating on the CPU uses all cores; noticing changes must not wait for that.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        Native.BeginPreciseWaits(1);
        try
        {
            long start = Stopwatch.GetTimestamp();
            using var source = ScreenSource.Open(_monitor);
            var opened = Stopwatch.GetElapsedTime(start);
            var areas = source.Next(_live.Frame, _live.NextCheck);
            Log.Write($"Capture: {source.Name}, opened in {opened.TotalMilliseconds:F1} ms, first image after {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
            _live.Update(areas);
            // Only now, so that the overlay cannot be part of the first image.
            _overlay.Dispatcher.InvokeAsync(() => { if (!_cancel.IsCancellationRequested) _overlay.ShowOnMonitor(); }).Wait();
            // An overlay that shows up in the captured image would be translated again and again.
            if (!_overlay.IsHiddenFromCapture) return;

            int copies = 0;
            var copyTime = TimeSpan.Zero;
            while (!_cancel.IsCancellationRequested)
            {
                long before = Stopwatch.GetTimestamp();
                areas = source.Next(_live.Frame, _live.NextCheck);
                _live.Update(areas);
                if (areas.Count == 0) continue;
                (copies, copyTime) = (copies + 1, copyTime + source.LastCopyTime);
                int rest = Math.Min(_live.NextCheck, MinimumInterval - (int)Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                if (rest > 0) Thread.Sleep(rest);
            }
            Log.Write($"{_live.Stats}, average copy {copyTime.TotalMilliseconds / Math.Max(1, copies):F2} ms");
        }
        catch (Exception e)
        {
            Log.Write(e.ToString());
            Post(() =>
            {
                _overlay.ShowOnMonitor();
                _overlay.SetStatus($"화면 번역이 멈췄습니다: {e.Message}");
            });
        }
        finally
        {
            Native.EndPreciseWaits(1);
        }
    }

    private async Task<TranslationStats?> ReportAsync()
    {
        try
        {
            var stats = await _live.FirstPass;
            Log.Write(stats.ToString());
            int shown = stats.FromGlossary + stats.FromCache + stats.FromModel;
            Notify(shown == 0 ? "번역할 글자를 찾지 못했습니다. 화면이 바뀌면 다시 봅니다." : $"번역 완료 · {stats.Total.TotalSeconds:F1}초");
            return stats;
        }
        catch (Exception)
        {
            // The watching loop reports failures; a closed session has nothing to report.
            return null;
        }
    }

    public void ShowProgress(string message)
    {
        _notice++;
        if (!_cancel.IsCancellationRequested) _overlay.SetStatus(message);
    }

    public async void Notify(string message)
    {
        int notice = ++_notice;
        _overlay.SetStatus(message);
        await Task.Delay(2500);
        if (notice == _notice && !_cancel.IsCancellationRequested) _overlay.SetStatus(null);
    }

    /// <summary>Stops following the screen but leaves the overlay open, now visible to screenshots.</summary>
    public async Task FreezeAsync()
    {
        _cancel.Cancel();
        await _watching;
        await _live.StopAsync();
        _overlay.SetHiddenFromCapture(false);
    }

    public async Task CloseAsync()
    {
        _cancel.Cancel();
        _overlay.Close();
        await _watching;
        await _live.StopAsync();
    }
}
