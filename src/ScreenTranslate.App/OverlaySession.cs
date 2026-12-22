using ScreenTranslate.Core;

namespace ScreenTranslate.App;

/// <summary>One "translate this screen" run: from the capture until the overlay is closed.</summary>
internal sealed class OverlaySession
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly OverlayWindow _overlay;
    private int _notice;

    public OverlaySession(ScreenTranslator translator)
    {
        var monitor = ScreenCapture.MonitorUnderCursor();
        var image = ScreenCapture.Capture(monitor);
        Native.GetCursorPos(out var cursor);
        _overlay = new OverlayWindow(monitor);
        _overlay.ShowOnMonitor();
        Completion = RunAsync(translator, image, (cursor.X - monitor.X, cursor.Y - monitor.Y));
    }

    /// <summary>Statistics once everything is translated, or null when the run was closed or failed.</summary>
    public Task<TranslationStats?> Completion { get; }

    public TranslatedBlock? Hovered => _overlay.Hovered;

    private async Task<TranslationStats?> RunAsync(ScreenTranslator translator, Core.Imaging.ScreenImage image, (double, double) focus)
    {
        _overlay.SetStatus("번역 중...");
        try
        {
            var stats = await translator.TranslateAsync(image, focus, block => _overlay.Dispatcher.InvokeAsync(() =>
            {
                if (!_cancel.IsCancellationRequested) _overlay.Add(block);
            }), _cancel.Token);
            Log.Write(stats.ToString());
            int shown = stats.FromGlossary + stats.FromCache + stats.FromModel;
            Notify(shown == 0 ? "번역할 글자를 찾지 못했습니다." : $"번역 완료 · {stats.Total.TotalSeconds:F1}초");
            return stats;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e)
        {
            Log.Write(e.ToString());
            if (!_cancel.IsCancellationRequested) _overlay.SetStatus($"번역하지 못했습니다: {e.Message}");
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

    public async Task CloseAsync()
    {
        _cancel.Cancel();
        _overlay.Close();
        await Completion;
    }
}
