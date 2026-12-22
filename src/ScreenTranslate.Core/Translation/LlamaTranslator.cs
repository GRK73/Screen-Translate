using System.Diagnostics;
using LLama;
using LLama.Batched;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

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
    private readonly int _parallel;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _evaluated;

    private LlamaTranslator(LLamaWeights weights, BatchedExecutor executor, Conversation prefix, int parallel)
    {
        _weights = weights;
        _executor = executor;
        _prefix = prefix;
        _parallel = parallel;
        _promptEnd = Tokenize(PromptEnd, special: true);
    }

    public static async Task<LlamaTranslator> LoadAsync(string modelPath, LlamaOptions options, CancellationToken cancellation = default)
    {
        int cores = Environment.ProcessorCount;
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
            // Hyper-threads slow llama.cpp down, so use physical cores where there are plenty.
            Threads = cores > 4 ? cores / 2 : cores,
            BatchThreads = cores > 4 ? cores / 2 : cores,
        };
        var weights = await LLamaWeights.LoadFromFileAsync(parameters, cancellation);
        try
        {
            var executor = new BatchedExecutor(weights, parameters);
            var prefix = executor.Create();
            prefix.Prompt(weights.Tokenize(PromptStart + Instruction, false, true, System.Text.Encoding.UTF8));
            await InferAsync(executor, cancellation);
            return new LlamaTranslator(weights, executor, prefix, options.Parallel);
        }
        catch
        {
            weights.Dispose();
            throw;
        }
    }

    /// <summary>Tokens per second below which a translation stops with <see cref="TranslatorTooSlowException"/>.</summary>
    internal double MinimumSpeed { get; set; }

    /// <summary>Times one short sentence.</summary>
    internal async Task<(TimeSpan Time, double TokensPerSecond)> MeasureAsync(CancellationToken cancellation)
    {
        string[] sentence = ["Your changes have been saved."];
        // The first run is not timed because a GPU compiles its programs during it.
        await TranslateAsync(sentence, (_, _) => { }, cancellation);
        long before = _evaluated;
        var clock = Stopwatch.StartNew();
        await TranslateAsync(sentence, (_, _) => { }, cancellation);
        return (clock.Elapsed, (_evaluated - before) / clock.Elapsed.TotalSeconds);
    }

    private LLamaToken[] Tokenize(string text, bool special) => _weights.Tokenize(text, false, special, System.Text.Encoding.UTF8);

    public async Task TranslateAsync(IReadOnlyList<string> texts, Action<int, string> onTranslated, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation);
        var active = new List<Job>();
        try
        {
            int next = 0;
            var window = Stopwatch.StartNew();
            long windowStart = _evaluated;
            while (next < texts.Count || active.Count > 0)
            {
                while (active.Count < _parallel && next < texts.Count) active.Add(Start(next, texts[next++]));
                _evaluated += _executor.BatchedTokenCount;
                await InferAsync(_executor, cancellation);

                for (int i = active.Count - 1; i >= 0; i--)
                {
                    var job = active[i];
                    if (!job.Conversation.RequiresSampling) continue;
                    var token = job.Conversation.Sample(job.Sampler);
                    if (!token.IsEndOfGeneration(_weights.Vocab) && job.Remaining-- > 0)
                    {
                        job.Decoder.Add(token);
                        job.Conversation.Prompt(token);
                        continue;
                    }
                    active.RemoveAt(i);
                    string result = Clean(job.Decoder.Read());
                    job.Dispose();
                    onTranslated(job.Index, result);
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
                foreach (var job in active) job.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private Job Start(int index, string text)
    {
        // Screen text is tokenized without special tokens, so it can never be read as prompt markup.
        var source = Tokenize(text, special: false);
        if (source.Length > MaxSourceTokens) source = source[..MaxSourceTokens];
        var conversation = _prefix.Fork();
        LLamaToken[] prompt = [.. source, .. _promptEnd];
        conversation.Prompt(prompt.AsSpan());
        return new Job(index, conversation, new StreamingTokenDecoder(_executor.Context), source.Length * 3 + 24);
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

    private sealed class Job(int index, Conversation conversation, StreamingTokenDecoder decoder, int budget) : IDisposable
    {
        public int Index { get; } = index;
        public Conversation Conversation { get; } = conversation;
        public StreamingTokenDecoder Decoder { get; } = decoder;
        public int Remaining { get; set; } = budget;
        public DefaultSamplingPipeline Sampler { get; } = new() { Temperature = 0, RepeatPenalty = 1.05f };

        public void Dispose()
        {
            Conversation.Dispose();
            Sampler.Dispose();
        }
    }
}
