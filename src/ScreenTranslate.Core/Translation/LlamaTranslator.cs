using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Batched;
using LLama.Common;
using LLama.Native;

namespace ScreenTranslate.Core.Translation;

public sealed record LlamaOptions(bool UseGpu, int Parallel)
{
    /// <summary>Decoding several sentences together roughly doubles throughput even on a CPU.</summary>
    public static LlamaOptions For(bool useGpu) => new(useGpu, useGpu ? 8 : 4);
}

/// <summary>
/// Runs a Hy-MT3 GGUF model in-process. The instruction part of the prompt is evaluated once and shared by all
/// sentences, and several sentences are decoded per batch.
/// </summary>
public sealed class LlamaTranslator : ITranslator
{
    private const string PromptStart = "<｜hy_begin▁of▁sentence｜><｜hy_User｜>";
    private const string PromptEnd = "<｜hy_Assistant｜>";
    private const string Instruction =
        "[Background Information]\n" +
        "Text shown on a computer screen: app menus, buttons, web pages, games, chat.\n\n" +
        "Please translate the following text into Korean, taking the provided background information into consideration. " +
        "Only output the translation.\n\n" +
        "[Source Text]\n";

    private const int MaxSourceTokens = 700;
    private static readonly TimeSpan SpeedWindow = TimeSpan.FromSeconds(2);

    private readonly LLamaWeights _weights;
    private readonly BatchedExecutor _executor;
    private readonly Conversation _prefix;
    private readonly LLamaToken[] _promptEnd;
    private readonly LlamaOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _evaluated;

    private LlamaTranslator(LLamaWeights weights, BatchedExecutor executor, Conversation prefix, LlamaOptions options)
    {
        _weights = weights;
        _executor = executor;
        _prefix = prefix;
        _options = options;
        _promptEnd = Tokenize(PromptEnd, special: true);
    }

