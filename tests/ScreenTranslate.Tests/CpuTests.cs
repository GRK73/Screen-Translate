using ScreenTranslate.Core;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Tests;

public class CpuTests
{
    [Fact]
    public void CountsCoresWithinWhatTheSystemReports()
    {
        Assert.InRange(Cpu.PhysicalCores, 1, Environment.ProcessorCount);
        Assert.InRange(Cpu.FastCores, 1, Cpu.PhysicalCores);
        Assert.Equal(Cpu.ThreadChoices.Distinct().Order(), Cpu.ThreadChoices);
    }

    [Fact]
    public void TheSamplerAvoidsRepeatingItself()
    {
        var sampler = new GreedySampler();
        Assert.Equal(1, (int)sampler.Pick([0f, 10f, 9.8f, -1f]));
        Assert.Equal(2, (int)sampler.Pick([0f, 10f, 9.8f, -1f]));
        Assert.Equal(1, (int)sampler.Pick([0f, 10f, 9.8f, -1f]));
        Assert.Equal(1, (int)sampler.Pick([0f, 20f, 9.8f, -1f]));
    }
}
