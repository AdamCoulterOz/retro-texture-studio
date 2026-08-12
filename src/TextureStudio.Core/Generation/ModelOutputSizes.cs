namespace TextureStudio.Core.Generation;

/// <summary>The size a model will actually return, and how to ask it for that.</summary>
/// <param name="Width">Pixels the reply will be, as best the model's own rules can be
/// predicted.</param>
/// <param name="Height">As above.</param>
/// <param name="ApiSize">The value the provider's <c>size</c> field wants — precise dimensions
/// where the model takes them ("2464x3904"), a tier name where it does not ("4K").</param>
/// <param name="AspectRatio">Companion to a tiered size, for providers that pick dimensions from
/// a tier plus a ratio. Null when the size is already precise.</param>
/// <param name="Exact">False when the model rounded the request to something it supports, so
/// the caller knows the sheet and the reply will not be the same size.</param>
public sealed record ModelOutputSize(
    int Width, int Height, string ApiSize, string? AspectRatio = null, bool Exact = true);

/// <summary>What each image model can actually emit.
///
/// The studio composes a sheet at whatever size its grid works out to, which is almost never one
/// of a provider's round numbers. Asking for the nearest tier and hoping was fine while every
/// tile was a 64px square and every sheet a tidy power of two; with tiles of mixed shapes a
/// sheet lands anywhere, so the size has to be negotiated rather than assumed.
///
/// Two shapes of answer, because providers differ:
///
/// - <b>OpenAI gpt-image-2</b> takes precise dimensions on 16px multiples, so it is told exactly
///   what to paint and the reply matches the sheet pixel for pixel.
/// - <b>Gemini</b> takes a tier (1K/2K/4K) and one of a fixed set of aspect ratios; arbitrary
///   dimensions are not offered. The closest of those is chosen and <see cref="ModelOutputSize.Exact"/>
///   says so, which is what lets the slicer's proportional mapping do the rest.</summary>
public static class ModelOutputSizes
{
    /// <summary>gpt-image-2's ceiling per edge, and the granularity it rounds to.</summary>
    private const int OpenAiMaxEdge = 3840;

    private const int OpenAiEdgeStep = 16;

    /// <summary>Everything before gpt-image-2 returns one square and nothing else.</summary>
    private const int LegacyOpenAiEdge = 1024;

    /// <summary>Gemini's tiers, largest edge each stands for at 1:1.</summary>
    private static readonly (string Name, int Edge)[] GeminiTiers =
        [("1K", 1024), ("2K", 2048), ("4K", 4096)];

    /// <summary>The aspect ratios Gemini's imageConfig accepts, as width/height.</summary>
    private static readonly (string Name, double Ratio)[] GeminiAspects =
    [
        ("1:1", 1.0), ("2:3", 2.0 / 3), ("3:2", 3.0 / 2), ("3:4", 3.0 / 4), ("4:3", 4.0 / 3),
        ("4:5", 4.0 / 5), ("5:4", 5.0 / 4), ("9:16", 9.0 / 16), ("16:9", 16.0 / 9),
        ("21:9", 21.0 / 9),
    ];

    /// <summary>Largest edge this model will return — the ceiling a sheet has to plan under.</summary>
    public static int MaxEdge(string modelId)
    {
        if (!OpenAiImageClient.IsOpenAiModel(modelId))
        {
            return GeminiTiers[^1].Edge;
        }
        return modelId.StartsWith("gpt-image-2", StringComparison.OrdinalIgnoreCase)
            ? OpenAiMaxEdge
            : LegacyOpenAiEdge;
    }

    /// <summary>What to ask <paramref name="modelId"/> for, given the sheet actually composed.</summary>
    public static ModelOutputSize Resolve(string modelId, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "A sheet has a positive size.");
        }
        return OpenAiImageClient.IsOpenAiModel(modelId)
            ? ResolveOpenAi(modelId, width, height)
            : ResolveGemini(width, height);
    }

    private static ModelOutputSize ResolveOpenAi(string modelId, int width, int height)
    {
        if (!modelId.StartsWith("gpt-image-2", StringComparison.OrdinalIgnoreCase))
        {
            return new ModelOutputSize(
                LegacyOpenAiEdge, LegacyOpenAiEdge, $"{LegacyOpenAiEdge}x{LegacyOpenAiEdge}",
                Exact: width == LegacyOpenAiEdge && height == LegacyOpenAiEdge);
        }

        // Scale down as one, so clamping the long edge does not change the sheet's shape.
        var scale = Math.Min(1.0, (double)OpenAiMaxEdge / Math.Max(width, height));
        var w = Snap((int)Math.Round(width * scale));
        var h = Snap((int)Math.Round(height * scale));
        return new ModelOutputSize(w, h, $"{w}x{h}", Exact: w == width && h == height);

        // Away-from-zero, not the default banker's rounding: 1000px would otherwise land on 992
        // rather than 1008 because 62.5 rounds to even, which is a surprising place for a sheet
        // to lose eight pixels.
        static int Snap(int edge) => Math.Clamp(
            (int)Math.Round((double)edge / OpenAiEdgeStep, MidpointRounding.AwayFromZero) * OpenAiEdgeStep,
            OpenAiEdgeStep, OpenAiMaxEdge);
    }

    private static ModelOutputSize ResolveGemini(int width, int height)
    {
        var wanted = (double)width / height;
        var aspect = GeminiAspects.MinBy(a => Math.Abs(Math.Log(a.Ratio / wanted)));

        // The smallest tier that still covers the sheet's long edge; the largest when none does,
        // because returning less than asked beats refusing.
        var longest = Math.Max(width, height);
        var tier = GeminiTiers.FirstOrDefault(t => t.Edge >= longest, GeminiTiers[^1]);

        var (w, h) = aspect.Ratio >= 1
            ? (tier.Edge, (int)Math.Round(tier.Edge / aspect.Ratio))
            : ((int)Math.Round(tier.Edge * aspect.Ratio), tier.Edge);
        return new ModelOutputSize(
            w, h, tier.Name, aspect.Name, Exact: w == width && h == height);
    }
}
