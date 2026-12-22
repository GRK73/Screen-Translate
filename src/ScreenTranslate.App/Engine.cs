using System.IO;
using System.Net.Http;
using LLama.Native;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Models;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.App;

/// <summary>Owns the loaded models and swaps them when the user picks other settings.</summary>
internal sealed class Engine : IDisposable
{
    private readonly ModelStore _store;
    private readonly Glossary _glossary = Glossary.LoadDefault();
    private OcrEngine? _ocr;
    private bool _ocrMayUseGpu;
    private AdaptiveTranslator? _translator;

    public Engine(string modelFolder)
    {
        NativeLibraryConfig.All.WithVulkan().WithAutoFallback().WithLogCallback((level, message) => Log.Native(level, message));
        _store = new ModelStore(modelFolder, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
    }

    public ScreenTranslator? Translator { get; private set; }
    public TranslationModel Model { get; private set; } = ModelCatalog.DefaultTranslation;
    public bool ReadsOnGpu => _ocr is { UsesGpu: true };
    public bool OnGpu => _translator is { OnGpu: true };
    public SpeedTest? Speed => _translator?.Speed;

    /// <summary>Raised on a background thread when a running translation moves from the GPU to the CPU.</summary>
    public event Action<Exception>? FallingBack;

    public async Task LoadAsync(TranslationModel model, bool pickFastest, IProgress<DownloadProgress> progress, Action loading, CancellationToken cancellation)
    {
        Unload();
        await _store.EnsureAsync([.. ModelCatalog.Ocr, model.File], progress, cancellation);
        loading();
        await Task.Run(async () =>
        {
            if (_ocr is null || _ocrMayUseGpu != pickFastest)
            {
                _ocr?.Dispose();
                _ocr = null;
                var ocr = new OcrEngine(_store.Root, pickFastest);
                ocr.GpuGivenUp += reason => Log.Write($"Reading without the GPU: {reason}");
                ocr.WarmUp();
                (_ocr, _ocrMayUseGpu) = (ocr, pickFastest);
                Log.Write($"Cores: {Cpu.FastCores} fast, {Cpu.PhysicalCores} physical, {Environment.ProcessorCount} logical");
                Log.Write($"Reading: {_ocr.Describe()}");
            }
            string path = _store.PathOf(model.File);
            _translator = pickFastest && NativeApi.llama_supports_gpu_offload()
                ? await AdaptiveTranslator.LoadFastestAsync(path, cancellation)
                : await AdaptiveTranslator.LoadCpuOnlyAsync(path, cancellation);
            _translator.FallingBack += reason =>
            {
                Log.Write($"Moving from GPU to CPU: {reason}");
                FallingBack?.Invoke(reason);
            };
            Log.Write($"Running on {(OnGpu ? "GPU" : $"CPU with {_translator.Threads}")}, {Speed?.ToString() ?? "no comparison"}");
        }, cancellation);
        Model = model;
        Translator = new ScreenTranslator(_ocr!, _glossary, _translator!);
    }

    private void Unload()
    {
        Translator = null;
        _translator?.Dispose();
        _translator = null;
    }

    public void Dispose()
    {
        Unload();
        _ocr?.Dispose();
    }
}

internal static class Log
{
    private static readonly Lock Gate = new();
    private static StreamWriter? _file;

    public static string FilePath { get; } = Path.Combine(Settings.Folder, "log.txt");

    public static void Start()
    {
        Directory.CreateDirectory(Settings.Folder);
        // Kept open, so that somebody reading the log cannot make a write fail.
        _file = new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        Write($"{DateTime.Now:u} ScreenTranslate {typeof(Log).Assembly.GetName().Version}");
    }

    public static void Write(string text)
    {
        lock (Gate) _file?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}");
    }

    public static void Native(LLamaLogLevel level, string message)
    {
        if (level != LLamaLogLevel.Debug && message.Trim(' ', '\n', '\r', '.') is { Length: > 0 } text) Write(text);
    }
}
