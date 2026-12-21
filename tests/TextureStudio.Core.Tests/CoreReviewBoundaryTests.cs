using TextureStudio.Core.Generation;
using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Small boundary cases an independent review of the fixed Core imaging and size code
/// found untested. Each one targets a branch the existing boundary suites reach only partly:
/// <list type="bullet">
/// <item>The gpt-image-2 floor nudge taking TWO steps, the first on the long edge and the
/// second on the short one. ModelOutputAspectFloorTests only has one-step cases.</item>
/// <item>Zero-area Crop rectangles OUTSIDE the closed bounds. RgbaImageEmptyCompatibilityTests
/// pins the in-bounds ones, and RgbaImageTransformBoundaryTests leaves zero area out of its
/// rejection rows.</item>
/// <item>ScaleNearest on an EMPTY source: a negative factor, and a zero-width source whose
/// positive height overflows int when scaled.</item>
/// <item>The constructor's Array.MaxLength margin. These are shapes whose byte count fits in
/// int but is still more than one byte array can hold.</item>
/// </list>
///
/// Every rejection here is pinned to <see cref="ArgumentOutOfRangeException"/> exactly, because
/// that is what RgbaImage's and ModelOutputSizes' documentation promises for these cases.
///
/// Allocation is bounded. No case allocates more than a few hundred bytes. Zero-area images
/// have empty buffers whatever the other side is. Every oversize constructor case passes a
/// buffer of at most 16 bytes, so the constructor's only allocating path (pixels == null) is
/// never reached for those cases.</summary>
public class CoreReviewBoundaryTests
{
    private const int Max = int.MaxValue;
    private const int Min = int.MinValue;

    // Mirrors of ModelOutputSizes' private gpt-image-2 constants. They describe the code, not
    // the API.
    private const string OpenAiModel = "gpt-image-2";
    private const int Step = 16;
    private const int MaxEdge = 3840;
    private const long MinPixels = 655_360;
    private const long MaxPixels = 8_294_400;

    // ==== (1) gpt-image-2: a floor nudge that takes two steps ===============================

    /// <summary>100×298 (just inside 1:3) is 29,800 px, far below the floor, so the floor scale
    /// √(655,360 / 29,800) ≈ 4.68956 is the one that applies. It gives about 468.96 × 1397.49.
    /// That rounds to 469 × 1397 and snaps to 464 × 1392 (29 and 87 steps), which is 645,888 px,
    /// still under the floor. (1397.49 is near a .5, but 1397 and 1398 both snap to 1392.)
    ///
    /// Step 1, from 464×1392. Shape error is |ln| of the larger of p = w·298 and q = h·100
    /// over the smaller:
    ///   grow width  → 480×1392: 143,040 / 139,200 ≈ 1.02759, |ln| ≈ 0.02721
    ///   grow height → 464×1408: 140,800 / 138,272 ≈ 1.01828, |ln| ≈ 0.01812  ← wins
    ///   (cross-multiplied: 19,778,426,880 &gt; 19,599,360,000)
    /// 464×1408 = 653,312 px, still under the floor, so the loop runs again.
    ///
    /// Step 2, from 464×1408:
    ///   grow width  → 480×1408: 143,040 / 140,800 ≈ 1.01591, |ln| ≈ 0.01578  ← wins
    ///   grow height → 464×1424: 142,400 / 138,272 ≈ 1.02985, |ln| ≈ 0.02942
    ///   (cross-multiplied: 19,778,426,880 &lt; 20,049,920,000)
    /// 480×1408 = 675,840 px clears the floor, so the result is 480×1408.
    ///
    /// Critique of the expected value. It is what the resolver's documented rule gives: a greedy
    /// one-step nudge toward the SHEET's shape, repeated while under the floor. It is not a
    /// global optimum. 480×1424 (|ln| ≈ 0.0045) is legal and closer to the sheet, but it takes
    /// a growth on each axis after the floor is already cleared, and the rule never does that.
    /// The older "always grow the short edge" rule would have stopped after one step at 480×1392,
    /// so this case tells the two rules apart. Measuring shape against the snapped 464×1392 (exactly
    /// 1:3) instead of the sheet happens to pick the same two steps here, so this case does
    /// NOT tell those two apart. ModelOutputAspectFloorTests' 400×1200 control does that.
    ///
    /// 298×100 is the exact mirror: step 1 grows the long edge (now the width) and step 2 the
    /// short one.</summary>
    [Theory]
    [InlineData(100, 298, 480, 1408)]
    [InlineData(298, 100, 1408, 480)]
    public void FloorNudge_TwoSteps_LongEdgeThenShortEdge(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        var size = ModelOutputSizes.Resolve(OpenAiModel, width, height);

        Assert.Equal($"{expectedWidth}x{expectedHeight}", size.ApiSize);
        Assert.Equal(expectedWidth, size.Width);
        Assert.Equal(expectedHeight, size.Height);
        Assert.False(size.Exact);
        Assert.Null(size.AspectRatio);
        Assert.True(IsLegal(size.Width, size.Height), $"{size.ApiSize} breaks the resolver's own limits");
    }

