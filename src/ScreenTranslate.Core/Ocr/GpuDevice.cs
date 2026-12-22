using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.EP.WebGpu;

namespace ScreenTranslate.Core.Ocr;

/// <summary>A graphics card that runs the OCR models through WebGPU (Direct3D 12 on Windows, Vulkan on Linux).</summary>
internal sealed class GpuDevice
{
    private static readonly Lazy<OrtEpDevice?> Device = new(Find);

    private GpuDevice() { }

    /// <summary>All models share the card, which runs one of them at a time.</summary>
    public Lock Lock { get; } = new();

    /// <summary>Why no graphics card can be used, or null.</summary>
    public static string? Problem { get; private set; }

    public static GpuDevice? TryOpen() => Device.Value is null ? null : new GpuDevice();

    private static OrtEpDevice? Find()
    {
        try
        {
            var environment = OrtEnv.Instance();
            environment.RegisterExecutionProviderLibrary("webgpu", WebGpuEp.GetLibraryPath());
            var device = environment.GetEpDevices().FirstOrDefault(d => d.EpName == WebGpuEp.GetEpName());
            if (device is null) Problem = "no graphics card found";
            return device;
        }
        catch (Exception e) when (e is OnnxRuntimeException or DllNotFoundException or FileNotFoundException)
        {
            Problem = e.Message;
            return null;
        }
    }

    public InferenceSession CreateSession(byte[] model)
    {
        using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.AppendExecutionProvider(OrtEnv.Instance(), [Device.Value!], new Dictionary<string, string>
        {
            ["powerPreference"] = "high-performance",
            ["validationMode"] = "disabled",
        });
        return new InferenceSession(model, options);
    }

    public const string BestCharacter = "best_character", BestScore = "best_score";

    /// <summary>
    /// Adds two outputs to a recognition model: the most likely character of every step and its probability. The model
    /// itself returns the probabilities of all 18,000 characters, several megabytes per line to copy from the card.
    /// </summary>
    /// <param name="output">Name of the model's own output, [lines, steps, characters].</param>
    public static byte[] WithBestCharacter(byte[] model, string output)
    {
        // ONNX files are protocol buffers, where a message appended to another one is merged into it.
        // The numbers are the fields of ModelProto, GraphProto, NodeProto, AttributeProto and ValueInfoProto.
        byte[] graph =
        [
            .. Message(1, [.. Text(1, output), .. Text(2, BestCharacter), .. Text(3, BestCharacter), .. Text(4, "ArgMax"), .. Number("axis", 2), .. Number("keepdims", 0)]),
            .. Message(1, [.. Text(1, output), .. Text(2, BestScore), .. Text(3, BestScore), .. Text(4, "ReduceMax"), .. Numbers("axes", 2), .. Number("keepdims", 0)]),
            .. Output(BestCharacter, type: 7),
            .. Output(BestScore, type: 1),
        ];
        return [.. model, .. Message(7, graph)];

        static byte[] Output(string name, int type) => Message(12, [.. Text(1, name), .. Message(2, Message(1, Integer(1, type)))]);
        static byte[] Number(string name, int value) => Message(5, [.. Text(1, name), .. Integer(3, value), .. Integer(20, 2)]);
        static byte[] Numbers(string name, int value) => Message(5, [.. Text(1, name), .. Integer(8, value), .. Integer(20, 7)]);
        static byte[] Text(int field, string value) => Message(field, Encoding.UTF8.GetBytes(value));
        static byte[] Message(int field, byte[] content) => [.. Variable(field << 3 | 2), .. Variable(content.Length), .. content];
        static byte[] Integer(int field, int value) => [.. Variable(field << 3), .. Variable(value)];

        static byte[] Variable(int value)
        {
            var bytes = new List<byte>();
            for (; value > 127; value >>= 7) bytes.Add((byte)(value & 127 | 128));
            return [.. bytes, (byte)value];
        }
    }
}
