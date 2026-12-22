using System.Text.RegularExpressions;

namespace ScreenTranslate.Core.Translation;

/// <summary>Fixed translations for common menu and button labels: instant, and immune to model slips.</summary>
public sealed partial class Glossary
{
    private readonly Dictionary<string, string> _entries = new(StringComparer.OrdinalIgnoreCase);

    // "Save As...", "保存(S)", "Name:" -> label, access key, ending
    [GeneratedRegex(@"^(?<label>.+?)\s*(?:[(（](?<key>[A-Za-z0-9])[)）])?\s*(?<end>\.{2,}|…|:|：)?$")]
    private static partial Regex LabelPattern();

    public Glossary(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split('\t');
            foreach (var source in parts[0].Split('|')) _entries[source] = parts[1];
        }
    }

    public static Glossary LoadDefault()
    {
        using var stream = typeof(Glossary).Assembly.GetManifestResourceStream("glossary.tsv")!;
        using var reader = new StreamReader(stream);
        return new Glossary(reader);
    }

    public int Count => _entries.Count;

    public string? Find(string text)
    {
        text = text.Trim();
        if (_entries.TryGetValue(text, out var direct)) return direct;
        var match = LabelPattern().Match(text);
        if (!match.Success || !_entries.TryGetValue(match.Groups["label"].Value, out var korean)) return null;
        if (match.Groups["key"].Success) korean += $"({match.Groups["key"].Value})";
        return match.Groups["end"].Value switch
        {
            "" => korean,
            ":" or "：" => korean + ":",
            _ => korean + "...",
        };
    }
}
