namespace ScreenTranslate.Core.Ocr;

public enum Script { None, Latin, Han, Kana, Hangul, Other }

public static class Scripts
{
    public static Script Of(char c) => c switch
    {
        >= 'A' and <= 'Z' or >= 'a' and <= 'z' => Script.Latin,
        >= '\uAC00' and <= '\uD7A3' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F' => Script.Hangul,
        >= '\u3041' and <= '\u30FA' or >= '\u30FC' and <= '\u30FF' or >= '\uFF66' and <= '\uFF9D' => Script.Kana,
        >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\uF900' and <= '\uFAFF' or '\u3005' => Script.Han,
        >= '\u00C0' and <= '\u024F' when c is not ('\u00D7' or '\u00F7') => Script.Latin,
        _ => char.IsLetter(c) ? Script.Other : Script.None,
    };

    public static int Count(string text, Script script) => text.Count(c => Of(c) == script);

    public static int Letters(string text) => text.Count(c => Of(c) != Script.None);

    /// <summary>The script most letters belong to. Japanese (kana, with or without kanji) is reported as Kana.</summary>
    public static Script Dominant(string text)
    {
        int kana = Count(text, Script.Kana);
        if (kana > 0 && kana + Count(text, Script.Han) > Letters(text) / 2) return Script.Kana;
        return text.Select(Of).Where(s => s != Script.None).GroupBy(s => s)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(Script.None);
    }

    /// <summary>Chinese and Japanese are written without spaces between words.</summary>
    public static bool IsCjk(Script s) => s is Script.Han or Script.Kana;
}
