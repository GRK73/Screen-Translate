namespace ScreenTranslate.Core.Translation;

/// <summary>Time one short sentence took on each processor. <see cref="Gpu"/> is null when the GPU could not run the model.</summary>
public sealed record SpeedTest(TimeSpan Cpu, TimeSpan? Gpu)
{
    public bool GpuIsFaster => Gpu < Cpu;
}

/// <summary>The GPU became slower than the CPU, usually because a game or another program is using it.</summary>
public sealed class TranslatorTooSlowException(double tokensPerSecond, double required)
    : Exception($"{tokensPerSecond:F1} tokens/s, at least {required:F1} expected");

/// <summary>
/// Uses the GPU while it is the faster choice and moves to the CPU in the middle of a translation when the GPU fails
/// or slows down. Sentences that are already done are kept.
/// </summary>
public sealed class AdaptiveTranslator : ITranslator
{
    // Switching costs a few seconds, so the GPU has to be clearly slower than the CPU was in the speed test.
    private const double SlowFactor = 0.7;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITranslator _current;
    private Func<CancellationToken, Task<ITranslator>>? _loadFallback;

    /// <param name="loadFallback">Loads the CPU version, or null when <paramref name="current"/> already is that.</param>
    internal AdaptiveTranslator(ITranslator current, Func<CancellationToken, Task<ITranslator>>? loadFallback, SpeedTest? speed)
    {
        _current = current;
        _loadFallback = loadFallback;
        Speed = speed;
    }

    /// <summary>Result of comparing the GPU with the CPU, or null when there was nothing to compare.</summary>
    public SpeedTest? Speed { get; }

    /// <inheritdoc cref="LlamaTranslator.Threads"/>
    public string? Threads => (_current as LlamaTranslator)?.Threads;

    public bool OnGpu => _loadFallback is not null;

    /// <summary>Raised on a background thread, with the reason, when the GPU is given up and the CPU version is about to load.</summary>
    public event Action<Exception>? FallingBack;

    /// <summary>
    /// Loads the model on both the GPU and the CPU, has each translate the same short sentence and keeps the faster one.
    /// </summary>
    public static async Task<AdaptiveTranslator> LoadFastestAsync(string modelPath, CancellationToken cancellation = default)
    {
        LlamaTranslator? gpu = null, cpu = null;
        TimeSpan? gpuTime = null;
        try
        {
            try
            {
                gpu = await LlamaTranslator.LoadAsync(modelPath, LlamaOptions.For(useGpu: true), cancellation);
                gpuTime = (await gpu.MeasureAsync(cancellation)).Time;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // For example too little graphics memory: the CPU wins by default.
            }
            cpu = await LoadCpuAsync(modelPath, cancellation);
            var (cpuTime, cpuSpeed) = await cpu.MeasureAsync(cancellation);
            var speed = new SpeedTest(cpuTime, gpuTime);

            if (!speed.GpuIsFaster)
            {
                var winner = cpu;
                cpu = null;
                return new AdaptiveTranslator(winner, null, speed);
            }
            gpu!.MinimumSpeed = cpuSpeed * SlowFactor;
            var fast = gpu;
            gpu = null;
            return new AdaptiveTranslator(fast, async c => await LoadCpuAsync(modelPath, c), speed);
        }
        finally
        {
            gpu?.Dispose();
            cpu?.Dispose();
        }
    }

    public static async Task<AdaptiveTranslator> LoadCpuOnlyAsync(string modelPath, CancellationToken cancellation = default) =>
        new(await LoadCpuAsync(modelPath, cancellation), null, null);

    private static Task<LlamaTranslator> LoadCpuAsync(string modelPath, CancellationToken cancellation) =>
        LlamaTranslator.LoadAsync(modelPath, LlamaOptions.For(useGpu: false), cancellation);

    public async Task TranslateAsync(Func<string?> next, TranslationProgress onTranslated, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        try
        {
            // Texts the translator has taken but not finished, which are the ones to hand over.
            var open = new List<string>();
            try
            {
                await _current.TranslateAsync(() =>
                {
                    if (next() is not { } text) return null;
                    open.Add(text);
                    return text;
                }, (text, korean, isComplete) =>
                {
                    bool goOn = onTranslated(text, korean, isComplete);
                    if (isComplete || !goOn) open.Remove(text);
                    return goOn;
                }, cancellation);
                return;
            }
            catch (Exception e) when (_loadFallback is not null && e is not OperationCanceledException)
            {
                FallingBack?.Invoke(e);
            }

            var fallback = await _loadFallback(cancellation);
            _loadFallback = null;
            (var old, _current) = (_current, fallback);
            old.Dispose();

            var rest = new Queue<string>(open);
            await _current.TranslateAsync(() => rest.TryDequeue(out var text) ? text : next(), onTranslated, cancellation);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        _current.Dispose();
        _gate.Dispose();
    }
}
