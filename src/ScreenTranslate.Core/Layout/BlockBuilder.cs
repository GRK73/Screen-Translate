using System.Text;
using System.Text.RegularExpressions;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Core.Layout;

/// <summary>Drops lines that need no translation and joins wrapped lines back into paragraphs.</summary>
public static partial class BlockBuilder
{
    /// <summary>A line counts as Korean from this share of Hangul letters, so "Windows 업데이트" stays untouched.</summary>
    private const double KoreanShare = 0.3;

    [GeneratedRegex(@"^(\S+://\S+|www\.\S+|\S+@\S+\.\S+|[A-Za-z]:[\\/].*|[~./\\]?[\w.-]*[/\\][\w./\\-]+|[\w-]+(\.[\w-]+)*\.[A-Za-z]{2,5}(/\S*)?)$")]
    private static partial Regex AddressOrPath();

    public static bool NeedsTranslation(string text)
    {
        int letters = Scripts.Letters(text);
        if (letters < 2 || text.Length < 2) return false;
        if (Scripts.Count(text, Script.Hangul) >= letters * KoreanShare) return false;
        var script = Scripts.Dominant(text);
        if (script != Script.Latin && !Scripts.IsCjk(script)) return false;
        // Clock times, versions, sizes and the like: mostly digits with a unit.
        if (script == Script.Latin && letters <= 2 && text.Any(char.IsDigit)) return false;
        return !AddressOrPath().IsMatch(text);
    }

    public static List<TextBlock> Build(IEnumerable<TextLine> lines)
    {
        var groups = new List<List<TextLine>>();
        foreach (var raw in lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X))
        {
            var line = WithoutBullet(raw, out bool isListItem);
            bool standsAlone = NeedsTranslation(line.Text);
            // A lone character is noise by itself but may be the wrapped end of a Chinese or Japanese paragraph.
            if (!standsAlone && !Scripts.IsCjk(line.Script)) continue;
            var home = isListItem ? null : groups.Where(g => Continues(g, line)).MinBy(g => line.Bounds.Y - g[^1].Bounds.Bottom);
            if (home is not null) home.Add(line);
            else if (standsAlone) groups.Add([line]);
        }
        return groups.ConvertAll(ToBlock);
    }

    private static TextLine WithoutBullet(TextLine line, out bool found)
    {
        string rest = line.Text.TrimStart('•', '●', '○', '■', '□', '▪', '◆', '◇', '▶', '►', '※', '・', '·', '-', ' ');
        found = rest.Length < line.Text.Length && rest.Length > 0;
        if (!found) return line;
        // Keep the bullet itself visible: the block starts at the text behind it.
        var b = line.Bounds;
        int skip = Math.Min(b.Width / 2, (int)(CharacterWidth(line) * TextLength(line.Text[..^rest.Length])));
        return line with { Text = rest, Bounds = PixelRect.FromEdges(b.X + skip, b.Y, b.Right, b.Bottom) };
    }

    /// <summary>
    /// A line continues a paragraph when it sits right below it in the same size and alignment, and the previous
    /// line was broken for lack of space rather than on purpose. The last test keeps menus and lists apart.
    /// </summary>
    private static bool Continues(List<TextLine> group, TextLine next)
    {
        var last = group[^1];
        PixelRect a = last.Bounds, b = next.Bounds;
        double height = (a.Height + b.Height) / 2.0;
        if (Math.Abs(a.Height - b.Height) > height * 0.45) return false;
        if (!SameLanguage(last, next) || !SameSize(last, next)) return false;

        double gap = b.Y - a.Bottom;
        if (gap < -height * 0.4 || gap > height * 0.5) return false;

        double left = group.Min(l => l.Bounds.X), right = group.Max(l => l.Bounds.Right);
        bool leftAligned = Math.Abs(a.X - b.X) < height * 0.8;
        bool centred = Math.Abs(a.CenterX - b.CenterX) < height * 0.6;
        bool firstLineIndent = group.Count == 1 && a.X > b.X && a.X - b.X < height * 3;
        if (!leftAligned && !centred && !firstLineIndent) return false;

        if (a.Width < height * 9) return false;
        double columnWidth = Math.Max(right, b.Right) - Math.Min(left, b.X);
        return a.Width + FirstWordWidth(next) > columnWidth * 0.98;
    }

    /// <summary>
    /// Compares character widths, which tell a heading from its body more reliably than the detected box heights.
    /// </summary>
    private static bool SameSize(TextLine a, TextLine b)
    {
        if (TextLength(a.Text) < 5 || TextLength(b.Text) < 5) return true;
        double x = CharacterWidth(a), y = CharacterWidth(b);
        double tolerance = Scripts.IsCjk(a.Script) ? 0.15 : 0.25;
        return Math.Abs(x - y) <= Math.Max(x, y) * tolerance;
    }

    /// <summary>Length in full-width characters.</summary>
    internal static double TextLength(string text) => text.Sum(c => c < '\u2000' ? 0.5 : 1.0);

    private static double CharacterWidth(TextLine line) => line.Bounds.Width / TextLength(line.Text);

    private static double FirstWordWidth(TextLine line)
    {
        double perCharacter = (double)line.Bounds.Width / line.Text.Length;
        int space = line.Text.IndexOf(' ');
        int characters = Scripts.IsCjk(line.Script) ? 2 : space < 0 ? line.Text.Length : space;
        return (characters + 1) * perCharacter;
    }

    private static bool SameLanguage(TextLine a, TextLine b)
    {
        if (a.Script == b.Script) return true;
        if (!Scripts.IsCjk(a.Script) || !Scripts.IsCjk(b.Script)) return false;
        // Japanese can go a few characters without kana; a longer run of pure Han characters is Chinese.
        return Scripts.Letters((a.Script == Script.Han ? a : b).Text) <= 7;
    }

    private static TextBlock ToBlock(List<TextLine> lines)
    {
        var text = new StringBuilder(lines[0].Text);
        foreach (var line in lines.Skip(1))
        {
            if (!Scripts.IsCjk(Scripts.Of(text[^1])) && !Scripts.IsCjk(Scripts.Of(line.Text[0])) && !IsWidePunctuation(text[^1]))
                text.Append(' ');
            text.Append(line.Text);
        }
        string joined = text.ToString();
        return new TextBlock(joined, lines, lines.Select(l => l.Bounds).Aggregate((a, b) => a.Union(b)), Scripts.Dominant(joined));
    }

    private static bool IsWidePunctuation(char c) => c is >= '\u3000' and <= '\u303F' or >= '\uFF00' and <= '\uFF65';
}
