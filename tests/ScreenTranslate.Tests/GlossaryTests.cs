using ScreenTranslate.Core.Translation;

namespace ScreenTranslate.Tests;

public class GlossaryTests
{
    private static readonly Glossary Default = Glossary.LoadDefault();

    [Theory]
    [InlineData("File", "파일")]
    [InlineData("save as...", "다른 이름으로 저장...")]
    [InlineData("Undo", "실행 취소")]
    [InlineData("保存(S)", "저장(S)")]
    [InlineData("名前を付けて保存(A)...", "다른 이름으로 저장(A)...")]
    [InlineData("Password:", "비밀번호:")]
    [InlineData("加入购物车", "장바구니에 담기")]
    public void FindsLabels(string text, string korean) => Assert.Equal(korean, Default.Find(text));

    [Theory]
    [InlineData("File not found")]
    [InlineData("Open the door")]
    [InlineData("...")]
    public void LeavesSentencesToTheModel(string text) => Assert.Null(Default.Find(text));
}
