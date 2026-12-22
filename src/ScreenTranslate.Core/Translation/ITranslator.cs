namespace ScreenTranslate.Core.Translation;

public interface ITranslator : IDisposable
{
    /// <summary>
    /// Translates texts into Korean, several at a time, until <paramref name="next"/> has no more. It is asked again
    /// whenever there is room, so what is urgent can change while the translation runs.
    /// </summary>
    /// <param name="onTranslated">Receives the text and its translation as soon as it is done.</param>
    Task TranslateAsync(Func<string?> next, Action<string, string> onTranslated, CancellationToken cancellation);
}

public static class TranslatorExtensions
{
    public static Task TranslateAsync(this ITranslator translator, IEnumerable<string> texts, Action<string, string> onTranslated, CancellationToken cancellation)
    {
        var queue = new Queue<string>(texts);
        return translator.TranslateAsync(() => queue.TryDequeue(out var text) ? text : null, onTranslated, cancellation);
    }
}
