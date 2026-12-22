using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Live;

namespace ScreenTranslate.Tests;

public class TextChangeDetectorTests
{
    private const int Width = 640, Height = 320;
    private static readonly PixelRect Everything = new(0, 0, Width, Height);
    private static readonly PixelRect Place = new(64, 32, 96, 16);

    private readonly byte[] _pixels = Enumerable.Repeat((byte)255, Width * Height * 4).ToArray();
    private readonly TextChangeDetector _detector = new(Width, Height);

    public TextChangeDetectorTests() => _detector.Update(_pixels, Everything, 0);

    /// <summary>Thin dark strokes, like letters; another seed is another text.</summary>
    private void Write(PixelRect area, int seed)
    {
        for (int y = area.Y; y < area.Bottom; y++)
        for (int x = area.X; x < area.Right; x++)
            Set(x, y, (byte)((x * 7 + seed * 3) % 5 == 0 ? 20 : 255));
    }

    private void Set(int x, int y, byte value) => _pixels.AsSpan((y * Width + x) * 4, 3).Fill(value);

    [Fact]
    public void NothingHappensWhileTheScreenStaysTheSame()
    {
        Assert.False(_detector.Update(_pixels, Everything, 10));
        Assert.Empty(_detector.TakeReady(1000));
    }

    [Fact]
    public void NewTextIsHandedOnOnceItSettles()
    {
        Write(Place, 1);
        Assert.True(_detector.Update(_pixels, Everything, 10));
        Assert.Empty(_detector.TakeReady(50));
        Assert.Equal(Place, Assert.Single(_detector.TakeReady(200)));
        Assert.Empty(_detector.TakeReady(2000));
    }

    [Fact]
    public void ChangesWithoutTextAreIgnored()
    {
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++) Set(x, y, (byte)(x * 255 / Width));
        Assert.False(_detector.Update(_pixels, Everything, 10));
        Assert.Empty(_detector.TakeReady(1000));
    }

    [Fact]
    public void DisappearingTextIsNoticed()
    {
        Write(Place, 1);
        _detector.Update(_pixels, Everything, 10);
        _detector.TakeReady(200);
        _detector.SetText([Place], []);

        _pixels.AsSpan().Fill(255);
        Assert.True(_detector.Update(_pixels, Everything, 300));
        Assert.True(_detector.IsPending(Place));
        Assert.Equal(Place, Assert.Single(_detector.TakeReady(500)));
    }

    [Fact]
    public void OnlyTheRedrawnAreaIsCompared()
    {
        Write(Place, 1);
        Assert.False(_detector.Update(_pixels, new PixelRect(320, 160, 320, 160), 10));
        Assert.True(_detector.Update(_pixels, new PixelRect(70, 34, 4, 4), 20));
    }

    [Fact]
    public void ConstantMovementIsReadLessAndLessOftenUnlessItHoldsText()
    {
        var reads = new List<long>();
        for (int now = 16; now < 8000; now += 16)
        {
            Write(Place, now / 16);
            _detector.Update(_pixels, Everything, now);
            if (_detector.TakeReady(now).Count > 0) reads.Add(now);
        }
        Assert.InRange(reads.Count, 3, 3);

        _detector.SetText([Place], [Place]);
        reads.Clear();
        for (int now = 8000; now < 12500; now += 16)
        {
            Write(Place, now / 16);
            _detector.Update(_pixels, Everything, now);
            if (_detector.TakeReady(now).Count == 0) continue;
            reads.Add(now);
            _detector.SetText([Place], [Place]);
        }
        Assert.InRange(reads.Count, 4, 5);
    }

    [Fact]
    public void SeparatePlacesAreReadSeparately()
    {
        Write(Place, 1);
        Write(Place with { X = 480, Y = 256 }, 2);
        _detector.Update(_pixels, Everything, 10);
        Assert.Equal(2, _detector.TakeReady(200).Count);
    }
}
