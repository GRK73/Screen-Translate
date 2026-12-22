namespace ScreenTranslate.Core.Ocr;

/// <summary>Expected milliseconds for work of a certain size: a fixed part and one that grows with the size.</summary>
internal readonly record struct Cost(double Fixed, double PerUnit)
{
    public double For(double units) => Fixed + PerUnit * units;

    /// <summary>The line through two measurements.</summary>
    public static Cost Through((double Units, double Time) small, (double Units, double Time) large)
    {
        double perUnit = Math.Max(0, (large.Time - small.Time) / (large.Units - small.Units));
        return new Cost(Math.Max(0, small.Time - perUnit * small.Units), perUnit);
    }
}

/// <summary>
/// Decides for each piece of work whether the GPU or the CPU does it faster. A GPU needs a while to get going but then
/// computes faster, so small pieces may be better off on the CPU.
/// </summary>
internal sealed class ProcessorChoice
{
    // The same rule as for translating: clearly slower than the CPU, usually because a game is using the GPU.
    private const double SlowFactor = 0.7;
    private const int SlowTimes = 3;
    private const long RetryAfter = 60_000;

    private Cost _cpu, _gpu;
    private bool _gpuWorks;
    private int _slow;
    private long _avoidGpuUntil;

    public void Set(Cost cpu, Cost gpu) => (_cpu, _gpu, _gpuWorks) = (cpu, gpu, true);

    /// <param name="now">Milliseconds on any steadily increasing clock.</param>
    public bool UseGpu(double units, long now) => _gpuWorks && now >= _avoidGpuUntil && _gpu.For(units) < _cpu.For(units);

    /// <summary>Tells how long the GPU took. When it stays slower than the CPU would be, the CPU takes over for a while.</summary>
    public void Report(double units, double time, long now)
    {
        _slow = time * SlowFactor > _cpu.For(units) ? _slow + 1 : 0;
        if (_slow < SlowTimes) return;
        _slow = 0;
        _avoidGpuUntil = now + RetryAfter;
    }

    public void GiveUpGpu() => _gpuWorks = false;

    public string Describe(double small, double large) => !_gpuWorks ? "CPU" :
        $"small: CPU {_cpu.For(small):F0} / GPU {_gpu.For(small):F0} ms, large: CPU {_cpu.For(large):F0} / GPU {_gpu.For(large):F0} ms";
}
