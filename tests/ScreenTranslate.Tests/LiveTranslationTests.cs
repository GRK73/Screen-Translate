using System.Collections.Concurrent;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Live;
using ScreenTranslate.Core.Translation;
using SkiaSharp;

namespace ScreenTranslate.Tests;

/// <summary>Follows a changing screen with the real OCR and a stand-in for the translation model.</summary>
[Collection("OCR")]
public sealed class LiveTranslationTests : IDisposable
{
    private static readonly PixelRect MenuItem = new(12, 128, 220, 26);   // "Export selected layers"
    private static readonly PixelRect Everything = new(0, 0, 1024, 768);

    private readonly CancellationTokenSource _cancel = new();
    private readonly ConcurrentQueue<string> _translated = new();
    private readonly List<TranslatedBlock> _shown = [];
    private readonly LiveTranslation _live;

    public LiveTranslationTests(OcrTests.Models models)
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "assets", "screen.png")).Copy(SKColorType.Bgra8888);
        _live = new ScreenTranslator(models.Engine, Glossary.LoadDefault(), new Fake(_translated))
            .Start(bitmap.Width, bitmap.Height, () => (0, 0), b => { lock (_shown) _shown.Add(b); }, b => { lock (_shown) Assert.True(_shown.Remove(b)); }, _cancel.Token);
        bitmap.Bytes.CopyTo(_live.Frame.Pixels, 0);
    }

    private List<TranslatedBlock> Shown { get { lock (_shown) return [.. _shown]; } }

    private async Task Settle()
    {
        // Longer than changes need to settle, then until the reading that follows is done.
        for (int i = 0; i < 12; i++) { _live.Update([]); await Task.Delay(20); }
        await _live.StopAsync();
    }

    private void Fill(PixelRect area, byte value)
    {
        for (int y = area.Y; y < area.Bottom; y++) _live.Frame.Pixels.AsSpan((y * 1024 + area.X) * 4, area.Width * 4).Fill(value);
    }

    [Fact]
    public async Task ReadsAgainOnlyWhereTextChanged()
    {
        _live.Update([Everything]);
        await _live.FirstPass;
        int all = Shown.Count;
        Assert.Contains(Shown, b => b.Original == "Export selected layers");
        Assert.Equal(1, _live.Stats.Reads);

        // The same picture again, as after a mouse movement.
        _live.Update([Everything]);
        await Settle();
        Assert.Equal(1, _live.Stats.Reads);

        // The menu item disappears: its translation goes at once, before anything is read.
        var item = _live.Frame.Crop(MenuItem);
        Fill(MenuItem, 45);
        _live.Update([MenuItem]);
        Assert.DoesNotContain(Shown, b => b.Original == "Export selected layers");
        Assert.Equal(all - 1, Shown.Count);
        await Settle();
        Assert.Equal(2, _live.Stats.Reads);
        Assert.Equal(all - 1, Shown.Count);

        // It reappears somewhere else: shown there, without asking the model again.
        int asked = _translated.Count;
        var place = MenuItem with { X = 640, Y = 580 };
        for (int y = 0; y < item.Height; y++)
            item.Pixels.AsSpan(y * item.Width * 4, item.Width * 4).CopyTo(_live.Frame.Pixels.AsSpan(((place.Y + y) * 1024 + place.X) * 4));
        _live.Update([place]);
        await Settle();
        var moved = Assert.Single(Shown, b => b.Original == "Export selected layers");
        Assert.InRange(moved.Bounds.X, 645, 675);
        Assert.InRange(moved.Bounds.Y, 575, 590);
        Assert.Equal(all, Shown.Count);
        Assert.Equal(asked, _translated.Count);
    }

    [Fact]
    public async Task AHighlightKeepsTheTranslationAndUpdatesItsColour()
    {
        _live.Update([Everything]);
        await _live.FirstPass;
        for (int y = MenuItem.Y; y < MenuItem.Bottom; y++)
        for (int x = MenuItem.X; x < MenuItem.Right; x++)
        {
            var pixel = _live.Frame.Pixels.AsSpan((y * 1024 + x) * 4, 3);
            if (pixel[1] < 80) (pixel[0], pixel[1], pixel[2]) = (160, 90, 0);
        }
        _live.Update([MenuItem]);
        Assert.Contains(Shown, b => b.Original == "Export selected layers");
        await Settle();
        var item = Assert.Single(Shown, b => b.Original == "Export selected layers");
        Assert.True(item.Appearance.Background.B > 140);
    }

    public void Dispose() => _cancel.Cancel();

    private sealed class Fake(ConcurrentQueue<string> translated) : ITranslator
    {
        public Task TranslateAsync(Func<string?> next, Action<string, string> onTranslated, CancellationToken cancellation)
        {
            while (next() is { } text)
            {
                translated.Enqueue(text);
                onTranslated(text, "번역 " + translated.Count);
            }
            return Task.CompletedTask;
        }

        public void Dispose() { }
    }
}
