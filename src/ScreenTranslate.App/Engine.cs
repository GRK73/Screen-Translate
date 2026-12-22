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
    private LlamaTranslator? _translator;

    public Engine(string modelFolder)
    {
        NativeLibraryConfig.All.WithVulkan().WithAutoFallback().WithLogCallback((level, message) => Log.Native(level, message));
        _store = new ModelStore(modelFolder, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
    }

    public ScreenTranslator? Translator { get; private set; }
    public TranslationModel Model { get; private set; } = ModelCatalog.DefaultTranslation;
    public bool OnGpu { get; private set; }

    public async Task LoadAsync(TranslationModel model, bool useGpu, IProgress<DownloadProgress> progress, Action loading, CancellationToken cancellation)
    {
        Unload();
        await _store.EnsureAsync([.. ModelCatalog.Ocr, model.File], progress, cancellation);
        loading();
        await Task.Run(async () =>
        {
            _ocr ??= new OcrEngine(_store.Root);
            OnGpu = useGpu && NativeApi.llama_supports_gpu_offload();
            _translator = await LlamaTranslator.LoadAsync(_store.PathOf(model.File), LlamaOptions.For(OnGpu), cancellation);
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

    public static string FilePath { get; } = Path.Combine(Settings.Folder, "log.txt");

    public static void Start()
    {
        Directory.CreateDirectory(Settings.Folder);
        File.WriteAllText(FilePath, $"{DateTime.Now:u} ScreenTranslate {typeof(Log).Assembly.GetName().Version}\n");
    }

    public static void Write(string text)
    {
        lock (Gate) File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
    }

    public static void Native(LLamaLogLevel level, string message)
    {
        if (level != LLamaLogLevel.Debug && message.Trim(' ', '\n', '\r', '.') is { Length: > 0 } text) Write(text);
    }
}
