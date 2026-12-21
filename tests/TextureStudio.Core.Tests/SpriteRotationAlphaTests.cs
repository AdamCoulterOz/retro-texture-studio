using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Alpha-weighted colour in the ROTATED path of <see cref="SpriteFootprint.ApplyPlacement"/>.
///
/// The bug: when Rotation != 0, ApplyPlacement does not go through <see cref="RgbaImage.Resample"/>
/// (which now weights RGB by alpha). It inverse-maps every destination pixel and runs its own
/// bilinear sampler, blending R, G, B and A with the same weights. Two things leak into visible
/// edge pixels as a result:
/// <list type="bullet">
/// <item>The matte RGB that <see cref="AlphaKeyer.KeyOutMatte"/> leaves under alpha 0, e.g. (255, 0, 255).</item>
/// <item>The area outside the source, which the sampler reads as (0, 0, 0, 0), so it darkens the
/// partly covered rim of opaque art.</item>
/// </list>
///
/// The contract pinned here:
/// <list type="bullet">
/// <item>Visible output RGB = sum(w * a * c) / sum(w * a), using the bilinear weights the rotated
/// sampler uses today. Taps outside the source count as alpha 0.</item>
/// <item>Output alpha matches the legacy coverage byte for byte: sum(w * a), truncated, with
/// out-of-source taps = 0. The coverage still falls off at the art's edge. Only its colour
/// changes.</item>
/// <item>Where every contributing tap is opaque, legacy bytes are kept exactly. That matches the
/// policy RgbaImage.Resample already follows.</item>
/// <item>NOT pinned: the RGB of output pixels whose alpha is 0. SpriteFootprint states no policy for
/// them, unlike RgbaImage.Resample's documented fallback, so only their alpha is checked.</item>
/// </list>
///
/// Hand geometry. <see cref="QuarterTurnHalfPixel"/> is (Scale 1, OffsetX .25, OffsetY 0, Rotation 90)
/// on a 2x2 source. Reading ApplyPlacement, x0 = .5, y0 = 0, cx = 1.5 and cy = 1. At a quarter
/// turn ApplyPlacement uses exact coefficients, cos = 0 and sin = -1. That leaves the
/// exact source point (srcX, srcY) = (y, 1.5 - x), with fx = 0 and fy = .5:
/// <list type="bullet">
/// <item>dest (1, y) = .5 * src(y, 0) + .5 * src(y, 1), two in-image taps.</item>
/// <item>dest (0, y) = .5 * src(y, 1) + .5 * outside (transparent black).</item>
/// </list>
/// The source's top row ends up in the right-hand column, so the rotation is clockwise, as the
/// CSS preview shows it.
///
/// Rotated path: every test goes through <see cref="ApplyRotated"/>. It checks that the placement is
/// not the identity and that |Rotation| is well above the 1e-9 fast-path cut-off. It also checks
/// that the output coverage differs from the same placement at Rotation 0, so the rotated sampler
/// demonstrably ran.
///
/// Rounding: alpha is always exact. Alpha-weighted RGB may be non-integer, or land 1 ULP under an
/// integer, so those checks accept |actual - exact| &lt;= 1. Every RED case is off by at least 15
/// today. Controls are exact bytes, chosen so the expected value is the same whatever formula a
/// fix uses (.5 weights, opaque taps).
///
/// The alpha oracle (<see cref="LegacyAlpha"/>) only covers the ALPHA channel. It redoes the
/// documented inverse map in the same arithmetic order, which byte-exact truncation requires.
/// It never computes RGB, so no expected colour comes from the production code.
///
/// RED TODAY = fails against the current code (Trait "RotatedPlacement" = "RedToday").
/// CONTROL = passes before and after the fix (Trait "RotatedPlacement" = "Control").
/// Sources are at most 8x8, the output is the source size, and angles are within +-90.</summary>
public class SpriteRotationAlphaTests
{
    private const string TraitName = "RotatedPlacement";
    private const string Red = "RedToday";
    private const string Control = "Control";
    private const double RgbTolerance = 1.0;

    private static readonly byte[] White = [255, 255, 255, 255];
    private static readonly byte[] Magenta0 = [255, 0, 255, 0]; // keyed matte: RGB kept, alpha 0
    private static readonly byte[] Clear = [0, 0, 0, 0];

