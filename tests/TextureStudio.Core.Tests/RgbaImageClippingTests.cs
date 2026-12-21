using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Coordinate-clipping contract for <see cref="RgbaImage.Paste"/>.
///
/// Expected results are derived per DESTINATION pixel from the coordinate relation
/// sx = x - dx, sy = y - dy against untouched copies of the original buffers: a destination
/// pixel takes the source pixel (all four channels, no blending) when (sx, sy) lies inside the
/// source, and otherwise keeps its original value. The source must be unchanged.
///
/// Context (red phase): the pre-fix Paste clipped rows above/below the destination and the
/// right edge, but a negative dx did not clip the left edge. The two "Direct regressions"
/// tests below failed against it. No production caller passed a negative dx, so this was a
/// latent API defect rather than observed user-facing corruption. The fixed Paste clips
/// all four sides, and every test here is expected to pass as a regression.
///
/// Self-paste (src == this) is deliberately not covered: there is no documented overlap
/// contract, and these tests do not invent one.</summary>
public class RgbaImageClippingTests
{
    private static readonly byte[] PixelA = [0x11, 0x22, 0x33, 0xFF];
    private static readonly byte[] PixelB = [0x44, 0x55, 0x66, 0x80];

    // ---- Direct regressions for the left-edge defect ------------------------------------

