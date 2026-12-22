using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Ocr;

namespace ScreenTranslate.Tests;

public class BlockBuilderTests
{
    private static TextLine Line(string text, int x, int y, int width, int height = 22) =>
        new(text, 1, new PixelRect(x, y, width, height), Scripts.Dominant(text));

    [Theory]
    [InlineData("Hello world", true)]
    [InlineData("OK", true)]
    [InlineData("設定", true)]
    [InlineData("오늘 저녁에 시간 되면 같이 밥 먹자", false)]
    [InlineData("Windows 업데이트", false)]
    [InlineData("12:30", false)]
    [InlineData("60 Hz", false)]
    [InlineData("X", false)]
    [InlineData("https://example.com/a", false)]
    [InlineData("example.com", false)]
    [InlineData("C:\\Program Files\\App", false)]
    [InlineData("someone@example.com", false)]
    [InlineData("Не удалось подключиться", false)]
    [InlineData("and/or", false)]
    [InlineData("Done. Restart now", true)]
    public void DecidesWhatNeedsTranslation(string text, bool expected) =>
        Assert.Equal(expected, BlockBuilder.NeedsTranslation(text));

    [Fact]
    public void JoinsWrappedParagraph()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("The update failed because another program is using the file. Close it and try", 340, 138, 505),
            Line("again. If the problem continues, restart your computer and check that you", 339, 159, 496),
            Line("have enough free disk space.", 339, 180, 199),
        ]);
        var block = Assert.Single(blocks);
        Assert.Contains("and try again.", block.Text);
        Assert.Equal(3, block.Lines.Count);
    }

    [Fact]
    public void JoinsJapaneseWithoutSpaces()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("明日の会議は午後3時からに変更になりました。資料は事前に共有フォ", 966, 153, 447, 20),
            Line("ルダへ入れておいてください。", 968, 175, 189, 17),
        ]);
        Assert.Contains("共有フォルダへ", Assert.Single(blocks).Text);
    }

    [Fact]
    public void KeepsMenuItemsApart()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("New Project", 28, 40, 82), Line("Export selected layers", 30, 62, 140),
            Line("Merge visible layers", 30, 84, 130), Line("Flatten image", 30, 106, 90),
        ]);
        Assert.Equal(4, blocks.Count);
    }

    [Fact]
    public void KeepsHeadingAndBodyApart()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("Update could not be installed", 342, 97, 328, 36),
            Line("The update failed because another program is using", 340, 138, 330),
        ]);
        Assert.Equal(2, blocks.Count);
    }
}