    public static async Task<LlamaTranslator> LoadAsync(string modelPath, LlamaOptions options, CancellationToken cancellation = default)
    {
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = 8192,
            BatchSize = 1024,
            UBatchSize = 512,
            SeqMax = (uint)options.Parallel + 1,
            KVUnified = true,
            GpuLayerCount = options.UseGpu ? 999 : 0,
            // Without this, llama.cpp still sends long prompts to the GPU when no layer is on it.
            OpOffload = options.UseGpu,
            NoKqvOffload = !options.UseGpu,
            Threads = Cpu.FastCores,
            BatchThreads = Cpu.FastCores,
        };
        var weights = await LLamaWeights.LoadFromFileAsync(parameters, cancellation);
        try
        {
            var executor = new BatchedExecutor(weights, parameters);
            var prefix = executor.Create();
            prefix.Prompt(weights.Tokenize(PromptStart + Instruction, false, true, Encoding.UTF8));
            await InferAsync(executor, cancellation);
            var translator = new LlamaTranslator(weights, executor, prefix, options);
            if (!options.UseGpu && Cpu.ThreadChoices.Count > 1) await translator.ChooseThreadsAsync(cancellation);
            return translator;
        }
        catch
        {
            weights.Dispose();
            throw;
        }
    }

    /// <summary>The number of processor threads in use and how the alternatives did, for the log.</summary>
    public string Threads { get; private set; } = $"{Cpu.FastCores} threads";

    /// <summary>Tokens per second below which a translation stops with <see cref="TranslatorTooSlowException"/>.</summary>
    internal double MinimumSpeed { get; set; }

    private async Task ChooseThreadsAsync(CancellationToken cancellation)
    {
        var times = new List<(int Threads, TimeSpan Time)>();
        foreach (int threads in Cpu.ThreadChoices)
        {
            Use(threads);
            times.Add((threads, (await MeasureAsync(cancellation)).Time));
        }
        int best = times.MinBy(t => t.Time).Threads;
        Use(best);
        Threads = $"{best} threads ({string.Join(", ", times.Select(t => $"{t.Threads}: {t.Time.TotalMilliseconds:F0} ms"))})";

        void Use(int threads) => _executor.Context.GenerationThreads = _executor.Context.BatchThreads = threads;
    }

    /// <summary>Times one short sentence.</summary>
    internal async Task<(TimeSpan Time, double TokensPerSecond)> MeasureAsync(CancellationToken cancellation)
    {
        string[] sentence = ["Your changes have been saved."];
        // The first run is not timed because a GPU compiles its programs during it.
        await this.TranslateAsync(sentence, (_, _, _) => true, cancellation);
        long before = _evaluated;
        var clock = Stopwatch.StartNew();
        await this.TranslateAsync(sentence, (_, _, _) => true, cancellation);
        return (clock.Elapsed, (_evaluated - before) / clock.Elapsed.TotalSeconds);
    }

    private LLamaToken[] Tokenize(string text, bool special) => _weights.Tokenize(text, false, special, Encoding.UTF8);

    public async Task TranslateAsync(Func<string?> next, TranslationProgress onTranslated, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        var active = new List<Job>();
        try
        {
            var window = Stopwatch.StartNew();
            long windowStart = _evaluated;
            while (true)
            {
                while (active.Count < _options.Parallel && next() is { } text) active.Add(Start(text));
                if (active.Count == 0) return;
                // The pause must not count as the processor being slow.
                window.Stop();
                (_options.UseGpu ? UrgentWork.Gpu : UrgentWork.Cpu).Wait(cancellation);
                window.Start();
                _evaluated += _executor.BatchedTokenCount;
                await InferAsync(_executor, cancellation);

                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var job = active[i];
                    if (!job.Conversation.RequiresSampling) continue;
                    var token = job.Sampler.Pick(job.Conversation.Sample());
                    if (!token.IsEndOfGeneration(_weights.Vocab) && job.Remaining-- > 0)
                    {
                        job.Decoder.Add(token);
                        job.Written.Append(job.Decoder.Read());
                        // More than about 30 updates a second cannot be read anyway.
                        bool goOn = true;
                        if (job.SinceReport.ElapsedMilliseconds >= 30)
                        {
                            job.SinceReport.Restart();
                            goOn = onTranslated(job.Text, CompleteWords(job.Written), false);
                        }
                        if (goOn)
                        {
                            job.Conversation.Prompt(token);
                            continue;
                        }
                        active.RemoveAt(i);
                        job.Dispose();
                        continue;
                    }
                    active.RemoveAt(i);
                    string result = Clean(job.Written.ToString());
                    job.Dispose();
                    onTranslated(job.Text, result, true);
                }

                if (window.Elapsed < SpeedWindow || active.Count == 0) continue;
                double speed = (_evaluated - windowStart) / window.Elapsed.TotalSeconds;
                if (speed < MinimumSpeed) throw new TranslatorTooSlowException(speed, MinimumSpeed);
                window.Restart();
                windowStart = _evaluated;
            }
        }
        finally
        {
            try
            {
                // Tokens still queued for these sentences would otherwise end up in the next translation.
                if (cancellation.IsCancellationRequested) await InferAsync(_executor, CancellationToken.None);
                foreach (var job in active) job.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private Job Start(string text)
    {
        // Screen text is tokenized without special tokens, so it can never be read as prompt markup.
        var source = Tokenize(text, special: false);
        if (source.Length > MaxSourceTokens) source = source[..MaxSourceTokens];
        var conversation = _prefix.Fork();
        LLamaToken[] prompt = [.. source, .. _promptEnd];
        conversation.Prompt(prompt.AsSpan());
        return new Job(text, conversation, new StreamingTokenDecoder(_executor.Context), source.Length * 3 + 24);
    }

    private static async Task InferAsync(BatchedExecutor executor, CancellationToken cancellation)
    {
        do
        {
            cancellation.ThrowIfCancellationRequested();
            var result = await executor.Infer(CancellationToken.None);
            if (result != DecodeResult.Ok) throw new InvalidOperationException($"Model evaluation failed: {result}");
        } while (executor.BatchedTokenCount > 0);
    }

    private static string CompleteWords(StringBuilder written)
    {
        string text = written.ToString();
        int end = text.LastIndexOf(' ');
        return end < 0 ? "" : Clean(text[..end]);
    }

    private static string Clean(string text) =>
        string.Join(' ', text.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public void Dispose()
    {
        _gate.Wait();
        _prefix.Dispose();
        _executor.Dispose();
        _weights.Dispose();
        _gate.Dispose();
    }

    private sealed class Job(string text, Conversation conversation, StreamingTokenDecoder decoder, int budget) : IDisposable
    {
        public string Text { get; } = text;
        public Conversation Conversation { get; } = conversation;
        public StreamingTokenDecoder Decoder { get; } = decoder;
        public int Remaining { get; set; } = budget;
        public GreedySampler Sampler { get; } = new();
        public StringBuilder Written { get; } = new();
        public Stopwatch SinceReport { get; } = Stopwatch.StartNew();

        public void Dispose() => Conversation.Dispose();
    }
}
