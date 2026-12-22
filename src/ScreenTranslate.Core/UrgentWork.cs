namespace ScreenTranslate.Core;

/// <summary>
/// Lets short work, namely reading the screen, have a processor to itself. Translating on the same processor pauses
/// meanwhile, because two things computing at full load slow each other down.
/// </summary>
public sealed class UrgentWork
{
    public static readonly UrgentWork Cpu = new(), Gpu = new();

    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _none = new(true);
    private int _count;

    /// <summary>Announces urgent work until the result is disposed.</summary>
    public IDisposable Begin()
    {
        lock (_lock)
            if (++_count == 1) _none.Reset();
        return new Scope(this);
    }

    /// <summary>Waits until no urgent work is left.</summary>
    public void Wait(CancellationToken cancellation) => _none.Wait(cancellation);

    private sealed class Scope(UrgentWork owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._lock)
                if (--owner._count == 0) owner._none.Set();
        }
    }
}
