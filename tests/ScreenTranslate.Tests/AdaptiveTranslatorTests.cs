using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Tests;

public class AdaptiveTranslatorTests
{
    private static readonly string[] Texts = ["a", "b", "c", "d"];

    [Fact]
    public async Task ContinuesOnTheCpuWithoutRepeatingFinishedSentences()
    {
        var gpu = new Fake("gpu", failAfter: 2);
        var cpu = new Fake("cpu");
        using var translator = new AdaptiveTranslator(gpu, _ => Task.FromResult<ITranslator>(cpu), null);
        var reasons = new List<Exception>();
        translator.FallingBack += reasons.Add;

        var results = new List<string>();
        await translator.TranslateAsync(Texts, (_, korean, _) => { results.Add(korean); return true; }, default);

        // The GPU had taken all three first sentences and finished two; the third moves over, then the rest follows.
        Assert.Equal(["gpu:a", "gpu:b", "cpu:c", "cpu:d"], results);
        Assert.Single(reasons);
        Assert.True(gpu.Disposed);
        Assert.False(translator.OnGpu);

        results.Clear();
        await translator.TranslateAsync(["e"], (_, korean, _) => { results.Add(korean); return true; }, default);
        Assert.Equal(["cpu:e"], results);
        Assert.Single(reasons);
    }

    [Fact]
    public async Task ClosingTheOverlayDoesNotGiveUpTheGpu()
    {
        using var translator = new AdaptiveTranslator(new Fake("gpu"), _ => throw new InvalidOperationException("must not load"), null);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            translator.TranslateAsync(Texts, (_, _, _) => { cancel.Cancel(); return true; }, cancel.Token));
        Assert.True(translator.OnGpu);
    }

    [Fact]
    public async Task ReportsAFailureOfTheCpu()
    {
        using var translator = new AdaptiveTranslator(new Fake("cpu", failAfter: 0), null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => translator.TranslateAsync(Texts, (_, _, _) => true, default));
    }

    [Theory]
    [InlineData(1.0, 0.3, true)]
    [InlineData(1.0, 3.0, false)]
    [InlineData(1.0, null, false)]
    public void PicksTheFasterProcessor(double cpu, double? gpu, bool expected) =>
        Assert.Equal(expected, new SpeedTest(TimeSpan.FromSeconds(cpu), gpu is { } g ? TimeSpan.FromSeconds(g) : null).GpuIsFaster);

    private sealed class Fake(string name, int failAfter = int.MaxValue) : ITranslator
    {
        public bool Disposed { get; private set; }

        public Task TranslateAsync(Func<string?> next, TranslationProgress onTranslated, CancellationToken cancellation)
        {
            for (int finished = 0; next() is { } text; finished++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (finished == failAfter) throw new InvalidOperationException("device lost");
                onTranslated(text, $"{name}:{text}", true);
            }
            return Task.CompletedTask;
        }

        public void Dispose() => Disposed = true;
    }
}
