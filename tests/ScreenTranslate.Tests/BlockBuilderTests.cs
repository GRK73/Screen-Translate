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
    public void KeepsJapaneseListItemsApart()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("人気アニメの続編が制作決定", 712, 94, 175, 20),
            Line("大雪の影響で新幹線に遅れ", 712, 129, 162, 20),
            Line("•初詣の混雑予想を公開", 698, 164, 150, 20),
        ]);
        Assert.Equal(["人気アニメの続編が制作決定", "大雪の影響で新幹線に遅れ", "初詣の混雑予想を公開"], blocks.Select(b => b.Text));
        Assert.True(blocks[2].Bounds.X > 700);
    }

    [Fact]
    public void KeepsJapaneseAndChineseApart()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("ゲームを終了してもよろしいですか？保存していないデータは失われます。", 20, 674, 500, 20),
            Line("您的订单已发货，预计三天内送达。", 20, 702, 240, 20),
        ]);
        Assert.Equal(2, blocks.Count);
    }

    [Fact]
    public void AttachesASingleWrappedCharacter()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("新型ゲーム機、来春に発売へ価格は据え置きの見通", 20, 66, 640, 36),
            Line("し", 20, 101, 36, 36),
        ]);
        Assert.EndsWith("見通し", Assert.Single(blocks).Text);
    }

    [Fact]
    public void KeepsHeadingAndBodyApart()
    {
        var blocks = BlockBuilder.Build(
        [
            Line("Update could not be installed", 342, 97, 328, 27),
            Line("The update failed because another program is using", 340, 126, 330),
        ]);
        Assert.Equal(2, blocks.Count);
    }
}
