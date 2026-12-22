using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenTranslate.Core.Models;

namespace ScreenTranslate.App;

/// <summary>
/// End-to-end check for the build server: shows a picture on the real desktop, runs the normal capture, translation
/// and overlay on it, saves a screenshot of the result and exits with 0 when text was translated.
/// </summary>
internal static class SmokeTest
{
    public static async void Run(string picture, string result, string models)
    {
        int exitCode = 1;
        try
        {
            using var engine = new Engine(models);
            await engine.LoadAsync(ModelCatalog.DefaultTranslation, true, new Progress<DownloadProgress>(), () => { }, default);
            Log.Write($"Engine ready, GPU: {engine.OnGpu}");

            var bitmap = new BitmapImage(new Uri(Path.GetFullPath(picture)));
            var stage = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, Background = Brushes.Black,
                Content = new Image { Source = bitmap, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
            };
            stage.Show();
            var monitor = ScreenCapture.MonitorUnderCursor();
            Native.SetWindowPos(new WindowInteropHelper(stage).Handle, Native.HwndTopmost, monitor.X, monitor.Y, monitor.Width, monitor.Height, Native.SwpShowWindow);
            await Task.Delay(1500);

            // Switched off while the model is writing and on again, the translation has to start over cleanly.
            var interrupted = new OverlaySession(engine.Translator!);
            await Until("First sentence of the model", () => interrupted.Shown.Any(b => b.Source == Core.TranslationSource.Model));
            await interrupted.CloseAsync();

            var session = new OverlaySession(engine.Translator!);
            var stats = await session.Completion;
            bool followed = await FollowsChangesAsync(session, stage);
            await session.FreezeAsync();
            await Task.Delay(1000);
            Save(ScreenCapture.Capture(monitor), result);
            foreach (var block in session.Shown) Log.Write($"{(block.Centred ? "Centred" : "Left")} {block.Bounds.X},{block.Bounds.Y}: {block.Original} => {block.Korean}");
            await session.CloseAsync();
            Log.Write($"Monitor {monitor}");
            if (stats is { FromModel: > 0 })
            {
                Log.Write(MainWindow.Describe(stats));
                exitCode = followed ? 0 : 2;
            }
        }
        catch (Exception e)
        {
            Log.Write(e.ToString());
        }
        Application.Current.Shutdown(exitCode);
    }

    /// <summary>Changes the picture while the translation is on and checks what is read again.</summary>
    private static async Task<bool> FollowsChangesAsync(OverlaySession session, Window stage)
    {
        await Task.Delay(1500);
        int reads = session.Stats.Reads;
        await Task.Delay(2000);
        Log.Write($"Unchanged screen for 2 s: {session.Stats.Reads - reads} reads");
        bool quiet = session.Stats.Reads == reads;

        var picture = (UIElement)stage.Content;
        stage.Content = null;
        var text = new TextBlock
        {
            Text = "Save changes", FontSize = 20, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(890, 158, 0, 0),
        };
        var grid = new Grid();
        grid.Children.Add(picture);
        stage.Content = grid;
        await Task.Delay(2500);

        grid.Children.Add(text);
        bool appeared = await Until("New text translated", () => session.Shown.Any(b => b.Original == "Save changes"));
        grid.Children.Remove(text);
        bool vanished = await Until("Removed text hidden", () => session.Shown.All(b => b.Original != "Save changes"));
        Log.Write(session.Stats.ToString());
        return quiet && appeared && vanished;
    }

    private static async Task<bool> Until(string what, Func<bool> condition)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 8000) await Task.Delay(5);
        Log.Write($"{what}: {(condition() ? $"after {clock.ElapsedMilliseconds} ms" : "never")}");
        return condition();
    }

    private static void Save(Core.Imaging.ScreenImage image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgr32, null, image.Pixels, image.Width * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
