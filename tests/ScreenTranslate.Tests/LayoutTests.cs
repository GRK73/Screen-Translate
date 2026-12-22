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
        Assert.InRange(Surroundings.FreeSpace(image, block, blue, false, 1), 10, 20);
        Assert.InRange(Surroundings.FreeSpace(image, block, blue, false, -1), 1, 10);
    }

    // A button from x = 50 to 250 with text on it; the detected box is a little wider than the text.
    [Theory]
    [InlineData(100, 100, null, true)]
    [InlineData(66, 100, null, false)]
    [InlineData(100, 100, 220, false)]   // something else on the right, such as an arrow
    public void ASingleLineIsCentredBetweenEqualMargins(int x, int width, int? other, bool expected)
    {
        Rgb white = new(255, 255, 255), blue = new(0, 100, 200);
        var image = Fill(400, 60, white);
        Paint(image, new PixelRect(50, 10, 200, 40), blue);
        for (int stroke = x; stroke < x + width; stroke += 9) Paint(image, new PixelRect(stroke, 22, 1, 14), white);
        if (other is { } position) Paint(image, new PixelRect(position, 24, 3, 6), white);
        var bounds = PixelRect.FromEdges(x - 6, 18, x + width + 3, 40);
        Assert.Equal(expected, Surroundings.IsCentred(image, Block(bounds), blue));
    }

    [Theory]
    [InlineData(43, 43)]   // the tail of a y, three pixels out of the box
    [InlineData(40, 40)]
    [InlineData(80, 40)]   // not text any more
    public void TailsBelowTheBoxAreCoveredToo(int strokeBottom, int expected)
    {
        var image = Fill(200, 100, new Rgb(255, 255, 255));
        Paint(image, PixelRect.FromEdges(60, 22, 62, strokeBottom), new Rgb(0, 0, 0));
        Assert.Equal(PixelRect.FromEdges(50, 20, 150, expected), Surroundings.WithTails(image, Block(new PixelRect(50, 20, 100, 20)), new Rgb(255, 255, 255)));
    }

    [Fact]
    public void AParagraphIsCentredWhenItsLinesShareTheirCentre()
    {
        var image = Fill(400, 100, new Rgb(255, 255, 255));
        var white = new Rgb(255, 255, 255);
        Assert.True(Surroundings.IsCentred(image, Block(new(50, 10, 200, 20), new(90, 34, 120, 20)), white));
        Assert.False(Surroundings.IsCentred(image, Block(new(50, 10, 200, 20), new(50, 34, 120, 20)), white));
        Assert.False(Surroundings.IsCentred(image, Block(new(70, 10, 180, 20), new(50, 34, 200, 20)), white));
    }

    // Original letters from 106 to 194 in a box from 100 to 200, with 30 pixels free on the left and 60 on the right.
    private static TranslatedBlock Translated(string korean, bool centred) =>
        new("text", korean, true, new PixelRect(100, 10, 100, 20), new LetterPosition(106, 194, 18), centred, 30, 60, 0,
            new Appearance(new Rgb(0, 0, 0), new Rgb(255, 255, 255), 10), TranslationSource.Model);

    [Fact]
    public void CentredTextGrowsToBothSides()
    {
        var place = Translated("가나다라마바사아자차카타", true).Place(Measure, default);
        Assert.Equal((90, 120), (place.TextX, place.TextWidth));
        Assert.Equal((90, 120), (place.X, place.Width));
    }

    [Fact]
    public void KoreanLettersStartWhereTheOriginalOnesDo()
    {
        // The font leaves 1 pixel before a letter.
        var letters = new KoreanLetters(0, 0.1);
        var place = Translated("파일", false).Place(Measure, letters);
        Assert.Equal((105, 100, 100), (place.TextX, place.X, place.Width));

        // Grows to the right first: 95 + 60 pixels, then to the left.
        Assert.Equal(105, Translated("가나다라마바사아자차카타파하", false).Place(Measure, letters).TextX);
        place = Translated("가나다라마바사아자차카타파하가나다", false).Place(Measure, letters);
        Assert.Equal(260, place.TextX + place.TextWidth);
        Assert.Equal(90, place.TextX);
        Assert.Equal((90, 170), (place.X, place.Width));
    }

    [Fact]
    public void KoreanLettersAreLevelWithTheOriginal() =>
        // A line is 13 high; its letters are 1 pixel below its middle, so they end up at 18.
        Assert.Equal(18 - 1 - 6.5, Translated("파일", false).Place(Measure, new KoreanLetters(0.1, 0)).TextY, 6);

    [Theory]
    [InlineData("Hope", 30, 43)]   // capitals from 30 to 40, the tail of the p down to 43
    [InlineData("Hold", 30, 40)]
    public void FindsTheLettersInTheBox(string word, int top, int bottom)
    {
        var image = Fill(200, 100, new Rgb(255, 255, 255));
        Paint(image, PixelRect.FromEdges(60, top, 62, 40), new Rgb(0, 0, 0));
        Paint(image, PixelRect.FromEdges(140, 33, 142, bottom), new Rgb(0, 0, 0));
        var line = new TextLine(word, 1, PixelRect.FromEdges(50, 24, 150, 46), Script.Latin);
        var letters = new Appearance(new Rgb(255, 255, 255), new Rgb(0, 0, 0), 14).Locate(image, new TextBlock(word, [line], line.Bounds, line.Script));
        Assert.Equal((60, 142), (letters.Left, letters.Right));
        Assert.Equal(35, letters.Middle, 0.5);
    }

    private static TextBlock Block(params PixelRect[] lines) =>
        new("text", [.. lines.Select(l => new TextLine("text", 1, l, Script.Latin))], lines.Aggregate((a, b) => a.Union(b)), Script.Latin);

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