    [Fact]
    public void Paste_NegativeDxOnLowerRow_WritesOnlyVisiblePixel_AndNotPreviousRowEnd()
    {
        var dest = new RgbaImage(4, 2); // fully transparent
        var src = TwoPixelSource();

        dest.Paste(src, -1, 1);

        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var expected = (x, y) == (0, 1) ? PixelB : new byte[4];
                Assert.True(expected.SequenceEqual(PixelAt(dest, x, y)),
                    $"pixel ({x},{y}): expected {Hex(expected)}, got {Hex(PixelAt(dest, x, y))}");
            }
        }
        byte[] srcExpected = [.. PixelA, .. PixelB];
        Assert.Equal(srcExpected, src.Pixels);
    }

    [Fact]
    public void Paste_NegativeDxOnTopRow_DoesNotThrow_AndWritesOnlyVisiblePixel()
    {
        var dest = new RgbaImage(4, 2); // fully transparent
        var src = TwoPixelSource();

        var ex = Record.Exception(() => dest.Paste(src, -1, 0));

        Assert.Null(ex);
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var expected = (x, y) == (0, 0) ? PixelB : new byte[4];
                Assert.True(expected.SequenceEqual(PixelAt(dest, x, y)),
                    $"pixel ({x},{y}): expected {Hex(expected)}, got {Hex(PixelAt(dest, x, y))}");
            }
        }
        byte[] srcExpected = [.. PixelA, .. PixelB];
        Assert.Equal(srcExpected, src.Pixels);
    }

    // ---- Named edge / corner / fully-outside cases --------------------------------------

    [Theory]
    // Controls on edges that are already clipped.
    [InlineData(5, 4, 2, 2, 1, 1)]   // interior
    [InlineData(5, 4, 3, 2, 3, 1)]   // right edge, partial
    [InlineData(5, 4, 2, 3, 1, -1)]  // top edge, partial
    [InlineData(5, 4, 2, 3, 1, 2)]   // bottom edge, partial
    [InlineData(5, 4, 2, 2, 4, -1)]  // top-right corner
    [InlineData(5, 4, 2, 2, 4, 3)]   // bottom-right corner
    [InlineData(5, 4, 2, 2, 5, 1)]   // fully outside right
    [InlineData(5, 4, 2, 2, 1, -2)]  // fully outside top
    [InlineData(5, 4, 2, 2, 1, 4)]   // fully outside bottom
    [InlineData(5, 4, 2, 2, -2, -2)] // fully outside top-left (no row in range)
    [InlineData(3, 2, 5, 4, 0, 0)]   // source larger than destination, anchored at origin
    [InlineData(1, 1, 1, 1, 0, 0)]   // 1x1 onto 1x1
    // Left-edge cases (negative dx).
    [InlineData(5, 4, 3, 2, -1, 1)]  // left edge, partial
    [InlineData(5, 4, 3, 2, -2, 0)]  // left edge, partial, top row
    [InlineData(5, 4, 2, 2, -1, -1)] // top-left corner
    [InlineData(5, 4, 2, 2, -1, 3)]  // bottom-left corner
    [InlineData(5, 4, 2, 2, -2, 1)]  // fully outside left (touching)
    [InlineData(5, 4, 2, 2, -3, 2)]  // fully outside left (gap)
    [InlineData(3, 2, 5, 4, -1, -1)] // source larger than destination, covers it entirely
    public void Paste_ClipsToDestination(int destW, int destH, int srcW, int srcH, int dx, int dy)
    {
        var failure = RunCase(destW, destH, srcW, srcH, dx, dy);
        Assert.True(failure is null, failure);
    }

    // ---- Bounded deterministic matrix ---------------------------------------------------
    // Dest sides {1,2,4}, source sides {1,2,3}, dx in [-srcW-1, destW+1], dy in
    // [-srcH-1, destH+1]: 4,356 tiny pastes in total, split by the sign of dx.

    [Fact]
    public void Paste_Matrix_NonNegativeDx_MatchesCoordinateReference()
        => AssertMatrix(dx => dx >= 0);

    [Fact]
    public void Paste_Matrix_NegativeDx_MatchesCoordinateReference()
        => AssertMatrix(dx => dx < 0);

    private static void AssertMatrix(Func<int, bool> includeDx)
    {
        int[] destSides = [1, 2, 4];
        int[] srcSides = [1, 2, 3];
        var failures = new List<string>();
        var cases = 0;
        foreach (var destW in destSides)
        foreach (var destH in destSides)
        foreach (var srcW in srcSides)
        foreach (var srcH in srcSides)
        {
            for (var dx = -srcW - 1; dx <= destW + 1; dx++)
            {
                if (!includeDx(dx))
                {
                    continue;
                }
                for (var dy = -srcH - 1; dy <= destH + 1; dy++)
                {
                    cases++;
                    var failure = RunCase(destW, destH, srcW, srcH, dx, dy);
                    if (failure is not null)
                    {
                        failures.Add(failure);
                    }
                }
            }
        }

        Assert.True(cases > 0, "matrix selected no cases");
        Assert.True(failures.Count == 0,
            $"{failures.Count} of {cases} cases failed; first few:\n" +
            string.Join("\n", failures.Take(8)));
    }

    // ---- Shared helpers -----------------------------------------------------------------

    /// <summary>Runs one paste and returns null on success or a description of the first
    /// difference (or the exception thrown).</summary>
    private static string? RunCase(int destW, int destH, int srcW, int srcH, int dx, int dy)
    {
        var label = $"dest {destW}x{destH}, src {srcW}x{srcH}, at ({dx},{dy})";
        var dest = SyntheticDest(destW, destH);
        var src = SyntheticSource(srcW, srcH);
        var destBefore = (byte[])dest.Pixels.Clone();
        var srcBefore = (byte[])src.Pixels.Clone();

        try
        {
            dest.Paste(src, dx, dy);
        }
        catch (Exception ex)
        {
            return $"{label}: threw {ex.GetType().Name}: {ex.Message}";
        }

        if (dest.Width != destW || dest.Height != destH || dest.Pixels.Length != destBefore.Length)
        {
            return $"{label}: destination shape changed";
        }
        if (!src.Pixels.SequenceEqual(srcBefore))
        {
            return $"{label}: source pixels were modified";
        }

        for (var y = 0; y < destH; y++)
        {
            for (var x = 0; x < destW; x++)
            {
                var sx = x - dx;
                var sy = y - dy;
                var inside = sx >= 0 && sx < srcW && sy >= 0 && sy < srcH;
                var expected = inside
                    ? srcBefore.AsSpan((sy * srcW + sx) * 4, 4).ToArray()
                    : destBefore.AsSpan((y * destW + x) * 4, 4).ToArray();
                var actual = PixelAt(dest, x, y);
                if (!expected.SequenceEqual(actual))
                {
                    var what = inside ? $"source ({sx},{sy})" : "original destination";
                    return $"{label}: pixel ({x},{y}) expected {what} {Hex(expected)}, got {Hex(actual)}";
                }
            }
        }
        return null;
    }

    /// <summary>Destination pixels: B is always 0x0F (never used by the source), alpha
    /// alternates 0x00 / 0x80 so preserved transparent and translucent pixels are checked.</summary>
    private static RgbaImage SyntheticDest(int w, int h)
    {
        var img = new RgbaImage(w, h);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                img.Pixels[o] = (byte)(0xD0 + x);
                img.Pixels[o + 1] = (byte)(0xE0 + y);
                img.Pixels[o + 2] = 0x0F;
                img.Pixels[o + 3] = (byte)((x + y) % 2 == 0 ? 0x00 : 0x80);
            }
        }
        return img;
    }

    /// <summary>Source pixels: unique (R, G) per coordinate, B is always 0xA5, and alpha
    /// varies (including 0x00 at the origin and 0xFF elsewhere) so a transparent source pixel
    /// must still replace the destination pixel rather than blend.</summary>
    private static RgbaImage SyntheticSource(int w, int h)
    {
        var img = new RgbaImage(w, h);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var o = (y * w + x) * 4;
                img.Pixels[o] = (byte)(0x10 * (x + 1));
                img.Pixels[o + 1] = (byte)(0x10 * (y + 1) + 1);
                img.Pixels[o + 2] = 0xA5;
                img.Pixels[o + 3] = (byte)((x + y) switch { 0 => 0x00, 1 => 0x7F, _ => 0xFF });
            }
        }
        return img;
    }

    private static RgbaImage TwoPixelSource() => new(2, 1, [.. PixelA, .. PixelB]);

    private static byte[] PixelAt(RgbaImage img, int x, int y)
        => img.Pixels.AsSpan((y * img.Width + x) * 4, 4).ToArray();

    private static string Hex(byte[] rgba) => Convert.ToHexString(rgba);
}
