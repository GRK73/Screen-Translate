namespace ScreenTranslate.Core.Translation;

/// <summary>
/// Receives a text and its translation, repeatedly while that is being written and once when it is complete. Returns
/// false when an unfinished translation is not needed any more, which makes room for the next text.
/// </summary>
public delegate bool TranslationProgress(string text, string korean, bool isComplete);

public interface ITranslator : IDisposable
{
    /// <summary>
    /// Translates texts into Korean, several at a time, until <paramref name="next"/> has no more. It is asked again
    /// whenever there is room, so what is urgent can change while the translation runs.
    /// </summary>
    Task TranslateAsync(Func<string?> next, TranslationProgress onTranslated, CancellationToken cancellation);
}

public static class TranslatorExtensions
{
    public static Task TranslateAsync(this ITranslator translator, IEnumerable<string> texts, TranslationProgress onTranslated, CancellationToken cancellation)
    {
        var queue = new Queue<string>(texts);
        return translator.TranslateAsync(() => queue.TryDequeue(out var text) ? text : null, onTranslated, cancellation);
    }
}
