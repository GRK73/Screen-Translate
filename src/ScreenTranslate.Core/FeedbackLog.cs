using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace ScreenTranslate.Core;

/// <summary>Collects bad translations as JSON lines, to be corrected and used as fine-tuning data later.</summary>
public sealed class FeedbackLog(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string FilePath { get; } = path;

    public void Add(string original, string korean, TranslationSource source, string model)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var entry = new { Time = DateTimeOffset.Now, Original = original, Korean = korean, Source = source.ToString(), Model = model, Corrected = "" };
        File.AppendAllText(FilePath, JsonSerializer.Serialize(entry, Json) + "\n");
    }
}
