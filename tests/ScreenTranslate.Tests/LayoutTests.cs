using ScreenTranslate.Core;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Tests;

public class LayoutTests
{
    // Every character is as wide as the font size, lines are 1.3 em high.
    private static TextSize Measure(string text, double size, double maxWidth)
    {
        int perLine = Math.Max(1, (int)(maxWidth / size)), lines = (text.Length + perLine - 1) / perLine;
        return new TextSize(Math.Min(text.Length, perLine) * size, lines * size * 1.3);
    }

    [Fact]
    public void KeepsSizeWhenItFits() =>
        Assert.Equal(new FittedText(14, 100, 20), TextFitter.Fit("파일", 100, 20, 160, 40, 14, Measure));

    [Fact]
    public void WidensBeforeShrinkingMuch()
    {
        var fit = TextFitter.Fit("가나다라마바사아자차", 100, 20, 160, 40, 14, Measure);
        Assert.Equal(14, fit.FontSize);
        Assert.Equal(140, fit.Width);
    }

    [Fact]
    public void UsesASecondLineBeforeShrinkingMuch()
    {
        var fit = TextFitter.Fit("가나다라마바사아자차", 100, 20, 100, 40, 14, Measure);
        Assert.Equal(14, fit.FontSize);
        Assert.InRange(fit.Height, 36, 40);
    }

    [Fact]
    public void ShrinksWhenThereIsNoRoom()
    {
        var fit = TextFitter.Fit("가나다라마바사아자차", 100, 20, 100, 20, 14, Measure);
        Assert.InRange(fit.FontSize, 9, 10);
        Assert.Equal(100, fit.Width);
    }

    [Fact]
    public void GrowthStopsAtTheEdgeOfTheBubble()
    {
        var image = Fill(300, 40, new Rgb(20, 20, 20));
        Paint(image, new PixelRect(10, 0, 130, 40), new Rgb(43, 82, 120));
        var block = new TextBlock("text", [new TextLine("text", 1, new PixelRect(20, 10, 100, 20), Script.Latin)], new PixelRect(20, 10, 100, 20), Script.Latin);
        var blue = new Rgb(43, 82, 120);
        Assert.InRange(ScreenTranslator.FreeSpace(image, block, blue, 1), 10, 20);
        Assert.InRange(ScreenTranslator.FreeSpace(image, block, blue, -1), 1, 10);
    }

    [Fact]
    public void SamplesColours()
    {
        var image = Fill(100, 30, new Rgb(255, 255, 255));
        for (int x = 14; x < 90; x += 8) Paint(image, new PixelRect(x, 8, 2, 12), new Rgb(200, 0, 0));
        var line = new TextLine("Illl", 1, new PixelRect(10, 4, 84, 20), Script.Latin);
        var look = Appearance.Sample(image, new TextBlock(line.Text, [line], line.Bounds, line.Script));
        Assert.Equal(new Rgb(255, 255, 255), look.Background);
        Assert.Equal(new Rgb(200, 0, 0), look.Foreground);
        Assert.InRange(look.FontSize, 14, 18);
    }

    private static ScreenImage Fill(int width, int height, Rgb colour)
    {
        var image = new ScreenImage(width, height, new byte[width * height * 4]);
        Paint(image, new PixelRect(0, 0, width, height), colour);
        return image;
    }

    private static void Paint(ScreenImage image, PixelRect rect, Rgb c)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        for (int x = rect.X; x < rect.Right; x++)
            new[] { c.B, c.G, c.R, (byte)255 }.CopyTo(image.Pixels, (y * image.Width + x) * 4);
    }
}
