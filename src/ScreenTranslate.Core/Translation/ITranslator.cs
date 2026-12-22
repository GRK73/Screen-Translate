namespace ScreenTranslate.Core.Translation;

public interface ITranslator : IDisposable
{
    /// <summary>Translates texts into Korean, earlier ones first, reporting each as soon as it is done.</summary>
    Task TranslateAsync(IReadOnlyList<string> texts, Action<int, string> onTranslated, CancellationToken cancellation);
}
