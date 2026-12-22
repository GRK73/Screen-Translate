using System.Numerics.Tensors;
using LLama.Native;

namespace ScreenTranslate.Core.Translation;

/// <summary>
/// Picks the most likely token with a small penalty on recently used ones. Gives the same tokens as llama.cpp's own
/// penalty and greedy samplers without first building a list of the whole vocabulary for every token.
/// </summary>
internal sealed class GreedySampler
{
    private const float RepeatPenalty = 1.05f;
    private const int Window = 64;

    private readonly Queue<LLamaToken> _recent = new(Window);
    private readonly HashSet<LLamaToken> _distinct = new(Window);

    /// <param name="logits">Scores of all tokens; changed by this call.</param>
    public LLamaToken Pick(Span<float> logits)
    {
        _distinct.Clear();
        foreach (var token in _recent)
        {
            if (!_distinct.Add(token)) continue;
            ref float score = ref logits[(int)token];
            score = score <= 0 ? score * RepeatPenalty : score / RepeatPenalty;
        }
        LLamaToken best = TensorPrimitives.IndexOfMax(logits);
        if (_recent.Count == Window) _recent.Dequeue();
        _recent.Enqueue(best);
        return best;
    }
}
