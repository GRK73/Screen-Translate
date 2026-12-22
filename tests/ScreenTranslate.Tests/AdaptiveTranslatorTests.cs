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

        var results = new List<(int, string)>();
        await translator.TranslateAsync(Texts, (i, korean) => results.Add((i, korean)), default);

        // The GPU finished the last two sentences first; only the others move over, under their own numbers.
        Assert.Equal([(3, "gpu:d"), (2, "gpu:c"), (1, "cpu:b"), (0, "cpu:a")], results);
        Assert.Single(reasons);
        Assert.True(gpu.Disposed);
        Assert.False(translator.OnGpu);

        results.Clear();
        await translator.TranslateAsync(["e"], (i, korean) => results.Add((i, korean)), default);
        Assert.Equal([(0, "cpu:e")], results);
        Assert.Single(reasons);
    }

    [Fact]
    public async Task ClosingTheOverlayDoesNotGiveUpTheGpu()
    {
        using var translator = new AdaptiveTranslator(new Fake("gpu"), _ => throw new InvalidOperationException("must not load"), null);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            translator.TranslateAsync(Texts, (_, _) => cancel.Cancel(), cancel.Token));
        Assert.True(translator.OnGpu);
    }

    [Fact]
    public async Task ReportsAFailureOfTheCpu()
    {
        using var translator = new AdaptiveTranslator(new Fake("cpu", failAfter: 0), null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => translator.TranslateAsync(Texts, (_, _) => { }, default));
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

        public Task TranslateAsync(IReadOnlyList<string> texts, Action<int, string> onTranslated, CancellationToken cancellation)
        {
            for (int i = texts.Count - 1, finished = 0; i >= 0; i--, finished++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (finished == failAfter) throw new InvalidOperationException("device lost");
                onTranslated(i, $"{name}:{texts[i]}");
            }
            return Task.CompletedTask;
        }

        public void Dispose() => Disposed = true;
    }
}
