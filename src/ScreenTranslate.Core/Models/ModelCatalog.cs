namespace ScreenTranslate.Core.Models;

public sealed record ModelFile(string RelativePath, string Url, long Size);

public sealed record TranslationModel(string Id, string DisplayName, ModelFile File);

/// <summary>Every model file the program uses. Hugging Face downloads are pinned to an exact revision.</summary>
public static class ModelCatalog
{
    public const string Detector = "PP-OCRv6_small_det_onnx";
    public const string MainRecognizer = "PP-OCRv6_small_rec_onnx";
    public const string KoreanRecognizer = "korean_PP-OCRv5_mobile_rec_onnx";

    public static IReadOnlyList<ModelFile> Ocr { get; } =
    [
        .. Paddle(Detector, "28fe5895c24fd108c19eb3e8479f4ab385fbfc62", 9880512, 885),
        .. Paddle(MainRecognizer, "b8f84f0b80c529de40b4fbb3544b84fa7233a513", 21159378, 150579),
        .. Paddle(KoreanRecognizer, "5c6f574b8e2230adf4287b33e736d71b9fabd28e", 13418787, 96039),
    ];

    public static IReadOnlyList<TranslationModel> Translation { get; } =
    [
        // Fine-tuned with the scripts in this repository, see MODEL.md.
        new("hy-mt3-1.8b-tone-q4", "기본 · Hy-MT3 1.8B Q4 파인튜닝 (1.35GB)", new("Hy-MT3-1.8B-tone-Q4_K_M.gguf",
            "https://github.com/GRK73/Screen-Translate/releases/download/model-2/Hy-MT3-1.8B-tone-Q4_K_M.gguf", 1348432064)),
        new("hy-mt3-1.8b-q8", "원본 · Hy-MT3 1.8B Q8 (1.9GB)", Tencent("Hy-MT3-1.8B", "02969629feae5b30a9c084179517a5de188f8862", "Hy-MT3-1.8B-Q8_0.gguf", 1908528448)),
        new("hy-mt3-7b-q4", "고품질 · Hy-MT3 7B Q4 (5.1GB, 그래픽카드 권장)", Tencent("Hy-MT3-7B", "4447cb3fa166b0a9b7219fe942a7fa979ac46423", "Hy-MT3-7B-Q4_K_M.gguf", 5145531232)),
    ];

    public static TranslationModel DefaultTranslation => Translation[0];

    private static ModelFile[] Paddle(string name, string revision, long model, long config) =>
    [
        new($"{name}/inference.onnx", $"https://huggingface.co/PaddlePaddle/{name}/resolve/{revision}/inference.onnx", model),
        new($"{name}/inference.yml", $"https://huggingface.co/PaddlePaddle/{name}/resolve/{revision}/inference.yml", config),
    ];

    private static ModelFile Tencent(string name, string revision, string file, long size) =>
        new(file, $"https://huggingface.co/tencent/{name}-GGUF/resolve/{revision}/{file}", size);
}
