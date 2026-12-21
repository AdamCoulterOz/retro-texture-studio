using TextureStudio.Core.Generation;

namespace TextureStudio.Core.Tests;

/// <summary>Which axis <see cref="ModelOutputSizes"/> grows when snapping to the 16px grid leaves a
/// gpt-image-2 sheet just under the pixel floor.
///
/// The resolver says it will "nudge the axis that disturbs the shape least". When these tests
/// were written (the red phase), the floor loop always grew the SHORTER edge. For 600×1000 that
/// gave 640×1040, but growing the longer edge to 624×1056 is just as legal and stays closer to
/// the sheet's 3:5 shape. The resolver has since been changed to compare both one-step growths
/// against the sheet's shape, so the defect rows below are expected to pass now and act as
/// regressions. Shape distance here is |ln(candidate ratio ÷ sheet ratio)|, the measure
/// ResolveGemini already uses. CoreReviewBoundaryTests adds a case where the nudge takes two
/// steps.
///
/// These tests pin the resolver's own private constants (16px grid, 3840 edge cap,
/// 655,360–8,294,400 pixel window, mirrored below) and the rule stated in its comment. They do
/// not claim anything about what the provider's API requires today, and they do not test sheets
/// beyond 3:1. Every expectation was worked out by hand and is noted beside the test.</summary>
public class ModelOutputAspectFloorTests
{
    private const string Model = "gpt-image-2";

    // Mirrors of ModelOutputSizes' private constants. These describe the code, not the API.
    private const int Step = 16;
    private const int MaxEdge = 3840;
    private const long MinPixels = 655_360;
    private const long MaxPixels = 8_294_400;

    // ---- the defect (red before the floor nudge compared both axes; now a regression) ----

    /// <summary>600×1000 (3:5) is 600,000 px, below the floor. Hand-worked:
    /// scale = √(655,360 / 600,000) ≈ 1.045116, giving 627.07 × 1045.12. That rounds to
    /// 627 × 1045 and snaps to 624 × 1040 (39 and 65 steps), still under the floor at 648,960 px.
    /// The two one-step fixes are:
    ///   grow width  → 640×1040 = 665,600 px, ratio 8/13,  |ln| = ln(40/39) ≈ 0.02532
    ///   grow height → 624×1056 = 658,944 px, ratio 13/22, |ln| = ln(66/65) ≈ 0.01527
    /// Both are legal, and growing the height disturbs the shape less. The pre-fix
    /// short-edge rule returned 640×1040. The transposed sheet is the mirror image.</summary>
    [Theory]
    [InlineData(600, 1000, 624, 1056)]
    [InlineData(1000, 600, 1056, 624)]
    public void FloorNudge_GrowsTheAxisThatKeepsTheSheetsShape(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var size = ModelOutputSizes.Resolve(Model, width, height);

        Assert.Equal($"{expectedWidth}x{expectedHeight}", size.ApiSize);
        Assert.Equal(expectedWidth, size.Width);
        Assert.Equal(expectedHeight, size.Height);
        Assert.False(size.Exact);
        AssertLegal(size);
    }

    // ---- the counterexample's arithmetic, without calling the resolver ----

    /// <summary>Checks that the review's claim holds on its own terms. The snapped point is under
    /// the floor, both one-step candidates are inside every limit, and growing the long edge is
    /// strictly closer to 3:5. This needs no production code, so it was green during the red
    /// phase and stays green.</summary>
    [Fact]
    public void Counterexample_LongEdgeCandidateIsLegalAndCloserToTheSheet()
    {
        Assert.True(624L * 1040 < MinPixels);   // 648,960: the floor loop does run

        Assert.True(IsLegal(640, 1040));        // what the pre-fix short-edge rule picked
        Assert.True(IsLegal(624, 1056));        // what it passed over

        Assert.True(CloserToShape(624, 1056, than: (640, 1040), sheetWidth: 600, sheetHeight: 1000));
        Assert.True(CloserToShape(1056, 624, than: (1040, 640), sheetWidth: 1000, sheetHeight: 600));
    }

    /// <summary>The opposite case, which proves the fix can't be "always grow the long edge".
    /// For 400×1200 (1:3): scale = √(655,360 / 480,000) ≈ 1.168475, giving 467.39 × 1402.17.
    /// That rounds to 467 × 1402 and snaps to 464 × 1408 (29 and 88 steps), under the floor at
    /// 653,312 px. The two candidates are:
    ///   grow width  → 480×1408 = 675,840 px, |ln| = ln(45/44) ≈ 0.022473
    ///   grow height → 464×1424 = 660,736 px, |ln| = ln(89/87) ≈ 0.022729
    /// Growing the short edge wins, by one unit in the cross-multiplication (3915 vs 3916).</summary>
    [Fact]
    public void Control_ShortEdgeCandidateIsCloserForAOneToThreeSheet()
    {
        Assert.True(464L * 1408 < MinPixels);
        Assert.True(IsLegal(480, 1408));
        Assert.True(IsLegal(464, 1424));
        Assert.True(CloserToShape(480, 1408, than: (464, 1424), sheetWidth: 400, sheetHeight: 1200));
    }