    /// <summary>The worked arithmetic above, checked with integers only and without calling the
    /// resolver. That makes it an oracle independent of the code under test. It only covers the
    /// 100×298 orientation; the mirror swaps every pair.</summary>
    [Fact]
    public void FloorNudge_TwoSteps_ArithmeticHoldsIndependently()
    {
        const int sheetW = 100, sheetH = 298;

        // Premise: the floor scale is the one in force (no ceiling or edge-cap scaling).
        // The sheet is also within the 3:1 limit the resolver's comments assume (298 ≤ 300).
        Assert.True((long)sheetW * sheetH < MinPixels);
        Assert.True(sheetH <= 3 * sheetW);

        // Snapped start, without a square root: edge·s, where s² = MinPixels / (W·H), rounds to
        // somewhere that snaps to S exactly when S − 8.5 < edge·s < S + 7.5. Squaring and
        // multiplying by 4·other gives (2S − 17)²·other < 4·MinPixels·edge < (2S + 15)²·other.
        Assert.True(FloorScaledEdgeSnapsTo(sheetW, sheetH, 464), "100 does not snap to 464");
        Assert.True(FloorScaledEdgeSnapsTo(sheetH, sheetW, 1392), "298 does not snap to 1392");
        Assert.True(464L * 1392 < MinPixels);  // 645,888: the floor loop runs

        // Step 1: growing the height (the long edge) is strictly closer to the sheet.
        Assert.True(CloserToShape(464, 1408, than: (480, 1392), sheetW, sheetH));
        Assert.True(464L * 1408 < MinPixels);  // 653,312: the loop runs again

        // Step 2: growing the width (the short edge) is strictly closer.
        Assert.True(CloserToShape(480, 1408, than: (464, 1424), sheetW, sheetH));
        Assert.True(IsLegal(480, 1408));       // 675,840: the loop stops here

        // A one-step "grow the short edge" rule would have stopped at a legal 480×1392, which
        // is further from the sheet. That is why this case separates the old and new rules.
        Assert.True(IsLegal(480, 1392));
        Assert.True(CloserToShape(480, 1408, than: (480, 1392), sheetW, sheetH));
    }

    // ==== (2) Crop: zero-area rectangles outside the closed bounds ===========================