    /// <summary>On a 2x2 source this samples (y, 1.5 - x) exactly. See the class remarks.</summary>
    private static readonly SpritePlacement QuarterTurnHalfPixel = new(1, 0.25, 0, 90);

    // =========================================================================================
    // Hand-derived: 2x2 source, quarter turn, half-pixel offset
    // =========================================================================================

    /// <summary>RED TODAY. One visible pixel. src(0,0) is opaque art and the other three pixels are
    /// matte at alpha 0. dest (1,0) = .5 art + .5 matte, so A = 127.5, truncated to 127. RGB must be
    /// the art's own colour. Today each channel is (art + matte) / 2. The other three destination
    /// pixels mix only alpha-0 taps (or outside), so A = 0.</summary>
    [Theory, Trait(TraitName, Red)]
    [InlineData(255, 255, 255, 255, 0, 255)] // white on magenta: today (255,127,255)
    [InlineData(255, 255, 255, 0, 0, 0)]     // white on black: today (127,127,127)
    [InlineData(255, 0, 0, 0, 255, 0)]       // red on green: today (127,127,0)
    [InlineData(40, 80, 120, 200, 10, 250)]  // arbitrary: today (120,45,185)
    public void QuarterTurn_TransparentMatteColour_DoesNotTintVisibleEdge(
        int ar, int ag, int ab, int mr, int mg, int mb)
    {
        byte[] art = [(byte)ar, (byte)ag, (byte)ab, 255];
        byte[] matte = [(byte)mr, (byte)mg, (byte)mb, 0];
        var source = Square(art, matte, matte, matte);

        var result = ApplyRotated(source, QuarterTurnHalfPixel);

        AssertWeighted(result, 1, 0, ar, ag, ab, 127, $"art ({ar},{ag},{ab}) over matte ({mr},{mg},{mb})");
        AssertAlpha(0, result, 0, 0, "matte + outside");
        AssertAlpha(0, result, 1, 1, "matte + matte");
        AssertAlpha(0, result, 0, 1, "matte + outside");
    }

    /// <summary>RED TODAY. Partial alphas, every weight .5. Source layout: src(0,0) = White,
    /// src(1,0) = (240,0,0,255), src(0,1) = (0,0,0,85), src(1,1) = (0,240,0,51).
    /// <list type="bullet">
    /// <item>(1,0) = .5 White + .5 black85: sum(w*a) = 127.5 + 42.5 = 170, so A = 170 and
    /// RGB = 127.5 * 255 / 170 = 191.25. Today RGB 127.</item>
    /// <item>(1,1) = .5 red + .5 green51: sum(w*a) = 127.5 + 25.5 = 153, so A = 153,
    /// R = 127.5 * 240 / 153 = 200 and G = 25.5 * 240 / 153 = 40. Today (120, 120, 0).</item>
    /// <item>(0,1) = .5 green51 + .5 outside: A = 25.5, so 25, and RGB = (0, 240, 0). Today
    /// (0, 120, 0), darkened by the outside tap.</item>
    /// <item>(0,0) = .5 black85 + .5 outside: A = 42.5, so 42, and RGB is black either way.</item>
    /// </list></summary>
    [Fact, Trait(TraitName, Red)]
    public void QuarterTurn_PartialAlpha_WeightsRgbByAlpha()
    {
        var source = Square(White, [240, 0, 0, 255], [0, 0, 0, 85], [0, 240, 0, 51]);

        var result = ApplyRotated(source, QuarterTurnHalfPixel);

        AssertWeighted(result, 1, 0, 191.25, 191.25, 191.25, 170, "white(255) + black(85)");
        AssertWeighted(result, 1, 1, 200, 40, 0, 153, "red(255) + green(51)");
        AssertWeighted(result, 0, 1, 0, 240, 0, 25, "green(51) + outside");
        AssertWeighted(result, 0, 0, 0, 0, 0, 42, "black(85) + outside");
    }

