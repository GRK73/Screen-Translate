// Translates the "source" of every line of a .jsonl file with the app's own translator and writes it back with "output".
//   dotnet run -c Release -- <model.gguf> <in.jsonl> <out.jsonl> <cpu|gpu> [number of lines]
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LLama.Native;
using ScreenTranslate.Core.Translation;

NativeLibraryConfig.All.WithLogCallback((level, message) => { if (level >= LLamaLogLevel.Error) Console.Error.Write(message); });
bool gpu = args[3] == "gpu";
// LLamaSharp finds CUDA only where the full toolkit is installed, so the library is named directly.
if (gpu && OperatingSystem.IsLinux())
    NativeLibraryConfig.LLama.WithLibrary(Path.Combine(AppContext.BaseDirectory, "runtimes/linux-x64/native/cuda12/libllama.so"));
var rows = File.ReadLines(args[1]).Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
if (args.Length > 4) rows = rows[..Math.Min(rows.Count, int.Parse(args[4]))];
var texts = rows.Select(row => (string)row["source"]!).Distinct().ToList();

var clock = Stopwatch.StartNew();
using var translator = await LlamaTranslator.LoadAsync(args[0], LlamaOptions.For(gpu));
double load = clock.Elapsed.TotalSeconds;
await translator.TranslateAsync(["Your changes have been saved."], (_, _, _) => true, default);

// One at a time first, because that is the wait for a single new text on the screen.
var single = new List<double>();
foreach (var text in texts.Take(40))
{
    clock.Restart();
    await translator.TranslateAsync([text], (_, _, _) => true, default);
    single.Add(clock.Elapsed.TotalMilliseconds);
}
single.Sort();

var results = new Dictionary<string, string>();
clock.Restart();
await translator.TranslateAsync(texts, (text, korean, complete) =>
{
    if (complete) results[text] = korean;
    return true;
}, default);
double total = clock.Elapsed.TotalSeconds;

var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
using var output = new StreamWriter(args[2]) { NewLine = "\n" };
foreach (var row in rows)
{
    row["output"] = results[(string)row["source"]!];
    output.WriteLine(row.ToJsonString(options));
}
int letters = results.Values.Sum(korean => korean.Length);
Console.WriteLine($"{Path.GetFileName(args[0])} {args[3]} {translator.Threads}: load {load:F1}s, {texts.Count} texts in {total:F1}s, " +
    $"{letters / total:F0} letters/s, one text median {single[single.Count / 2]:F0} ms, p90 {single[(int)(single.Count * 0.9)]:F0} ms");
