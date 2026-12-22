using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Core.Layout;

/// <summary>One or more lines that form a single sentence, label or paragraph.</summary>
public sealed record TextBlock(string Text, IReadOnlyList<TextLine> Lines, PixelRect Bounds, Script Script)
{
    public double LineHeight => Lines.Average(l => l.Bounds.Height);
}
