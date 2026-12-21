using TextureStudio.Core.Games;
using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Alpha-weighted mixing in <see cref="RgbaImage.Resample"/>, and the callers that reach it
/// with keyed sprites (<see cref="PackComposer.Compose"/>, <see cref="SpriteFootprint.ApplyPlacement"/>).
///
/// The bug: BoxSample and BilinearSample average R, G and B with the same weights as alpha, so
/// a transparent pixel's colour counts as much as an opaque one's. <see cref="AlphaKeyer.KeyOutMatte"/>
/// only zeroes alpha and leaves the matte's RGB (255, 0, 255) in place. Any resample that is not
/// an exact copy therefore pulls magenta into the visible edge pixels of a keyed sprite.
///
/// The contract pinned here:
/// <list type="bullet">
/// <item>Visible output RGB = sum(w * a * c) / sum(w * a). The weights w are the ones the code uses
/// today: an unweighted box over the window, or the bilinear (1 - f) / f products.</item>
/// <item>Output alpha matches the legacy result byte for byte, truncation included:
/// sum(w * a) / sum(w), truncated.</item>
/// <item>When sum(w * a) == 0 (every contributing pixel fully transparent), the output keeps the
/// legacy straight-average RGB byte for byte.</item>
/// <item>Opaque and uniform-alpha inputs keep their legacy bytes exactly. The control cases use
/// weights that are exact in binary (box counts, and bilinear .25 / .75), so the exact value is
/// the same whichever formula the fix uses.</item>
/// </list>
///
/// Rounding: the alpha-weighted RGB of a partial-alpha mix may be a non-integer (e.g. 229.5).
/// It may also be an integer that floating point lands 1 ULP under. So those RGB checks accept
/// |actual - exact| &lt;= 1 (<see cref="RgbTolerance"/>), and alpha is always exact. Every RED
/// case is off by at least 15 today, so the tolerance cannot turn one of them green.
///
/// RED TODAY = expected to fail against the current code (Trait "Resample" = "RedToday").
/// CONTROL = expected to pass both before and after the fix (Trait "Resample" = "Control").
/// Every hand value comes from reading RgbaImage.Resample: shrinking when either ratio is above 1,
/// box windows [floor(x*r), ceil((x+1)*r)), bilinear source coordinate (x + .5) * r - .5 clamped
/// to the edge, and truncation through a (byte) cast. Sources are at most 8x8, outputs at most 16x16.</summary>
public class RgbaImageAlphaResamplingTests
{
    private const double RgbTolerance = 1.0;

    private static readonly byte[] White = [255, 255, 255, 255];
    private static readonly byte[] Magenta0 = [255, 0, 255, 0]; // keyed matte: RGB kept, alpha 0
    private static readonly byte[] Clear = [0, 0, 0, 0];

    // =========================================================================================
    // Hand-derived: box (shrink)
    // =========================================================================================

