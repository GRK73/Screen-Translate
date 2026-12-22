// Developer tool: runs the whole engine on a screenshot file and draws the result, without the Windows app.
//   dotnet run -c Release -- <screenshot.png> <result.png> [model folder]
using LLama.Native;
using ScreenTranslate.Core;
using ScreenTranslate.Core.Imaging;
using ScreenTranslate.Core.Layout;
using ScreenTranslate.Core.Models;
using ScreenTranslate.Core.Ocr;
using ScreenTranslate.Core.Translation;
using SkiaSharp;

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: ScreenTranslate.Cli <screenshot.png> <result.png> [model folder]");
    return 1;
}

NativeLibraryConfig.All.WithLogCallback((level, message) => { if (level >= LLamaLogLevel.Error) Console.Error.Write(message); });

using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
var store = new ModelStore(args.Length > 2 ? args[2] : Path.Combine(Environment.CurrentDirectory, "models"), http);
await store.EnsureAsync([.. ModelCatalog.Ocr, ModelCatalog.DefaultTranslation.File],
    new Progress<DownloadProgress>(p => Console.Error.Write($"\r{p.FileName} {p.Fraction:P0}   ")), default);

using var bitmap = SKBitmap.Decode(args[0]).Copy(SKColorType.Bgra8888);
var image = new ScreenImage(bitmap.Width, bitmap.Height, bitmap.Bytes);

using var ocr = new OcrEngine(store.Root);
using var translator = await LlamaTranslator.LoadAsync(store.PathOf(ModelCatalog.DefaultTranslation.File), LlamaOptions.For(useGpu: false));
var engine = new ScreenTranslator(ocr, Glossary.LoadDefault(), translator);

using var canvas = new SKCanvas(bitmap);
using var typeface = SKFontManager.Default.MatchCharacter('한');
using var sample = new SKFont(typeface, 100);
sample.MeasureText("한글", out var letters);
// Lines are 1.33 em high with the baseline at 1.03 em.
var korean = new KoreanLetters(1.03 + letters.MidY / 100 - 1.33 / 2, letters.Left / 100);
var stats = await engine.TranslateAsync(image, block =>
{
    Console.WriteLine($"[{block.Source,-8}] {block.Original}\n        => {block.Korean}");
    Draw(block);
});
Console.WriteLine(stats);

using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
await using var file = File.Create(args[1]);
data.SaveTo(file);
return 0;

void Draw(TranslatedBlock block)
{
    var (background, foreground, _) = block.Appearance;
    var place = block.Place(Measure, korean);
    using var fill = new SKPaint { Color = new SKColor(background.R, background.G, background.B) };
    using var ink = new SKPaint { Color = new SKColor(foreground.R, foreground.G, foreground.B), IsAntialias = true };
    using var font = new SKFont(typeface, (float)place.FontSize);
    canvas.DrawRect((float)place.X, (float)place.Y, (float)place.Width, (float)place.Height, fill);
    var lines = Wrap(block.Korean, font, place.TextWidth);
    float step = (float)place.FontSize * 1.33f, y = (float)place.TextY + (float)place.FontSize * 1.03f;
    foreach (var line in lines)
    {
        float x = (float)place.TextX + (block.Centred ? ((float)place.TextWidth - font.MeasureText(line)) / 2 : 0);
        canvas.DrawText(line, x, y, SKTextAlign.Left, font, ink);
        y += step;
    }
}

TextSize Measure(string text, double size, double maxWidth)
{
    using var font = new SKFont(typeface, (float)size);
    var lines = Wrap(text, font, maxWidth);
    return new TextSize(lines.Max(l => font.MeasureText(l)), lines.Count * size * 1.33);
}

static List<string> Wrap(string text, SKFont font, double maxWidth)
{
    var lines = new List<string>();
    string current = "";
    foreach (var word in text.Split(' '))
    {
        string candidate = current.Length == 0 ? word : current + " " + word;
        if (current.Length > 0 && font.MeasureText(candidate) > maxWidth)
        {
            lines.Add(current);
            current = word;
        }
        else current = candidate;
    }
    lines.Add(current);
    return lines;
}
