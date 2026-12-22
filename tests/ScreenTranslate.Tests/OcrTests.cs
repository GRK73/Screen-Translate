using System.Collections.Concurrent;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Models;
using ScreenTranslate.Core.Ocr;
using SkiaSharp;
using Xunit.Abstractions;

namespace ScreenTranslate.Tests;

/// <summary>Reads a real screenshot with the real models (about 45 MB, downloaded on the first run).</summary>
[Collection("OCR")]
public sealed class OcrTests(OcrTests.Models models, ITestOutputHelper output)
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

    /// <summary>The same check as in <see cref="BubbleTests"/>, with the boxes the detector really finds.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void OnlyLabelsAndHeadingsOfAChatAreCentred(double scale)
    {
        var image = BubbleTests.Load(scale);
        var blocks = BlockBuilder.Build(models.Engine.Read(image, displayScale: scale).Lines);
        int found = 0;
        List<string> centredText = [], uncentredLabels = [];
        foreach (var (centred, expected) in BubbleTests.Blocks(scale))
        {
            var block = blocks.Find(b => Math.Abs(b.Bounds.CenterX - expected.Bounds.CenterX) < 8 * scale && Math.Abs(b.Bounds.CenterY - expected.Bounds.CenterY) < 8 * scale);
            if (block is null) continue;
            found++;
            if (BubbleTests.IsCentred(image, block) != centred) (centred ? uncentredLabels : centredText).Add(block.Text);
        }
        output.WriteLine($"{scale:P0}: {found - centredText.Count - uncentredLabels.Count} of {found} right");
        centredText.ForEach(t => output.WriteLine($"{t}: should not be centred"));
        uncentredLabels.ForEach(t => output.WriteLine($"{t}: should be centred"));
        Assert.True(found >= 35, $"Only {found} blocks were read.");
        Assert.Empty(centredText);
        // The box of one or two of the small tags reaches too close to their edges.
        Assert.InRange(uncentredLabels.Count, 0, 2);
    }

    /// <summary>The graphics card returns only the best characters; that addition works on any processor.</summary>
    [Theory]
    [InlineData(ModelCatalog.MainRecognizer)]
    [InlineData(ModelCatalog.KoreanRecognizer)]
    public void TheAddedOutputsPickTheBestCharacter(string name)
    {
        byte[] model = File.ReadAllBytes(Path.Combine(models.Folder, name, "inference.onnx"));
        using var original = new InferenceSession(model);
        string output = original.OutputNames[0];
        using var extended = new InferenceSession(GpuDevice.WithBestCharacter(model, output));

        var input = new DenseTensor<float>([2, 3, 48, 160]);
        var random = new Random(1);
        foreach (ref float value in input.Buffer.Span) value = random.NextSingle() * 2 - 1;
        using var results = extended.Run([NamedOnnxValue.CreateFromTensor(extended.InputNames[0], input)], [output, GpuDevice.BestCharacter, GpuDevice.BestScore]);
        var all = results[0].AsTensor<float>();
        int characters = all.Dimensions[2];
        var rows = all.ToArray().Chunk(characters).ToList();
        Assert.Equal(rows.Select(r => (long)Array.IndexOf(r, r.Max())), results[1].AsEnumerable<long>());
        Assert.Equal(rows.Select(r => r.Max()), results[2].AsEnumerable<float>());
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
        public string Folder { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            string folder = Environment.GetEnvironmentVariable("SCREEN_TRANSLATE_MODELS")
                ?? Path.Combine(Path.GetTempPath(), "screen-translate-models");
            await new ModelStore(folder, new HttpClient()).EnsureAsync(ModelCatalog.Ocr, null, default);
            Engine = new OcrEngine(folder);
            Folder = folder;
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
