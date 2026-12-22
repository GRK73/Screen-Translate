using ScreenTranslate.Core;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Tests;

public class ProcessorChoiceTests
{
    private readonly ProcessorChoice _choice = new();

    // CPU: 1 ms per unit. GPU: 20 ms to get going, then 0.1 ms per unit.
    private void Measure() => _choice.Set(Cost.Through((10, 10), (100, 100)), Cost.Through((10, 21), (110, 31)));

    [Fact]
    public void SmallWorkGoesToTheCpuAndLargeWorkToTheGpu()
    {
        Assert.False(_choice.UseGpu(1000, 0));
        Measure();
        Assert.False(_choice.UseGpu(15, 0));
        Assert.True(_choice.UseGpu(30, 0));
        _choice.GiveUpGpu();
        Assert.False(_choice.UseGpu(1000, 0));
    }

    [Fact]
    public void AGpuThatIsBusyWithSomethingElseIsLeftAloneForAMinute()
    {
        Measure();
        _choice.Report(100, 200, 1000);
        _choice.Report(100, 200, 1100);
        _choice.Report(100, 30, 1200);
        _choice.Report(100, 200, 1300);
        _choice.Report(100, 200, 1400);
        Assert.True(_choice.UseGpu(100, 1500));
        _choice.Report(100, 200, 1500);
        Assert.False(_choice.UseGpu(100, 1500));
        Assert.False(_choice.UseGpu(100, 61_499));
        Assert.True(_choice.UseGpu(100, 61_500));
    }

    [Fact]
    public async Task OtherWorkWaitsForUrgentWork()
    {
        var urgent = new UrgentWork();
        var first = urgent.Begin();
        var second = urgent.Begin();
        var waiting = Task.Run(() => urgent.Wait(default));
        first.Dispose();
        first.Dispose();
        Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(50)));
        second.Dispose();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