    /// <summary>RED TODAY. A 2-pixel window holds one opaque white pixel and one transparent magenta one.
    /// Today: (510/2, 255/2, 510/2, 255/2) = (255, 127, 255, 127), i.e. a 50% magenta tint.
    /// Correct: G = (255*255 + 0*0) / 255 = 255, so (255, 255, 255, 127).
    /// Run along both axes and in both orders.</summary>
    [Theory, Trait("Resample", "RedToday")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Box_WhiteBesideTransparentMagenta_StaysWhite(bool vertical, bool mirrored)
    {
        var pixels = mirrored ? new[] { Magenta0, White } : new[] { White, Magenta0 };
        var source = Strip(vertical, pixels);
        var snapshot = (byte[])source.Pixels.Clone();

        var result = source.Resample(1, 1);

        Assert.Equal(1, result.Width);
        Assert.Equal(1, result.Height);
        AssertWeighted(result, 0, 0, 255, 255, 255, 127, Label("box", vertical, mirrored));
        AssertBytes(snapshot, source.Pixels, "source changed by Resample");
    }

    /// <summary>RED TODAY. Transparent pixels of any colour must not tint the art. The art pixel is
    /// opaque and the matte has alpha 0, so the correct RGB is exactly the art's and alpha is
    /// 255/2 = 127. Today each channel is (art + matte)/2, which differs from the art on every row.</summary>
    [Theory, Trait("Resample", "RedToday")]
    [InlineData(255, 255, 255, 255, 0, 255)]  // white on magenta: today (255,127,255)
    [InlineData(255, 255, 255, 0, 0, 0)]      // white on black: today (127,127,127)
    [InlineData(255, 0, 0, 0, 255, 0)]        // red on green: today (127,127,0)
    [InlineData(40, 80, 120, 200, 10, 250)]   // arbitrary: today (120,45,185)
    public void Box_TransparentMatteColour_DoesNotTintArt(int ar, int ag, int ab, int mr, int mg, int mb)
    {
        var source = Image(2, 1, [(byte)ar, (byte)ag, (byte)ab, 255], [(byte)mr, (byte)mg, (byte)mb, 0]);

        var result = source.Resample(1, 1);

        AssertWeighted(result, 0, 0, ar, ag, ab, 127, $"art ({ar},{ag},{ab}) over matte ({mr},{mg},{mb})");
    }

    /// <summary>RED TODAY. Two pixels with partial alpha, opaque white and black at alpha 85.
    /// Correct RGB = (255*255 + 0*85) / 340 = 191.25. Alpha = 340/2 = 170.
    /// Today every channel is 255/2 = 127.</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void Box_PartialAlphaPair_WeightsRgbByAlpha()
    {
        var source = Image(2, 1, White, [0, 0, 0, 85]);

        var result = source.Resample(1, 1);

        AssertWeighted(result, 0, 0, 191.25, 191.25, 191.25, 170, "white(255) + black(85)");
    }

    /// <summary>RED TODAY. 2D box with four different alphas. Window = all four pixels, weight 1 each.
    /// Source: (240,0,0,255), (0,240,0,51) / (255,0,255,0), (255,0,255,0).
    /// Correct: sum a = 306. R = 240*255/306 = 200, G = 240*51/306 = 40, B = 0. A = 306/4 = 76.5, so 76.
    /// Today: (750/4, 240/4, 510/4) = (187, 60, 127).</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void Box_TwoByTwo_WeightsEachSourceByItsAlpha()
    {
        var source = Image(2, 2, [240, 0, 0, 255], [0, 240, 0, 51], Magenta0, Magenta0);

        var result = source.Resample(1, 1);

        AssertWeighted(result, 0, 0, 200, 40, 0, 76, "2x2 box");
    }

    // =========================================================================================
    // Hand-derived: bilinear (grow)
    // =========================================================================================

    /// <summary>RED TODAY at the two interior pixels. Scaling 2 to 4 along one axis gives source
    /// coordinates -.25, .25, .75 and 1.25:
    /// <list type="bullet">
    /// <item>Index 0 clamps onto pixel 0, so it is White, exact.</item>
    /// <item>Index 1 is .75 white + .25 matte. Alpha 191.25 truncates to 191, and the correct RGB is white.
    /// Today G = 191.</item>
    /// <item>Index 2 is .25 white + .75 matte. Alpha 63, correct RGB white. Today G = 63.</item>
    /// <item>Index 3 has x0 = x1 = 1 and is fully transparent, so it keeps the legacy RGB: Magenta0, exact.</item>
    /// </list>
    /// Mirroring the source mirrors the indices.</summary>
    [Theory, Trait("Resample", "RedToday")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Bilinear_WhiteBesideTransparentMagenta_InteriorStaysWhite(bool vertical, bool mirrored)
    {
        var pixels = mirrored ? new[] { Magenta0, White } : new[] { White, Magenta0 };
        var source = Strip(vertical, pixels);
        int P(int i) => mirrored ? 3 - i : i;
        var label = Label("bilinear", vertical, mirrored);

        var result = vertical ? source.Resample(1, 4) : source.Resample(4, 1);

        Assert.Equal(vertical ? 1 : 4, result.Width);
        Assert.Equal(vertical ? 4 : 1, result.Height);
        var (x0, y0) = At(vertical, P(0));
        var (x1, y1) = At(vertical, P(1));
        var (x2, y2) = At(vertical, P(2));
        var (x3, y3) = At(vertical, P(3));
        AssertExact(White, result, x0, y0, label);
        AssertWeighted(result, x1, y1, 255, 255, 255, 191, label);
        AssertWeighted(result, x2, y2, 255, 255, 255, 63, label);
        AssertExact(Magenta0, result, x3, y3, label);
    }

    /// <summary>RED TODAY. Opaque white next to black at alpha 85, grown 2 to 4.
    /// <list type="bullet">
    /// <item>Index 1: w*a = 191.25 and 21.25. RGB = 191.25*255/212.5 = 229.5, A = 212.5, so 212. Today RGB 191.</item>
    /// <item>Index 2: w*a = 63.75 and 63.75. RGB = 127.5, A = 127. Today RGB 63.</item>
    /// </list></summary>
    [Fact, Trait("Resample", "RedToday")]
    public void Bilinear_PartialAlphaPair_WeightsRgbByAlpha()
    {
        byte[] black85 = [0, 0, 0, 85];
        var source = Image(2, 1, White, black85);

        var result = source.Resample(4, 1);

        AssertExact(White, result, 0, 0, "x=0");
        AssertWeighted(result, 1, 0, 229.5, 229.5, 229.5, 212, "x=1");
        AssertWeighted(result, 2, 0, 127.5, 127.5, 127.5, 127, "x=2");
        AssertExact(black85, result, 3, 0, "x=3");
    }

    /// <summary>RED TODAY. 2D bilinear weights, 2x2 grown to 4x4. Opaque red is at (0,0) and opaque
    /// blue at (1,1). The other two pixels are transparent GREEN, a matte that is not magenta.
    /// Source coordinates per axis are -.25, .25, .75, 1.25, so f = 0, .25, .75 and clamps.
    /// <list type="bullet">
    /// <item>(1,1): weights red .5625, blue .0625. R = 255*.5625/.625 = 229.5, B = 25.5, G = 0.
    /// A = 159.375, so 159.</item>
    /// <item>(2,2) mirrors (1,1): R 25.5, B 229.5, A 159.</item>
    /// <item>(2,1) and (1,2): red .1875, blue .1875, so R = B = 127.5. A = 95.625, so 95.</item>
    /// <item>(1,0) and (0,1): red .75 against transparent .25, so pure red. A = 191.</item>
    /// <item>Corners copy their source pixel exactly. (3,0) and (0,3) are fully transparent and keep
    /// green (legacy RGB).</item>
    /// </list>
    /// Today the mixed pixels pick up the matte's green, e.g. (1,1) is (143, 95, 15, 159).</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void Bilinear_TwoByTwo_UsesProductWeightsTimesAlpha()
    {
        byte[] red = [255, 0, 0, 255];
        byte[] blue = [0, 0, 255, 255];
        byte[] green0 = [0, 255, 0, 0];
        var source = Image(2, 2, red, green0, green0, blue);

        var result = source.Resample(4, 4);

        AssertExact(red, result, 0, 0, "corner");
        AssertExact(blue, result, 3, 3, "corner");
        AssertExact(green0, result, 3, 0, "transparent corner");
        AssertExact(green0, result, 0, 3, "transparent corner");
        AssertWeighted(result, 1, 0, 255, 0, 0, 191, "top edge");
        AssertWeighted(result, 0, 1, 255, 0, 0, 191, "left edge");
        AssertWeighted(result, 1, 1, 229.5, 0, 25.5, 159, "interior");
        AssertWeighted(result, 2, 2, 25.5, 0, 229.5, 159, "interior");
        AssertWeighted(result, 2, 1, 127.5, 0, 127.5, 95, "interior");
        AssertWeighted(result, 1, 2, 127.5, 0, 127.5, 95, "interior");
    }

    // =========================================================================================
    // Callers that reach Resample with keyed art
    // =========================================================================================

    /// <summary>RED TODAY. PackComposer.Fit sends a 2x1 tile into a 1x1 slot through Resample, since
    /// 1 % 2 != 0. That is the box case, so today the result is (255,127,255,127).</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void PackComposer_ShrinkToSlot_DoesNotTintKeyedEdge()
    {
        var sheet = ComposeIntoCanvas(Image(2, 1, White, Magenta0), 1, 1);

        Assert.NotNull(sheet);
        AssertWeighted(sheet!, 0, 0, 255, 255, 255, 127, "PackComposer 2x1 -> 1x1");
    }

    /// <summary>RED TODAY. A 2x1 tile in a 4x1 slot: the scale is 2 across but 1 down, so it is not a
    /// uniform integer multiple. Fit therefore calls Resample(4, 1), the same bilinear case as
    /// above.</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void PackComposer_NonUniformStretch_DoesNotTintKeyedEdge()
    {
        var sheet = ComposeIntoCanvas(Image(2, 1, White, Magenta0), 4, 1);

        Assert.NotNull(sheet);
        AssertExact(White, sheet!, 0, 0, "PackComposer 2x1 -> 4x1");
        AssertWeighted(sheet!, 1, 0, 255, 255, 255, 191, "PackComposer 2x1 -> 4x1");
        AssertWeighted(sheet!, 2, 0, 255, 255, 255, 63, "PackComposer 2x1 -> 4x1");
        AssertExact(Magenta0, sheet!, 3, 0, "PackComposer 2x1 -> 4x1");
    }

    /// <summary>RED TODAY. Unrotated ApplyPlacement at scale .5 resamples a 4x2 image to 2x1. The image
    /// has columns W, M, W, M, so each output box is half white and half transparent magenta.
    /// The result goes into row 0 of a zeroed 4x2 canvas at offset (0, 0). Today (0,0) and (1,0)
    /// are (255,127,255,127). Everything else stays (0,0,0,0).</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void ApplyPlacement_HalfScale_DoesNotTintKeyedEdge()
    {
        var redraw = Image(4, 2, White, Magenta0, White, Magenta0, White, Magenta0, White, Magenta0);

        var placed = SpriteFootprint.ApplyPlacement(redraw, new SpritePlacement(0.5, 0, 0));

        Assert.Equal(4, placed.Width);
        Assert.Equal(2, placed.Height);
        AssertWeighted(placed, 0, 0, 255, 255, 255, 127, "placed");
        AssertWeighted(placed, 1, 0, 255, 255, 255, 127, "placed");
        foreach (var (x, y) in new[] { (2, 0), (3, 0), (0, 1), (1, 1), (2, 1), (3, 1) })
        {
            AssertExact(Clear, placed, x, y, "untouched canvas");
        }
    }

    // =========================================================================================
    // End to end: KeyOutMatte, then rescale
    // =========================================================================================

    /// <summary>RED TODAY. The key genuinely runs, and its output is checked exactly first. Then the
    /// 8x8 image is shrunk to 4x4 (2x2 box windows). The white square covers columns and rows 3..5,
    /// so it straddles the window boundaries.
    /// <list type="bullet">
    /// <item>(1,1): 1 white pixel of 4, A = 63.</item>
    /// <item>(2,1) and (1,2): 2 of 4, A = 127.</item>
    /// <item>(2,2): 4 of 4, White.</item>
    /// <item>(0,0) and (3,3): fully transparent, Magenta0.</item>
    /// </list>
    /// Today the partial pixels are magenta-tinted, with G equal to A.</summary>
    [Fact, Trait("Resample", "RedToday")]
    public void KeyOutMatte_ThenShrink_NoMagentaInVisiblePixels()
    {
        var keyed = KeyedWhiteSquareOnMagenta();

        var result = keyed.Resample(4, 4);

        AssertExact(Magenta0, result, 0, 0, "fully transparent window");
        AssertExact(Magenta0, result, 3, 3, "fully transparent window");
        AssertExact(White, result, 2, 2, "fully white window");
        AssertWeighted(result, 1, 1, 255, 255, 255, 63, "1/4 white");
        AssertWeighted(result, 2, 1, 255, 255, 255, 127, "2/4 white");
        AssertWeighted(result, 1, 2, 255, 255, 255, 127, "2/4 white");
        AssertVisiblePixelsNear(result, 255, 255, 255, "keyed 8x8 -> 4x4");
    }

    /// <summary>RED TODAY. The same keyed sprite grown to 16x16 (bilinear). The source coordinate is
    /// .5x - .25.
    /// <list type="bullet">
    /// <item>(5,5): only (3,3) is white, at weight .0625, so A = 15.</item>
    /// <item>(6,6) and (11,11): white at weight .5625, so A = 143.</item>
    /// <item>(7,7): all four neighbours white, so White.</item>
    /// <item>(0,0): Magenta0.</item>
    /// </list></summary>
    [Fact, Trait("Resample", "RedToday")]
    public void KeyOutMatte_ThenEnlarge_NoMagentaInVisiblePixels()
    {
        var keyed = KeyedWhiteSquareOnMagenta();

        var result = keyed.Resample(16, 16);

        AssertExact(Magenta0, result, 0, 0, "outside sprite");
        AssertExact(White, result, 7, 7, "inside sprite");
        AssertWeighted(result, 5, 5, 255, 255, 255, 15, "outer rim");
        AssertWeighted(result, 6, 6, 255, 255, 255, 143, "inner rim");
        AssertWeighted(result, 11, 11, 255, 255, 255, 143, "inner rim");
        AssertVisiblePixelsNear(result, 255, 255, 255, "keyed 8x8 -> 16x16");
    }

    // =========================================================================================
    // Property oracles (after the hand examples above)
    // =========================================================================================

    /// <summary>RED TODAY on every row. Two checkerboards: the same visible pixels, but different
    /// RGB in their alpha-0 cells (magenta in one, and G &gt;= 128 in the other, so G always differs).
    /// <list type="bullet">
    /// <item>Alpha must match pixel for pixel. This half holds today.</item>
    /// <item>Wherever output alpha &gt; 0, RGB must match exactly. Pixels with zero alpha contribute
    /// w*0*c = 0 exactly, so there is no rounding allowance. Today any visible pixel whose window
    /// or bilinear footprint touches a transparent cell differs, and on a checkerboard every row
    /// has such pixels.</item>
    /// </list></summary>
    [Theory, Trait("Resample", "RedToday")]
    [InlineData(8, 8, 3, 3)]    // box, non-integer ratio
    [InlineData(8, 8, 4, 4)]    // box, 2x2 windows
    [InlineData(8, 8, 5, 7)]    // box, different ratios per axis
    [InlineData(7, 5, 2, 3)]    // box, odd sizes
    [InlineData(8, 2, 3, 6)]    // box path with x shrinking and y growing
    [InlineData(2, 2, 4, 4)]    // bilinear, dyadic
    [InlineData(3, 3, 8, 8)]    // bilinear, non-dyadic
    [InlineData(5, 6, 16, 9)]   // bilinear, different ratios per axis
    public void Property_TransparentRgb_NeverReachesVisibleOutput(int sw, int sh, int dw, int dh)
    {
        AssertBounded(sw, sh, dw, dh);
        var a = Checkerboard(sw, sh, RandomRgb(salt: 2), (_, _) => [255, 0, 255]);
        var b = Checkerboard(sw, sh, RandomRgb(salt: 2), (x, y) =>
        {
            var h = Hash(x, y, 3);
            return [(byte)h, (byte)(128 | (h >> 8)), (byte)(h >> 16)];
        });

        var ra = a.Resample(dw, dh);
        var rb = b.Resample(dw, dh);

        var visible = 0;
        var mismatches = new List<string>();
        for (var y = 0; y < dh; y++)
        {
            for (var x = 0; x < dw; x++)
            {
                var pa = Get(ra, x, y);
                var pb = Get(rb, x, y);
                Assert.True(pa[3] == pb[3], $"({x},{y}): alpha depends on RGB: {pa[3]} vs {pb[3]}");
                if (pa[3] == 0)
                {
                    continue;
                }
                visible++;
                if (pa[0] != pb[0] || pa[1] != pb[1] || pa[2] != pb[2])
                {
                    mismatches.Add($"({x},{y}) {Show(pa)} vs {Show(pb)}");
                }
            }
        }
        Assert.True(visible > 0, "premise: some output pixel is visible");
        Assert.True(mismatches.Count == 0,
            $"{sw}x{sh} -> {dw}x{dh}: {mismatches.Count}/{visible} visible pixels change with transparent RGB, " +
            $"e.g. {string.Join("; ", mismatches.Take(4))}");
    }

    /// <summary>RED TODAY on every row. Every visible cell is the same colour C = (30, 200, 90), at
    /// alphas cycling through 255/191/128/64. The transparent cells are magenta. The alpha-weighted
    /// mean of a single colour is that colour, so every output pixel with alpha &gt; 0 must be C,
    /// to within ±1 for float error. Today any visible pixel that mixes matte drops G well below 200.</summary>
    [Theory, Trait("Resample", "RedToday")]
    [InlineData(8, 8, 3, 3)]
    [InlineData(8, 8, 4, 4)]
    [InlineData(8, 8, 5, 7)]
    [InlineData(7, 5, 2, 3)]
    [InlineData(8, 2, 3, 6)]
    [InlineData(2, 2, 4, 4)]
    [InlineData(3, 3, 8, 8)]
    [InlineData(5, 6, 16, 9)]
    public void Property_SingleColourArtOverMatte_StaysThatColour(int sw, int sh, int dw, int dh)
    {
        AssertBounded(sw, sh, dw, dh);
        var source = Checkerboard(sw, sh, (_, _) => [30, 200, 90], (_, _) => [255, 0, 255]);

        var result = source.Resample(dw, dh);

        AssertVisiblePixelsNear(result, 30, 200, 90, $"{sw}x{sh} -> {dw}x{dh}");
    }

    // =========================================================================================
    // Controls: these must stay byte-identical to the legacy output (green today)
    // =========================================================================================

    /// <summary>CONTROL. Opaque 1D box: (200+100)/2 = 150, (10+31)/2 = 20.5 so 20, 255/2 = 127.5 so 127.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_OpaqueBox_ByteIdentical()
    {
        var result = Image(2, 1, [200, 10, 0, 255], [100, 31, 255, 255]).Resample(1, 1);

        AssertExact([150, 20, 127, 255], result, 0, 0, "opaque box");
    }

    /// <summary>CONTROL. Opaque 2D box: R 210/4 = 52.5 so 52, G 110/4 = 27.5 so 27, B 60/4 = 15.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_OpaqueBox2D_ByteIdentical()
    {
        var source = Image(2, 2, [200, 0, 0, 255], [0, 100, 0, 255], [0, 0, 50, 255], [10, 10, 10, 255]);

        var result = source.Resample(1, 1);

        AssertExact([52, 27, 15, 255], result, 0, 0, "opaque 2x2 box");
    }

    /// <summary>CONTROL. Opaque bilinear 2 to 4.
    /// <list type="bullet">
    /// <item>Index 1: 200*.75 + 100*.25 = 175, 10*.75 + 31*.25 = 15.25 so 15, 255*.25 = 63.75 so 63.</item>
    /// <item>Index 2: 125, 25.75 so 25, 191.25 so 191.</item>
    /// </list></summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_OpaqueBilinear_ByteIdentical()
    {
        var result = Image(2, 1, [200, 10, 0, 255], [100, 31, 255, 255]).Resample(4, 1);

        AssertExact([200, 10, 0, 255], result, 0, 0, "x=0");
        AssertExact([175, 15, 63, 255], result, 1, 0, "x=1");
        AssertExact([125, 25, 191, 255], result, 2, 0, "x=2");
        AssertExact([100, 31, 255, 255], result, 3, 0, "x=3");
    }

    /// <summary>CONTROL. Uniform alpha 128: alpha weighting cancels, so the bytes match the opaque
    /// case, truncation included (B 127.5 stays 127). A fix that rounds RGB instead of truncating
    /// would fail here.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_UniformAlphaBox_ByteIdentical()
    {
        var result = Image(2, 1, [200, 10, 0, 128], [100, 31, 255, 128]).Resample(1, 1);

        AssertExact([150, 20, 127, 128], result, 0, 0, "uniform-alpha box");
    }

    /// <summary>CONTROL. Uniform alpha 128, bilinear: the opaque bytes with A = 128.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_UniformAlphaBilinear_ByteIdentical()
    {
        var result = Image(2, 1, [200, 10, 0, 128], [100, 31, 255, 128]).Resample(4, 1);

        AssertExact([200, 10, 0, 128], result, 0, 0, "x=0");
        AssertExact([175, 15, 63, 128], result, 1, 0, "x=1");
        AssertExact([125, 25, 191, 128], result, 2, 0, "x=2");
        AssertExact([100, 31, 255, 128], result, 3, 0, "x=3");
    }

    /// <summary>CONTROL. All four pixels have alpha 0, so sum(w*a) = 0 and the legacy straight average
    /// is kept: R 267/4 = 66.75 so 66, G 289/4 = 72.25 so 72, B 311/4 = 77.75 so 77.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_FullyTransparentBox_KeepsLegacyRgb()
    {
        var source = Image(2, 2, Magenta0, [0, 0, 0, 0], [0, 255, 0, 0], [12, 34, 56, 0]);

        var result = source.Resample(1, 1);

        AssertExact([66, 72, 77, 0], result, 0, 0, "fully transparent box");
    }

    /// <summary>CONTROL. Fully transparent bilinear: magenta and black at alpha 0 give 255*.75 = 191
    /// and 255*.25 = 63 in R and B, with A 0.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_FullyTransparentBilinear_KeepsLegacyRgb()
    {
        var result = Image(2, 1, Magenta0, [0, 0, 0, 0]).Resample(4, 1);

        AssertExact(Magenta0, result, 0, 0, "x=0");
        AssertExact([191, 0, 191, 0], result, 1, 0, "x=1");
        AssertExact([63, 0, 63, 0], result, 2, 0, "x=2");
        AssertExact([0, 0, 0, 0], result, 3, 0, "x=3");
    }

    /// <summary>CONTROL. Same size: the pixels come back unchanged, keyed matte RGB included, and the
    /// source is not modified. Whether the result is the same instance is NOT pinned.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_SameSize_IsByteCopy()
    {
        byte[] partial = [10, 20, 30, 40];
        var source = Image(3, 1, White, Magenta0, partial);
        var snapshot = (byte[])source.Pixels.Clone();

        var result = source.Resample(3, 1);

        Assert.Equal(3, result.Width);
        Assert.Equal(1, result.Height);
        AssertBytes(snapshot, result.Pixels, "same-size Resample");
        AssertBytes(snapshot, source.Pixels, "source changed by Resample");
    }

    /// <summary>CONTROL. Nearest scaling never mixes pixels, so keyed pixels copy through exactly
    /// (matte RGB included).</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_ScaleNearest_CopiesKeyedPixelsExactly()
    {
        var result = Image(2, 1, White, Magenta0).ScaleNearest(2);

        Assert.Equal(4, result.Width);
        Assert.Equal(2, result.Height);
        byte[][] row = [White, White, Magenta0, Magenta0];
        AssertBytes(row.Concat(row).SelectMany(p => p).ToArray(), result.Pixels, "ScaleNearest(2)");
    }

    /// <summary>CONTROL. PackComposer sends a uniform integer multiple (2x1 into 4x2) to ScaleNearest,
    /// not Resample, so the keyed tile arrives unblended.</summary>
    [Fact, Trait("Resample", "Control")]
    public void Control_PackComposerIntegerMultiple_UsesNearest()
    {
        var sheet = ComposeIntoCanvas(Image(2, 1, White, Magenta0), 4, 2);

        Assert.NotNull(sheet);
        byte[][] row = [White, White, Magenta0, Magenta0];
        AssertBytes(row.Concat(row).SelectMany(p => p).ToArray(), sheet!.Pixels, "PackComposer 2x1 -> 4x2");
    }

    // =========================================================================================
    // Helpers
    // =========================================================================================

    /// <summary>An 8x8 opaque magenta cell with a white 3x3 square at columns and rows 3..5, keyed
    /// with KeyOutMatte. The keyed result is checked exactly before it is returned, so these tests
    /// cannot pass by accident if the key did not run:
    /// <list type="bullet">
    /// <item>Magenta has d = 0 &lt;= 55, so its alpha becomes 0 and its RGB is untouched.</item>
    /// <item>White has d = 255, its despill fraction is 0, it is not warm, and it has no magenta
    /// excess, so it stays opaque.</item>
    /// <item>SuppressFringe's margin of 2 does not reach columns or rows 3..5.</item>
    /// </list></summary>
    private static RgbaImage KeyedWhiteSquareOnMagenta()
    {
        var img = new RgbaImage(8, 8);
        img.Fill(255, 0, 255);
        for (var y = 3; y <= 5; y++)
        {
            for (var x = 3; x <= 5; x++)
            {
                White.CopyTo(img.Pixels, img.Offset(x, y));
            }
        }

        AlphaKeyer.KeyOutMatte(img);

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var inside = x is >= 3 and <= 5 && y is >= 3 and <= 5;
                AssertExact(inside ? White : Magenta0, img, x, y, "KeyOutMatte precondition");
            }
        }
        return img;
    }