    /// <summary>Crop documents its bounds as closed: x + w ≤ Width and y + h ≤ Height, with
    /// zero-area rectangles allowed anywhere inside them. A zero-area rectangle that breaks
    /// those bounds, or has a negative origin, is still out of range. It must not return an
    /// empty image just because there is nothing to copy.</summary>
    [Theory]
    // 4x3 source: origin past an edge, with zero width and/or height.
    [InlineData(4, 3, 5, 0, 0, 0)]      // x > Width
    [InlineData(4, 3, 0, 4, 0, 0)]      // y > Height
    [InlineData(4, 3, 5, 0, 0, 3)]      // x > Width, full height
    [InlineData(4, 3, 0, 4, 4, 0)]      // y > Height, full width
    [InlineData(4, 3, 5, 4, 0, 0)]      // past both corners
    // Far edge past the source, and the other extent zero.
    [InlineData(4, 3, 4, 0, 1, 0)]      // x == Width but w == 1
    [InlineData(4, 3, 0, 3, 0, 1)]      // y == Height but h == 1
    [InlineData(4, 3, 3, 0, 2, 0)]      // x + w == 5
    [InlineData(4, 3, 0, 2, 0, 2)]      // y + h == 4
    [InlineData(4, 3, 0, 0, 5, 0)]      // w > Width
    [InlineData(4, 3, 0, 0, 0, 4)]      // h > Height
    [InlineData(4, 3, 1, 0, Max, 0)]    // w far past Width
    [InlineData(4, 3, 0, 1, 0, Max)]    // h far past Height
    // Integer extremes on the origin.
    [InlineData(4, 3, Max, 0, 0, 0)]
    [InlineData(4, 3, 0, Max, 0, 0)]
    [InlineData(4, 3, Max, Max, 0, 0)]
    // Negative origin with zero area.
    [InlineData(4, 3, -1, 0, 0, 0)]
    [InlineData(4, 3, 0, -1, 0, 0)]
    [InlineData(4, 3, Min, 0, 0, 3)]
    [InlineData(4, 3, 0, Min, 4, 0)]
    // Empty sources: the only in-bounds rectangle is (0, 0, 0, 0) for 0x0.
    [InlineData(0, 0, 1, 0, 0, 0)]
    [InlineData(0, 0, 0, 1, 0, 0)]
    [InlineData(0, 0, 0, 0, 1, 0)]
    [InlineData(0, 0, 0, 0, 0, 1)]
    [InlineData(0, 3, 1, 0, 0, 3)]
    [InlineData(3, 0, 0, 1, 3, 0)]
    public void Crop_ZeroAreaOutsideClosedBounds_ThrowsArgumentOutOfRange(
        int srcWidth, int srcHeight, int x, int y, int w, int h)
    {
        Assert.True(w == 0 || h == 0, "row premise: rectangle has positive area");
        Assert.False(InsideClosedBounds(srcWidth, srcHeight, x, y, w, h),
            $"row premise: ({x},{y},{w},{h}) lies inside {srcWidth}x{srcHeight}");

        var source = Filled(srcWidth, srcHeight);
        var before = (byte[])source.Pixels.Clone();

        Assert.Throws<ArgumentOutOfRangeException>(() => source.Crop(x, y, w, h));
        Assert.Equal(before, source.Pixels);
    }