    /// <summary>RED TODAY. This is the visibly important case: a sprite edge with no matte at all.
    /// The 2x2 source is a single colour C at alpha A. The left column samples half a source pixel
    /// and half of the area outside it. Outside counts as transparent black, so coverage halves
    /// (A/2, truncated). The colour must stay C. Today it is C/2.
    /// The right column only has in-image taps, so it is C at A exactly, today and after.</summary>
    [Theory, Trait(TraitName, Red)]
    [InlineData(40, 160, 220, 255)]  // today (20,80,110,127)
    [InlineData(255, 255, 255, 255)] // today (127,127,127,127)
    [InlineData(200, 10, 90, 128)]   // partial-alpha art: today (100,5,45,64)
    public void QuarterTurn_OutsideImage_DoesNotDarkenEdgeArt(int r, int g, int b, int a)
    {
        byte[] c = [(byte)r, (byte)g, (byte)b, (byte)a];
        var source = Square(c, c, c, c);

        var result = ApplyRotated(source, QuarterTurnHalfPixel);

        var half = (byte)(a / 2); // .5 * a, truncated: 127 for 255, 64 for 128
        AssertWeighted(result, 0, 0, r, g, b, half, "half source, half outside");
        AssertWeighted(result, 0, 1, r, g, b, half, "half source, half outside");
        AssertExact(c, result, 1, 0, "both taps in image");
        AssertExact(c, result, 1, 1, "both taps in image");
    }

    // =========================================================================================
    // Hand-derived controls (green today and after)
    // =========================================================================================

    /// <summary>CONTROL. Opaque interior with distinct colours. dest (1,y) mixes two opaque in-image
    /// taps at .5 / .5 (column 0 holds whatever is on the outside rim, and is not checked here).
    /// <list type="bullet">
    /// <item>(1,0) = .5 (201,10,0) + .5 (100,31,255) = (150.5, 20.5, 127.5), so (150, 20, 127, 255).</item>
    /// <item>(1,1) = .5 (10,250,33) + .5 (11,50,77) = (10.5, 150, 55), so (10, 150, 55, 255).</item>
    /// </list>
    /// With uniform alpha, sum(w*a*c) / sum(w*a) gives exactly these doubles too.</summary>
    [Fact, Trait(TraitName, Control)]
    public void QuarterTurn_OpaqueInterior_ByteIdentical()
    {
        var source = Square([201, 10, 0, 255], [10, 250, 33, 255], [100, 31, 255, 255], [11, 50, 77, 255]);

        var result = ApplyRotated(source, QuarterTurnHalfPixel);

        AssertExact([150, 20, 127, 255], result, 1, 0, "opaque interior");
        AssertExact([10, 150, 55, 255], result, 1, 1, "opaque interior");
    }

    /// <summary>CONTROL. Zero rotation takes the fast path through RgbaImage.Resample, which is
    /// already fixed. Scale .5 on 2x2 is Resample(1, 1), a box over all four pixels:
    /// W, M0 / M0, W gives sum a = 510, so A = 127, and RGB = 2 * 255 * 255 / 510 = 255, i.e. white.
    /// The result lands at (0,0) and the rest of the zeroed canvas stays (0,0,0,0).</summary>
    [Fact, Trait(TraitName, Control)]
    public void ZeroRotation_UsesFixedResample()
    {
        var placement = new SpritePlacement(0.5, 0, 0, 0);
        Assert.True(placement.Rotation == 0, "premise: fast (unrotated) path");
        var source = Square(White, Magenta0, Magenta0, White);

        var result = SpriteFootprint.ApplyPlacement(source, placement);

        AssertExact([255, 255, 255, 127], result, 0, 0, "resampled");
        AssertExact(Clear, result, 1, 0, "canvas");
        AssertExact(Clear, result, 0, 1, "canvas");
        AssertExact(Clear, result, 1, 1, "canvas");
    }

    /// <summary>CONTROL. The rotated path must not write into its input.</summary>
    [Fact, Trait(TraitName, Control)]
    public void Rotated_SourceUnchanged()
    {
        var source = Checkerboard(8, 8, RandomRgb(salt: 5), (_, _) => [255, 0, 255]);
        var snapshot = (byte[])source.Pixels.Clone();

        ApplyRotated(source, new SpritePlacement(0.75, 0.125, 0.0625, 30));

        Assert.True(snapshot.AsSpan().SequenceEqual(source.Pixels.AsSpan()), "ApplyPlacement modified its source");
    }

    // =========================================================================================
    // Properties at ordinary angles
    // =========================================================================================