    private static RgbaImage? ComposeIntoCanvas(RgbaImage art, int width, int height)
    {
        var entry = new PackEntry(
            "sheet.png",
            [new PackPlacement("tile", PackTransform.None, new PackRect(0, 0, width, height))],
            new PackSize(width, height));
        return PackComposer.Compose(entry, (key, _) => key == "tile" ? art : null, DarkParams.Default);
    }

    /// <summary>Cells with (x + y) even are visible, at alphas 255/191/128/64 chosen by a fixed hash.
    /// Odd cells have alpha 0.</summary>
    private static RgbaImage Checkerboard(
        int width, int height, Func<int, int, byte[]> visibleRgb, Func<int, int, byte[]> transparentRgb)
    {
        byte[] alphas = [255, 191, 128, 64];
        var img = new RgbaImage(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var visible = (x + y) % 2 == 0;
                var rgb = visible ? visibleRgb(x, y) : transparentRgb(x, y);
                var o = img.Offset(x, y);
                img.Pixels[o] = rgb[0];
                img.Pixels[o + 1] = rgb[1];
                img.Pixels[o + 2] = rgb[2];
                img.Pixels[o + 3] = visible ? alphas[Hash(x, y, 1) % 4] : (byte)0;
            }
        }
        return img;
    }

    private static Func<int, int, byte[]> RandomRgb(int salt) => (x, y) =>
    {
        var h = Hash(x, y, salt);
        return [(byte)h, (byte)(h >> 8), (byte)(h >> 16)];
    };

    /// <summary>A fixed integer hash, so the property inputs are deterministic and do not depend on
    /// System.Random's algorithm.</summary>
    private static uint Hash(int x, int y, int salt)
    {
        unchecked
        {
            var h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(salt * 83492791);
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            h ^= h >> 15;
            return h;
        }
    }

    private static void AssertBounded(int sw, int sh, int dw, int dh)
    {
        Assert.InRange(sw, 1, 8);
        Assert.InRange(sh, 1, 8);
        Assert.InRange(dw, 1, 16);
        Assert.InRange(dh, 1, 16);
    }

    private static RgbaImage Image(int width, int height, params byte[][] pixels)
    {
        Assert.Equal(width * height, pixels.Length);
        return new RgbaImage(width, height, pixels.SelectMany(p => p).ToArray());
    }

    private static RgbaImage Strip(bool vertical, byte[][] pixels) =>
        vertical ? Image(1, pixels.Length, pixels) : Image(pixels.Length, 1, pixels);

    private static (int X, int Y) At(bool vertical, int i) => vertical ? (0, i) : (i, 0);

    private static string Label(string kind, bool vertical, bool mirrored) =>
        $"{kind} {(vertical ? "vertical" : "horizontal")} {(mirrored ? "[M,W]" : "[W,M]")}";

    private static byte[] Get(RgbaImage img, int x, int y) => img.Pixels.AsSpan(img.Offset(x, y), 4).ToArray();

    private static string Show(byte[] p) => $"({p[0]},{p[1]},{p[2]},{p[3]})";

    private static void AssertExact(byte[] expected, RgbaImage img, int x, int y, string label)
    {
        var actual = Get(img, x, y);
        Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan()),
            $"{label} ({x},{y}): expected {Show(expected)}, got {Show(actual)}");
    }

    /// <summary>Alpha exact. Each RGB channel within <see cref="RgbTolerance"/> of the exact
    /// alpha-weighted value.</summary>
    private static void AssertWeighted(
        RgbaImage img, int x, int y, double r, double g, double b, byte a, string label)
    {
        var p = Get(img, x, y);
        var ok = p[3] == a &&
                 Math.Abs(p[0] - r) <= RgbTolerance &&
                 Math.Abs(p[1] - g) <= RgbTolerance &&
                 Math.Abs(p[2] - b) <= RgbTolerance;
        Assert.True(ok,
            $"{label} ({x},{y}): expected alpha-weighted RGB ~({r}, {g}, {b}) +/-{RgbTolerance} " +
            $"with alpha exactly {a}; got {Show(p)}");
    }

    private static void AssertVisiblePixelsNear(RgbaImage img, double r, double g, double b, string label)
    {
        var visible = 0;
        var bad = new List<string>();
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                var p = Get(img, x, y);
                if (p[3] == 0)
                {
                    continue;
                }
                visible++;
                if (Math.Abs(p[0] - r) > RgbTolerance || Math.Abs(p[1] - g) > RgbTolerance ||
                    Math.Abs(p[2] - b) > RgbTolerance)
                {
                    bad.Add($"({x},{y}) {Show(p)}");
                }
            }
        }
        Assert.True(visible > 0, $"{label}: premise: some output pixel is visible");
        Assert.True(bad.Count == 0,
            $"{label}: {bad.Count}/{visible} visible pixels are not ~({r},{g},{b}), e.g. {string.Join("; ", bad.Take(4))}");
    }

    private static void AssertBytes(byte[] expected, byte[] actual, string label)
    {
        Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan()),
            $"{label}: expected [{string.Join(",", expected)}], got [{string.Join(",", actual)}]");
    }
}