    /// <summary>Controls: zero-area rectangles ON the closed bounds stay valid and return an
    /// empty image of the requested shape. Several sit exactly on the far edge (x == Width or
    /// y == Height), right next to the rejected rows above.</summary>
    [Theory]
    [InlineData(4, 3, 4, 0, 0, 3)]      // x == Width, full height
    [InlineData(4, 3, 0, 3, 4, 0)]      // y == Height, full width
    [InlineData(4, 3, 4, 3, 0, 0)]      // far corner
    [InlineData(4, 3, 0, 0, 0, 0)]      // origin
    [InlineData(4, 3, 3, 0, 1, 0)]      // x + w == Width exactly, h == 0
    [InlineData(4, 3, 0, 2, 0, 1)]      // y + h == Height exactly, w == 0
    [InlineData(4, 3, 0, 0, 4, 0)]      // w == Width
    [InlineData(4, 3, 0, 0, 0, 3)]      // h == Height
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(0, 3, 0, 3, 0, 0)]
    [InlineData(0, 3, 0, 0, 0, 3)]
    [InlineData(3, 0, 3, 0, 0, 0)]
    [InlineData(3, 0, 0, 0, 3, 0)]
    public void Crop_ZeroAreaOnClosedBounds_ReturnsEmptyImage(
        int srcWidth, int srcHeight, int x, int y, int w, int h)
    {
        Assert.True(w == 0 || h == 0, "row premise: rectangle has positive area");
        Assert.True(InsideClosedBounds(srcWidth, srcHeight, x, y, w, h),
            $"row premise: ({x},{y},{w},{h}) is outside {srcWidth}x{srcHeight}");

        var source = Filled(srcWidth, srcHeight);
        var before = (byte[])source.Pixels.Clone();

        var crop = source.Crop(x, y, w, h);

        Assert.Equal(w, crop.Width);
        Assert.Equal(h, crop.Height);
        Assert.Empty(crop.Pixels);
        Assert.Equal(before, source.Pixels);
    }

    // ==== (3) ScaleNearest on an empty source ==============================================

    /// <summary>A negative factor is rejected even when the source is empty and the result
    /// would have no pixels. A zero-width source whose positive height overflows int when scaled
    /// (or the mirror) is rejected as well: the result would have zero area, but its other side
    /// still has to be a valid int.</summary>
    [Theory]
    // Negative factor on empty sources.
    [InlineData(0, 0, -1)]
    [InlineData(0, 0, Min)]
    [InlineData(0, 3, -1)]
    [InlineData(3, 0, -1)]
    [InlineData(0, 3, Min)]
    [InlineData(3, 0, Min)]
    [InlineData(0, Max, -1)]
    // Zero on one side, positive side * factor > int.MaxValue.
    [InlineData(0, 2, Max)]             // 2 * Max = 2^32 - 2
    [InlineData(2, 0, Max)]
    [InlineData(0, 2, 1073741824)]      // 2 * 2^30 = 2^31 = int.MaxValue + 1, the first overflow
    [InlineData(1073741824, 0, 2)]
    [InlineData(0, 3, 1073741824)]      // 3 * 2^30 = 3,221,225,472
    [InlineData(0, Max, 2)]
    [InlineData(Max, 0, 2)]
    [InlineData(0, Max, Max)]
    public void ScaleNearest_EmptySource_NegativeOrOverflowingFactor_ThrowsArgumentOutOfRange(
        int srcWidth, int srcHeight, int factor)
    {
        Assert.True(srcWidth == 0 || srcHeight == 0, "row premise: source is not empty");
        var fits = factor >= 0 &&
                   (long)srcWidth * factor <= int.MaxValue && (long)srcHeight * factor <= int.MaxValue;
        Assert.False(fits, $"row premise: {srcWidth}x{srcHeight} * {factor} is representable");

        var source = new RgbaImage(srcWidth, srcHeight);

        Assert.Throws<ArgumentOutOfRangeException>(() => source.ScaleNearest(factor));
        Assert.Empty(source.Pixels);
    }

    /// <summary>Controls: zero-area scales that stay representable return an empty image of the
    /// scaled shape, including sides that reach int.MaxValue exactly. Neither side is
    /// iterated, because the buffer is empty.</summary>
    [Theory]
    [InlineData(0, 1, Max, 0, Max)]                  // side lands exactly on int.MaxValue
    [InlineData(1, 0, Max, Max, 0)]
    [InlineData(0, 2, 1073741823, 0, 2147483646)]    // one below the first overflow
    [InlineData(0, Max, 1, 0, Max)]
    [InlineData(Max, 0, 1, Max, 0)]
    [InlineData(0, Max, 0, 0, 0)]                    // factor 0 on a tall empty source
    [InlineData(0, 3, 0, 0, 0)]
    [InlineData(4, 3, 0, 0, 0)]                      // factor 0 on a non-empty source
    [InlineData(0, 0, Max, 0, 0)]
    public void ScaleNearest_RepresentableZeroAreaResult_ReturnsEmptyImage(
        int srcWidth, int srcHeight, int factor, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((long)srcWidth * factor, (long)expectedWidth);
        Assert.Equal((long)srcHeight * factor, (long)expectedHeight);
        Assert.True(expectedWidth == 0 || expectedHeight == 0, "row premise: result has positive area");

        var source = Filled(srcWidth, srcHeight);
        var before = (byte[])source.Pixels.Clone();

        var scaled = source.ScaleNearest(factor);

        Assert.Equal(expectedWidth, scaled.Width);
        Assert.Equal(expectedHeight, scaled.Height);
        Assert.Empty(scaled.Pixels);
        Assert.Equal(before, source.Pixels);
    }

    // ==== (4) Constructor: the Array.MaxLength margin ========================================

    /// <summary>The largest pixel count the constructor accepts. Array.MaxLength is
    /// 0x7FFFFFC7 (2,147,483,591) on current runtimes, which makes this 536,870,897.</summary>
    private static long MaxPixelCount => Array.MaxLength / 4;

    /// <summary>One pixel over the limit is 536,870,898 px, or 2,147,483,592 bytes. That fits in
    /// int, so an overflow-only check would accept the shape and fail later on the buffer
    /// length with a plain ArgumentException. The shape check has to come first and throw
    /// ArgumentOutOfRangeException. The supplied buffers are tiny and never match, so the
    /// order of the two checks is what decides which exception comes out. The constructor is
    /// never asked to allocate.
    ///
    /// The divisor-2 rows (2 × 268,435,449 and the mirror) cover a shape where neither side
    /// is 1.</summary>
    [Theory]
    [InlineData(1, false, 0)]
    [InlineData(1, false, 4)]
    [InlineData(1, true, 0)]
    [InlineData(1, true, 4)]
    [InlineData(2, false, 16)]
    [InlineData(2, true, 16)]
    public void Constructor_OnePixelPastArrayMaxLength_ThrowsArgumentOutOfRangeBeforeBufferCheck(
        int divisor, bool transposed, int bufferLength)
    {
        var area = MaxPixelCount + 1;
        Assert.True(area % divisor == 0, $"row premise: {area} px is not divisible by {divisor}");
        Assert.True(area * 4 > Array.MaxLength, "row premise: byte count fits in one array");
        Assert.True(area * 4 <= int.MaxValue,
            "row premise: byte count overflows int, so this is not the Array.MaxLength margin");
        var longSide = checked((int)(area / divisor));
        var (width, height) = transposed ? (divisor, longSide) : (longSide, divisor);
        var pixels = new byte[bufferLength];

        Assert.Throws<ArgumentOutOfRangeException>(() => new RgbaImage(width, height, pixels));
    }

    /// <summary>Control for the row above: exactly at the limit, the shape itself is accepted,
    /// so a tiny buffer fails only on its length. That gives a plain ArgumentException naming
    /// <c>pixels</c>, not ArgumentOutOfRangeException. This shows the threshold sits exactly
    /// one pixel below the rejected row. Nothing is allocated, because the buffer is supplied
    /// and rejected.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Constructor_AtArrayMaxLengthLimit_WithTinyBuffer_FailsOnlyOnBufferLength(bool transposed)
    {
        var area = MaxPixelCount;
        Assert.True(area * 4 <= Array.MaxLength, "row premise: at-limit byte count exceeds one array");
        var side = checked((int)area);
        var (width, height) = transposed ? (1, side) : (side, 1);

        var ex = Assert.Throws<ArgumentException>(() => new RgbaImage(width, height, new byte[4]));
        Assert.Equal("pixels", ex.ParamName);
    }

    /// <summary>Ordinary shapes, far from any limit, keep the supplied buffer: the same
    /// instance, with its bytes unchanged.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 3)]
    [InlineData(3, 4)]
    [InlineData(16, 1)]
    [InlineData(1, 16)]
    [InlineData(8, 8)]
    public void Constructor_OrdinaryShape_KeepsSuppliedBuffer(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 37 + 11);
        }
        var snapshot = (byte[])pixels.Clone();

        var image = new RgbaImage(width, height, pixels);

        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        Assert.Same(pixels, image.Pixels);
        Assert.Equal(snapshot, image.Pixels);
    }

    // ==== Helpers ==========================================================================

    private static RgbaImage Filled(int width, int height)
    {
        Assert.True((long)width * height <= 64, "helper premise: source too large for this suite");
        var image = new RgbaImage(width, height);
        image.Fill(0x12, 0x34, 0x56, 0x78);
        return image;
    }

    /// <summary>The closed-bounds rule, worked out in long so it cannot overflow.</summary>
    private static bool InsideClosedBounds(int srcWidth, int srcHeight, int x, int y, int w, int h) =>
        x >= 0 && y >= 0 && w >= 0 && h >= 0 &&
        (long)x + w <= srcWidth && (long)y + h <= srcHeight;

    private static bool IsLegal(int width, int height) =>
        width % Step == 0 && height % Step == 0
        && width is >= Step and <= MaxEdge
        && height is >= Step and <= MaxEdge
        && (long)width * height is >= MinPixels and <= MaxPixels;

    /// <summary>True when the floor-scaled <paramref name="edge"/> rounds to an integer that
    /// the resolver's 16px snap (midpoint away from zero) takes to <paramref name="snapped"/>.
    /// Only meaningful when the floor scale is the one in force. Integer-only: (edge·s)² equals
    /// MinPixels·edge / other, and the open interval (S − 8.5, S + 7.5) is squared after
    /// doubling. Ties are left out on purpose, so banker's rounding can never decide a
    /// row.</summary>
    private static bool FloorScaledEdgeSnapsTo(int edge, int other, int snapped)
    {
        Assert.True(snapped % Step == 0);
        var lo = 2L * snapped - 17;
        var hi = 2L * snapped + 15;
        var target = 4 * MinPixels * edge;
        return lo * lo * other < target && target < hi * hi * other;
    }

    /// <summary>True when (w, h) is strictly closer than <paramref name="than"/> to the sheet's
    /// shape, measured as |ln((w/h) ÷ (W/H))|, the same distance the resolver uses. It is
    /// worked out exactly by cross-multiplication rather than with floating-point logs.</summary>
    private static bool CloserToShape(
        int width, int height, (int Width, int Height) than, int sheetWidth, int sheetHeight)
    {
        var (hiA, loA) = Spread((long)width * sheetHeight, (long)height * sheetWidth);
        var (hiB, loB) = Spread((long)than.Width * sheetHeight, (long)than.Height * sheetWidth);
        return hiA * loB < hiB * loA;

        static (long Hi, long Lo) Spread(long p, long q) => p >= q ? (p, q) : (q, p);
    }
}