    /// <summary>RED TODAY on every row. Two keyed checkerboards share their visible cells but have
    /// different RGB under alpha 0: magenta in one, G &gt;= 128 in the other.
    /// <list type="bullet">
    /// <item>Alpha must match everywhere. This holds today.</item>
    /// <item>Wherever alpha &gt; 0, RGB must match exactly. An alpha-0 tap contributes w*0*c = 0
    /// exactly, so there is no tolerance.</item>
    /// </list></summary>
    [Theory, Trait(TraitName, Red)]
    [MemberData(nameof(Placements))]
    public void Property_TransparentRgb_NeverReachesVisibleOutput(
        int w, int h, double scale, double ox, double oy, double rotation)
    {
        var placement = new SpritePlacement(scale, ox, oy, rotation);
        var a = Checkerboard(w, h, RandomRgb(salt: 2), (_, _) => [255, 0, 255]);
        var b = Checkerboard(w, h, RandomRgb(salt: 2), (x, y) =>
        {
            var hh = Hash(x, y, 3);
            return [(byte)hh, (byte)(128 | (hh >> 8)), (byte)(hh >> 16)];
        });

        var ra = ApplyRotated(a, placement);
        var rb = ApplyRotated(b, placement);

        var visible = 0;
        var mismatches = new List<string>();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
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
            $"{Describe(w, h, placement)}: {mismatches.Count}/{visible} visible pixels change with transparent RGB, " +
            $"e.g. {string.Join("; ", mismatches.Take(4))}");
    }

    /// <summary>RED TODAY on every row. Every visible cell is C = (30, 200, 90) at alpha
    /// 255/191/128/64, and the alpha-0 cells are magenta. An alpha-weighted mean of a single colour
    /// is that colour. Outside taps add nothing either, so every pixel with alpha &gt; 0 must be C
    /// (+-1).</summary>
    [Theory, Trait(TraitName, Red)]
    [MemberData(nameof(Placements))]
    public void Property_SingleColourArtOverMatte_StaysThatColour(
        int w, int h, double scale, double ox, double oy, double rotation)
    {
        var placement = new SpritePlacement(scale, ox, oy, rotation);
        var source = Checkerboard(w, h, (_, _) => [30, 200, 90], (_, _) => [255, 0, 255]);

        var result = ApplyRotated(source, placement);

        AssertVisiblePixelsNear(result, 30, 200, 90, Describe(w, h, placement));
    }

    /// <summary>RED TODAY on every row. A fully opaque single-colour sprite with no matte. The rim of
    /// the rotated rect samples outside the source, which is transparent black. That rim must
    /// still be C (+-1) wherever it is visible. Its partial alpha is checked separately, in the
    /// alpha oracle control. The premise checks that a partly covered rim pixel exists.</summary>
    [Theory, Trait(TraitName, Red)]
    [MemberData(nameof(Placements))]
    public void Property_OpaqueSprite_OutsideImageDoesNotDarkenRim(
        int w, int h, double scale, double ox, double oy, double rotation)
    {
        var placement = new SpritePlacement(scale, ox, oy, rotation);
        var source = new RgbaImage(w, h);
        source.Fill(30, 200, 90);

        var result = ApplyRotated(source, placement);

        var rim = 0;
        for (var i = 3; i < result.Pixels.Length; i += 4)
        {
            if (result.Pixels[i] is > 0 and < 255)
            {
                rim++;
            }
        }
        Assert.True(rim > 0, "premise: some visible pixel is only partly covered");
        AssertVisiblePixelsNear(result, 30, 200, 90, Describe(w, h, placement));
    }

    /// <summary>CONTROL. Output alpha equals the legacy coverage (<see cref="LegacyAlpha"/>) byte for
    /// byte on a keyed checkerboard, including the outside-image fall-off.</summary>
    [Theory, Trait(TraitName, Control)]
    [MemberData(nameof(Placements))]
    public void Property_Alpha_MatchesLegacyCoverage(
        int w, int h, double scale, double ox, double oy, double rotation)
    {
        var placement = new SpritePlacement(scale, ox, oy, rotation);
        var source = Checkerboard(w, h, RandomRgb(salt: 7), (_, _) => [255, 0, 255]);

        var result = ApplyRotated(source, placement);

        var visible = 0;
        var bad = new List<string>();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var expected = LegacyAlpha(source, placement, x, y);
                var actual = result.Pixels[result.Offset(x, y) + 3];
                visible += actual > 0 ? 1 : 0;
                if (expected != actual)
                {
                    bad.Add($"({x},{y}) expected {expected}, got {actual}");
                }
            }
        }
        Assert.True(visible > 0, "premise: some output pixel is visible");
        Assert.True(bad.Count == 0,
            $"{Describe(w, h, placement)}: alpha differs from legacy coverage at {bad.Count} pixels, " +
            $"e.g. {string.Join("; ", bad.Take(4))}");
    }

    /// <summary>CONTROL. Opaque interior at non-dyadic weights. The source is opaque yellow
    /// (255, 255, 0) everywhere. Inside the image, R, G and A are all 255, so the legacy straight
    /// sampler gives R and G the same bytes as A, and B is 0. At every destination pixel whose four
    /// taps lie inside the source (all opaque), the output must be exactly
    /// (alpha, alpha, 0, alpha), with alpha from <see cref="LegacyAlpha"/>. The rim is left out,
    /// because the fix is meant to change it.</summary>
    [Theory, Trait(TraitName, Control)]
    [MemberData(nameof(Placements))]
    public void Property_OpaqueInterior_KeepsLegacyBytes(
        int w, int h, double scale, double ox, double oy, double rotation)
    {
        var placement = new SpritePlacement(scale, ox, oy, rotation);
        var source = new RgbaImage(w, h);
        source.Fill(255, 255, 0);

        var result = ApplyRotated(source, placement);

        var interior = 0;
        var bad = new List<string>();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (InverseMap(w, h, placement, x, y) is not { } t ||
                    t.Ix < 0 || t.Iy < 0 || t.Ix + 1 >= w || t.Iy + 1 >= h)
                {
                    continue;
                }
                interior++;
                var a = LegacyAlpha(source, placement, x, y);
                byte[] expected = [a, a, 0, a];
                var actual = Get(result, x, y);
                if (!expected.AsSpan().SequenceEqual(actual.AsSpan()))
                {
                    bad.Add($"({x},{y}) expected {Show(expected)}, got {Show(actual)}");
                }
            }
        }
        Assert.True(interior > 0, "premise: some destination pixel has all four taps inside the source");
        Assert.True(bad.Count == 0,
            $"{Describe(w, h, placement)}: {bad.Count}/{interior} interior pixels changed, e.g. {string.Join("; ", bad.Take(4))}");
    }

    /// <summary>(width, height, scale, offsetX, offsetY, rotation). Sources are at most 8x8 and the
    /// angles are ordinary. The 90-degree row has a half-pixel offset (.0625 * 8), so its taps
    /// actually blend.</summary>
    public static TheoryData<int, int, double, double, double, double> Placements => new()
    {
        { 8, 8, 1.0, 0.0, 0.0, 30.0 },
        { 8, 8, 1.0, 0.0, 0.0, 45.0 },
        { 8, 8, 0.75, 0.125, 0.0625, -30.0 },
        { 7, 5, 0.8, 0.125, 0.1, 45.0 }, // .1 had no partial-coverage rim; .125 samples five rim pixels.
        { 8, 8, 1.0, 0.0625, 0.0, 90.0 },
        { 6, 8, 0.5, 0.25, 0.25, -45.0 },
    };

    // =========================================================================================
    // Helpers
    // =========================================================================================

    /// <summary>Runs ApplyPlacement and proves the rotated sampler ran. ApplyPlacement returns its
    /// input for an identity placement, and takes the Array.Copy/Resample fast path when
    /// |Rotation| &lt; 1e-9. The rotated output's alpha must also differ from the same placement at
    /// Rotation 0.</summary>
    private static RgbaImage ApplyRotated(RgbaImage source, SpritePlacement placement)
    {
        Assert.InRange(source.Width, 1, 8);
        Assert.InRange(source.Height, 1, 8);
        Assert.InRange(placement.Rotation, -90.0, 90.0);
        Assert.False(placement.IsIdentity, "premise: placement is not the identity");
        Assert.True(Math.Abs(placement.Rotation) >= 1,
            $"premise: rotation {placement.Rotation} is far from the 1e-9 fast-path cut-off");

        var result = SpriteFootprint.ApplyPlacement(source, placement);
        var unrotated = SpriteFootprint.ApplyPlacement(source, placement with { Rotation = 0 });

        Assert.Equal(source.Width, result.Width);
        Assert.Equal(source.Height, result.Height);
        Assert.False(AlphaChannel(result).AsSpan().SequenceEqual(AlphaChannel(unrotated).AsSpan()),
            "premise: rotated coverage differs from the zero-rotation path, so the rotated sampler ran");
        return result;
    }

    private readonly record struct Taps(int Ix, int Iy, double Fx, double Fy);

    /// <summary>The documented inverse map, rotate about the placed centre then unscale and
    /// untranslate, in ApplyPlacement's arithmetic order so that truncated alpha comes out exactly
    /// the same. Null when the point falls outside the source's sampling domain (the pixel stays
    /// on the zeroed canvas).</summary>
    private static Taps? InverseMap(int w, int h, SpritePlacement p, int x, int y)
    {
        var x0 = p.OffsetX * w;
        var y0 = p.OffsetY * h;
        var cx = x0 + w * p.Scale / 2;
        var cy = y0 + h * p.Scale / 2;
        // ApplyPlacement uses exact coefficients at quarter turns, so the oracle must too: trig
        // residue there moves a truncated byte by one. The angles here are within +-90.
        var rad = p.Rotation * Math.PI / 180.0;
        var (cos, sin) = p.Rotation switch
        {
            90 => (0.0, -1.0),
            -90 => (0.0, 1.0),
            _ => (Math.Cos(-rad), Math.Sin(-rad)),
        };
        var relX = x + 0.5 - cx;
        var relY = y + 0.5 - cy;
        var ux = cx + relX * cos - relY * sin;
        var uy = cy + relX * sin + relY * cos;
        var srcX = (ux - x0) / p.Scale - 0.5;
        var srcY = (uy - y0) / p.Scale - 0.5;
        if (srcX < -0.5 || srcY < -0.5 || srcX > w - 0.5 || srcY > h - 0.5)
        {
            return null;
        }
        var ix = (int)Math.Floor(srcX);
        var iy = (int)Math.Floor(srcY);
        return new Taps(ix, iy, srcX - ix, srcY - iy);
    }

    /// <summary>Legacy coverage, ALPHA ONLY: the bilinear blend of source alpha with out-of-source taps
    /// = 0, clamped and truncated.</summary>
    private static byte LegacyAlpha(RgbaImage source, SpritePlacement p, int x, int y)
    {
        if (InverseMap(source.Width, source.Height, p, x, y) is not { } t)
        {
            return 0;
        }
        double A(int sx, int sy) =>
            sx < 0 || sy < 0 || sx >= source.Width || sy >= source.Height
                ? 0
                : source.Pixels[source.Offset(sx, sy) + 3];
        var top = A(t.Ix, t.Iy) * (1 - t.Fx) + A(t.Ix + 1, t.Iy) * t.Fx;
        var bottom = A(t.Ix, t.Iy + 1) * (1 - t.Fx) + A(t.Ix + 1, t.Iy + 1) * t.Fx;
        return (byte)Math.Clamp(top * (1 - t.Fy) + bottom * t.Fy, 0, 255);
    }

    /// <summary>A 2x2 image laid out as: src(0,0) = p00, src(1,0) = p10 / src(0,1) = p01, src(1,1) = p11.</summary>
    private static RgbaImage Square(byte[] p00, byte[] p10, byte[] p01, byte[] p11) =>
        new(2, 2, new[] { p00, p10, p01, p11 }.SelectMany(p => p).ToArray());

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

    /// <summary>A fixed integer hash, so the inputs are deterministic and do not depend on System.Random.</summary>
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

    private static byte[] AlphaChannel(RgbaImage img)
    {
        var a = new byte[img.Width * img.Height];
        for (var i = 0; i < a.Length; i++)
        {
            a[i] = img.Pixels[i * 4 + 3];
        }
        return a;
    }

    private static string Describe(int w, int h, SpritePlacement p) =>
        $"{w}x{h} scale {p.Scale} offset ({p.OffsetX},{p.OffsetY}) rot {p.Rotation}";

    private static byte[] Get(RgbaImage img, int x, int y) => img.Pixels.AsSpan(img.Offset(x, y), 4).ToArray();

    private static string Show(byte[] p) => $"({p[0]},{p[1]},{p[2]},{p[3]})";

    private static void AssertExact(byte[] expected, RgbaImage img, int x, int y, string label)
    {
        var actual = Get(img, x, y);
        Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan()),
            $"{label} ({x},{y}): expected {Show(expected)}, got {Show(actual)}");
    }

    private static void AssertAlpha(byte expected, RgbaImage img, int x, int y, string label)
    {
        var actual = Get(img, x, y);
        Assert.True(actual[3] == expected,
            $"{label} ({x},{y}): expected alpha {expected} (RGB not pinned), got {Show(actual)}");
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
}
