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

    /// <summary>gpt-image-2's pixel budget: width×height must sit inside this window
    /// (1024×640 through 3840×2160). The floor is what rejected a 592×592 sheet with
    /// "below the current minimum pixel budget"; the ceiling means the edge cap alone is
    /// not the whole story — 3840×3840 is over budget even though each edge is legal.</summary>
    private const long OpenAiMinPixels = 655_360;

    private const long OpenAiMaxPixels = 8_294_400;

    /// <summary>The largest legal SQUARE for gpt-image-2 — the pixel ceiling binds before
    /// the edge cap does (√8,294,400 ≈ 2880, itself a 16px multiple).</summary>
    private const int OpenAiMaxSquareEdge = 2880;

    /// <summary>Everything before gpt-image-2 returns one square and nothing else.</summary>
    private const int LegacyOpenAiEdge = 1024;

    /// <summary>Gemini's tiers. The number is the edge at 1:1, and the tier is really a
    /// <i>pixel budget</i> of that squared rather than a cap on the long edge: 1K is 1024×1024
    /// at 1:1, 1344×768 at 16:9 and 1536×640 at 21:9 — all within a few percent of one
    /// megapixel. Treating the tier as a long-edge limit under-asked by a third on wide
    /// sheets.</summary>
    private static readonly (string Name, int Edge)[] GeminiTiers =
        [("512", 512), ("1K", 1024), ("2K", 2048), ("4K", 4096)];

    /// <summary>Every aspect ratio Gemini's imageConfig accepts, as width/height. The extremes
    /// are what make this worth searching: a sheet three times taller than it is wide has a 1:4
    /// to land on rather than being forced square.</summary>
    private static readonly (string Name, double Ratio)[] GeminiAspects =
    [
        ("1:1", 1.0),
        ("1:4", 1.0 / 4), ("1:8", 1.0 / 8), ("4:1", 4.0), ("8:1", 8.0),
        ("2:3", 2.0 / 3), ("3:2", 3.0 / 2), ("3:4", 3.0 / 4), ("4:3", 4.0 / 3),
        ("4:5", 4.0 / 5), ("5:4", 5.0 / 4),
        ("9:16", 9.0 / 16), ("16:9", 16.0 / 9), ("21:9", 21.0 / 9),
    ];

    /// <summary>Gemini rounds its own dimensions to tidy numbers (16:9 at 1K is 1344×768, not
    /// the 1365×768 the budget alone implies), so predictions are snapped the same way. They
    /// stay predictions: the slicer maps whatever actually arrives proportionally, so a few
    /// pixels either way cost nothing.</summary>
    private const int GeminiEdgeStep = 16;

    /// <summary>Largest edge this model will return for a <i>square</i> sheet — the ceiling the
    /// layout plans under, since the canvas is square today.
    ///
    /// A per-edge cap for OpenAI, where that is what the API enforces. For Gemini it is the top
    /// tier's 1:1 edge: the budget is an area, so a wide sheet could legitimately go past this on
    /// its long edge. When canvases stop being square this wants to become an area.</summary>
    public static int MaxEdge(string modelId)
    {
        if (!OpenAiImageClient.IsOpenAiModel(modelId))
        {
            return GeminiTiers[^1].Edge;
        }
        // The square ceiling, not the per-edge one: the planner asks this for a square
        // canvas, and the pixel budget outlaws a 3840 square long before the edge cap does.
        // The prefix deliberately covers the 2.5 generation (sunburst, flare): OpenAI
        // documents the same budget, edge cap, 16px grid and 3:1 limit for it.
        return modelId.StartsWith("gpt-image-2", StringComparison.OrdinalIgnoreCase)
            ? OpenAiMaxSquareEdge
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

        // One uniform scale keeps the sheet's shape: down for the edge cap and the pixel
        // budget's ceiling, up for its floor. A small sheet is asked for LARGER than
        // composed and the slicer maps the reply back proportionally — same contract as a
        // Gemini tier overshooting. (Within the API's 3:1 aspect limit the floor is always
        // reachable without breaking the edge cap, so the two never fight.)
        var pixels = (double)width * height;
        var scale = Math.Min(1.0, (double)OpenAiMaxEdge / Math.Max(width, height));
        scale = Math.Min(scale, Math.Sqrt(OpenAiMaxPixels / pixels));
        scale = Math.Max(scale, Math.Sqrt(OpenAiMinPixels / pixels));
        var w = Snap((int)Math.Round(width * scale));
        var h = Snap((int)Math.Round(height * scale));
        // Snapping to the 16px grid can land a step outside the budget window; nudge the
        // axis that disturbs the shape least back inside. Steps are 16px against a window
        // 12× wide, so each loop settles within a couple of iterations.
        //
        // Under the floor, both one-step growths are tried and the one nearer the SHEET's own
        // shape wins — measured against the requested width/height, not the snapped size, as
        // ResolveGemini does. Growing the short edge is usually right but not always: 600×1000
        // snaps to 624×1040, and 624×1056 keeps 3:5 better than 640×1040 does. On an exact tie
        // the short edge grows, as it always has. Both candidates are legal by construction:
        // w and h are 16px multiples and the guard holds the longer one at or below
        // 3840 − 16, so either +16 stays on the grid and inside the edge cap; and a sheet
        // under 655,360 px gains at most 16 × 3840 from one step, nowhere near the ceiling.
        while ((long)w * h < OpenAiMinPixels && Math.Max(w, h) < OpenAiMaxEdge)
        {
            var shape = CompareShapeError(
                w + OpenAiEdgeStep, h, w, h + OpenAiEdgeStep, width, height);
            var growWidth = shape != 0 ? shape < 0 : w <= h;
            if (growWidth) { w += OpenAiEdgeStep; } else { h += OpenAiEdgeStep; }
        }
        while ((long)w * h > OpenAiMaxPixels)
        {
            if (w >= h) { w -= OpenAiEdgeStep; } else { h -= OpenAiEdgeStep; }
        }
        return new ModelOutputSize(w, h, $"{w}x{h}", Exact: w == width && h == height);

        // Away-from-zero, not the default banker's rounding: 1000px would otherwise land on 992
        // rather than 1008 because 62.5 rounds to even, which is a surprising place for a sheet
        // to lose eight pixels.
        static int Snap(int edge) => Math.Clamp(
            (int)Math.Round((double)edge / OpenAiEdgeStep, MidpointRounding.AwayFromZero) * OpenAiEdgeStep,
            OpenAiEdgeStep, OpenAiMaxEdge);

        // Sign of err(a) − err(b), where err(cw, ch) = |ln((cw/ch) ÷ (sheetW/sheetH))| — the
        // log-ratio distance ResolveGemini uses — computed exactly so near-ties (400×1200 is
        // decided by about one part in 4,000) never hinge on floating-point rounding.
        // err = ln(hi/lo) with p = cw·sheetH and q = ch·sheetW, and two such fractions compare
        // by cross-multiplying. Ranges: candidate edges are at most 3840 and sheet edges at most
        // int.MaxValue, so p and q stay below 2^43 in a long; the cross products stay below 2^86,
        // which Int128 holds with room to spare. Every factor is positive, so lo is never zero.
        static int CompareShapeError(int aw, int ah, int bw, int bh, int sheetW, int sheetH)
        {
            var (hiA, loA) = Spread((long)aw * sheetH, (long)ah * sheetW);
            var (hiB, loB) = Spread((long)bw * sheetH, (long)bh * sheetW);
            return ((Int128)hiA * loB).CompareTo((Int128)hiB * loA);

            static (long Hi, long Lo) Spread(long p, long q) => p >= q ? (p, q) : (q, p);
        }
    }

    /// <summary>Pick the tier and ratio whose result sits closest to the sheet.
    ///
    /// Aspect first and resolution second, because they fail differently: a wrong ratio squashes
    /// every sprite on the sheet, while a small tier only costs detail the slicer can rescale.
    /// So the nearest ratio is chosen outright, then the smallest tier that still covers the
    /// sheet — 56 combinations, cheap enough to just search.</summary>
    private static ModelOutputSize ResolveGemini(int width, int height)
    {
        var wanted = (double)width / height;
        // Compared in log space so 8:1 and 1:8 are judged as far from square as each other.
        var aspect = GeminiAspects.MinBy(a => Math.Abs(Math.Log(a.Ratio / wanted)));

        foreach (var tier in GeminiTiers)
        {
            var (w, h) = GeminiSize(tier.Edge, aspect.Ratio);
            if (w >= width && h >= height)
            {
                return new ModelOutputSize(
                    w, h, tier.Name, aspect.Name, Exact: w == width && h == height);
            }
        }
        // Nothing covers it: take the largest and let the slicer scale up, which beats refusing.
        var (bw, bh) = GeminiSize(GeminiTiers[^1].Edge, aspect.Ratio);
        return new ModelOutputSize(bw, bh, GeminiTiers[^1].Name, aspect.Name, Exact: false);
    }

    /// <summary>Dimensions for a tier and ratio: the tier's pixel budget spread over that shape,
    /// snapped to Gemini's own granularity.</summary>
    private static (int Width, int Height) GeminiSize(int edge, double ratio)
    {
        var side = Math.Sqrt(ratio);
        return (Snap(edge * side), Snap(edge / side));

        static int Snap(double value) => Math.Max(
            GeminiEdgeStep,
            (int)Math.Round(value / GeminiEdgeStep, MidpointRounding.AwayFromZero) * GeminiEdgeStep);
    }
}
