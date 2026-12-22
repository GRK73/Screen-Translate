using System.Diagnostics;
using ScreenTranslate.Core.Imaging;

namespace ScreenTranslate.App;

/// <summary>Delivers the content of one monitor as it changes.</summary>
internal interface IScreenSource : IDisposable
{
    string Name { get; }

    /// <summary>What the last delivery took, not counting the wait for a change.</summary>
    TimeSpan LastCopyTime { get; }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> milliseconds for something to be redrawn, copies just that into
    /// <paramref name="frame"/> and returns where it was. The first call always delivers the whole screen.
    /// </summary>
    IReadOnlyList<PixelRect> Next(ScreenImage frame, int timeout);
}

internal static class ScreenSource
{
    /// <summary>
    /// Desktop Duplication where Windows offers it. Remote desktop sessions, rotated monitors and programs in
    /// exclusive control of the screen do not support it; GDI covers those.
    /// </summary>
    public static IScreenSource Open(PixelRect monitor)
    {
        try
        {
            if (DesktopDuplicationSource.TryOpen(monitor) is { } source) return source;
            Log.Write("Desktop Duplication: monitor not found or rotated");
        }
        catch (SharpGen.Runtime.SharpGenException e)
        {
            Log.Write($"Desktop Duplication not available: {e.Message}");
        }
        return new GdiSource(monitor);
    }
}

/// <summary>Copies the whole monitor ten times a second.</summary>
internal sealed class GdiSource(PixelRect monitor) : IScreenSource
{
    private const int Interval = 100;
    private long _next;

    public string Name => "GDI";
    public TimeSpan LastCopyTime { get; private set; }

    public IReadOnlyList<PixelRect> Next(ScreenImage frame, int timeout)
    {
        long wait = _next - Environment.TickCount64;
        if (wait > timeout)
        {
            Thread.Sleep(timeout);
            return [];
        }
        if (wait > 0) Thread.Sleep((int)wait);
        _next = Environment.TickCount64 + Interval;
        long start = Stopwatch.GetTimestamp();
        ScreenCapture.CaptureInto(monitor, frame);
        LastCopyTime = Stopwatch.GetElapsedTime(start);
        return [new PixelRect(0, 0, monitor.Width, monitor.Height)];
    }

    public void Dispose() { }
}
