using System.Collections.Concurrent;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Models;
using ScreenTranslate.Core.Ocr;
using SkiaSharp;

namespace ScreenTranslate.Tests;

/// <summary>Reads a real screenshot with the real models (about 45 MB, downloaded on the first run).</summary>
[Collection("OCR")]
public sealed class OcrTests(OcrTests.Models models)
{
    [Fact]
    public void ReadsForeignTextAndLeavesKoreanOut()
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "assets", "screen.png")).Copy(SKColorType.Bgra8888);
        var result = models.Engine.Read(new ScreenImage(bitmap.Width, bitmap.Height, bitmap.Bytes));
        var blocks = BlockBuilder.Build(result.Lines).Select(b => b.Text).ToList();

        Assert.Contains("Export selected layers", blocks);
        Assert.Contains("それな、マジでやばいって笑", blocks);
        Assert.Contains("该商品已下架，您可以看看其他类似商品。", blocks);
        Assert.Contains(blocks, b => b.StartsWith("The update failed") && b.EndsWith("free disk space."));
        Assert.Contains(blocks, b => b.StartsWith("明日の会議") && b.EndsWith("ください。"));

        // Korean lines, including ones mixed with English, must be read as Korean and dropped.
        Assert.Contains(result.Lines, l => l.Text.Contains("저녁에"));
        Assert.Contains(result.Lines, l => l.Text.Contains("업데이트"));
        Assert.DoesNotContain(blocks, b => b.Contains("Windows") || b.Contains("Steam"));
        Assert.DoesNotContain(blocks, b => b.Any(c => Scripts.Of(c) == Script.Hangul));
    }

    [Fact]
    public void DeliversWholeParagraphsWhileStillReading()
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "assets", "screen.png")).Copy(SKColorType.Bgra8888);
        var early = new ConcurrentBag<string>();
        var result = models.Engine.Read(new ScreenImage(bitmap.Width, bitmap.Height, bitmap.Bytes),
            onGroup: lines => { foreach (var block in BlockBuilder.Build(lines)) early.Add(block.Text); });
        Assert.Equal(BlockBuilder.Build(result.Lines).Select(b => b.Text).Order(), early.Order());
    }

    [Fact]
    public void FindsEnlargedTextOnAScaledDisplay()
    {
        using var bitmap = SKBitmap.Decode(Path.Combine(AppContext.BaseDirectory, "assets", "screen.png"));
        using var large = bitmap.Resize(new SKImageInfo(bitmap.Width * 2, bitmap.Height * 2, SKColorType.Bgra8888), new SKSamplingOptions(SKCubicResampler.Mitchell));
        var blocks = BlockBuilder.Build(models.Engine.Read(new ScreenImage(large.Width, large.Height, large.Bytes), displayScale: 2).Lines).Select(b => b.Text).ToList();
        Assert.Contains("Export selected layers", blocks);
        Assert.Contains("该商品已下架，您可以看看其他类似商品。", blocks);
        Assert.Contains(blocks, b => b.StartsWith("The update failed") && b.EndsWith("free disk space."));
    }

    [Fact]
    public void StopsWhenCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var noise = new ScreenImage(1920, 1080, new byte[1920 * 1080 * 4]);
        cancel.CancelAfter(20);
        Action readForever = () => { while (true) models.Engine.Read(noise, cancellation: cancel.Token); };
        Assert.ThrowsAny<OperationCanceledException>(readForever);
    }

    public sealed class Models : IAsyncLifetime
    {
        public OcrEngine Engine { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            string folder = Environment.GetEnvironmentVariable("SCREEN_TRANSLATE_MODELS")
                ?? Path.Combine(Path.GetTempPath(), "screen-translate-models");
            await new ModelStore(folder, new HttpClient()).EnsureAsync(ModelCatalog.Ocr, null, default);
            Engine = new OcrEngine(folder);
        }

        public Task DisposeAsync()
        {
            Engine.Dispose();
            return Task.CompletedTask;
        }
    }
}

[CollectionDefinition("OCR")]
public sealed class OcrCollection : ICollectionFixture<OcrTests.Models>;