    // ---- non-regression controls (green before the fix, and must stay green after it) ----

    /// <summary>Where growing the short edge really is closer (see the arithmetic control above),
    /// the result must not change. If a fix measured shape against the SNAPPED 464×1408 instead
    /// of the sheet, it would choose 464×1424 here. That would be wrong: the sheet's own shape is
    /// the target, as it is in ResolveGemini.</summary>
    [Theory]
    [InlineData(400, 1200, 480, 1408)]
    [InlineData(1200, 400, 1408, 480)]
    public void FloorNudge_KeepsShortEdgeGrowthWhereThatIsCloser(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var size = ModelOutputSizes.Resolve(Model, width, height);

        Assert.Equal($"{expectedWidth}x{expectedHeight}", size.ApiSize);
        Assert.False(size.Exact);
        AssertLegal(size);
    }

    /// <summary>When the snapped size already clears the floor, the nudge loop never runs.
    /// 128×256: scale = √20 ≈ 4.472136, giving 572.43 × 1144.87. That rounds to 572 × 1145 and
    /// snaps to 576 × 1152 (36 and 72 steps), which is 663,552 px, already over the floor. The
    /// 1:2 shape comes through exactly.</summary>
    [Fact]
    public void FloorScale_ThatClearsTheFloorOnItsOwnIsNotNudged()
    {
        var size = ModelOutputSizes.Resolve(Model, 128, 256);

        Assert.Equal("576x1152", size.ApiSize);
        Assert.False(size.Exact);
        AssertLegal(size);
    }

    /// <summary>Squares stay square. The floor scale puts every square under the floor at
    /// √655,360 ≈ 809.54 per edge. That rounds to 810 and snaps to 816, and 816² = 665,856 is
    /// over the floor, so the loop never runs. The loop's tie branch (w == h) can't be reached
    /// from Resolve at all. A snapped square of 800 or less is under the floor, but getting one
    /// needs both scaled edges below 808, and 808² = 652,864 is below the floor the scale aims
    /// for. So there is no tie case to pin. What can be pinned is that squares come out
    /// square.</summary>
    [Theory]
    [InlineData(592, 592)]   // the sheet the API refused (StardewTests covers the floor itself)
    [InlineData(800, 800)]   // just under the floor: 640,000 px
    [InlineData(808, 808)]   // the largest square still under it: 652,864 px
    public void FloorScale_KeepsSquaresSquare(int width, int height)
    {
        var size = ModelOutputSizes.Resolve(Model, width, height);

        Assert.Equal("816x816", size.ApiSize);
        Assert.False(size.Exact);
        AssertLegal(size);
    }

    /// <summary>Sheets already on the grid and exactly on the window's limits are sent verbatim.
    /// 1024×640 is exactly 655,360 px (the floor), and 3840×2160 is exactly 8,294,400 px (the
    /// ceiling, with the long edge at the cap). Neither loop may touch them, in either
    /// orientation.</summary>
    [Theory]
    [InlineData(1024, 640)]
    [InlineData(640, 1024)]
    [InlineData(3840, 2160)]
    [InlineData(2160, 3840)]
    public void InWindowGeometry_OnTheBoundariesIsSentVerbatim(int width, int height)
    {
        var size = ModelOutputSizes.Resolve(Model, width, height);

        Assert.Equal($"{width}x{height}", size.ApiSize);
        Assert.True(size.Exact);
        AssertLegal(size);
    }

    // ---- helpers: integer arithmetic only ----

    private static void AssertLegal(ModelOutputSize size)
    {
        Assert.True(IsLegal(size.Width, size.Height),
            $"{size.ApiSize} breaks the resolver's own grid, edge or budget constants");
        Assert.Null(size.AspectRatio);
    }

    private static bool IsLegal(int width, int height) =>
        width % Step == 0 && height % Step == 0
        && width is >= Step and <= MaxEdge
        && height is >= Step and <= MaxEdge
        && (long)width * height is >= MinPixels and <= MaxPixels;

    /// <summary>True when (w, h) is strictly closer than <paramref name="than"/> to the sheet's
    /// shape, measured as |ln((w/h) ÷ (W/H))|, the same distance ResolveGemini uses. It's
    /// worked out exactly with cross-multiplication rather than floating-point logs. Each
    /// candidate's error is ln(max(p, q) / min(p, q)) with p = w·H and q = h·W, and two such
    /// fractions compare by cross-multiplying.</summary>
    private static bool CloserToShape(
        int width, int height, (int Width, int Height) than, int sheetWidth, int sheetHeight)
    {
        var (hiA, loA) = Spread((long)width * sheetHeight, (long)height * sheetWidth);
        var (hiB, loB) = Spread((long)than.Width * sheetHeight, (long)than.Height * sheetWidth);
        return hiA * loB < hiB * loA;

        static (long Hi, long Lo) Spread(long p, long q) => p >= q ? (p, q) : (q, p);
    }
}
