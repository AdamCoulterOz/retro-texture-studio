using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Geometry validation and content of <see cref="RgbaImage.Crop"/> and
/// <see cref="RgbaImage.ScaleNearest"/>.
///
/// Contract pinned here:
/// <list type="bullet">
/// <item>Crop of a rectangle with positive area that is not wholly inside the source is
/// rejected. That covers a negative origin, an origin at or past an edge, a far edge past the
/// image, and origins whose 32-bit byte offset wraps back into the buffer. It must not return
/// pixels taken from the wrong place (another row, or a wrapped offset).</item>
/// <item>ScaleNearest with a negative factor, or a factor whose true target size does not fit,
/// is rejected for a non-empty source. It must not return a wrapped size (empty, or the
/// source's own size filled with one pixel).</item>
/// <item>Rejection is an <see cref="ArgumentException"/> (or a subtype), the same as the
/// constructor's contract for unrepresentable sizes. OverflowException does not count.</item>
/// <item>Valid in-bounds crops and whole-number scales produce the expected pixels
/// (crop: source pixel (x + i, y + j); nearest: source pixel (i / f, j / f)), and leave the
/// source unchanged.</item>
/// </list>
///
/// Not pinned in THIS file (when it was written, there was no call-site evidence for one answer):
/// <list type="bullet">
/// <item>Zero-area crops. SheetSlicer clamps its rectangle to the sheet and can produce zero
/// width/height at the edge. The fixed Crop has since documented a closed-bounds policy, and
/// RgbaImageEmptyCompatibilityTests and CoreReviewBoundaryTests pin it: zero area is allowed
/// on or inside the closed bounds and rejected outside them.</item>
/// <item>ScaleNearest(0). PackComposer.Fit computes target.Width / art.Width, which is 0 for an
/// unvalidated 0x0 PackRect, and gets back a 0x0 image to paste (a no-op). The fixed
/// ScaleNearest documents this as accepted, and the two files above pin it.</item>
/// <item>Whether ScaleNearest(1) or a full-size Crop returns a fresh instance. Still not
/// pinned anywhere.</item>
/// </list>
///
/// Sizes are bounded: every source is at most 8x4, and every valid output at most 54 pixels. Each
/// invalid row was chosen so that the pre-fix unchecked arithmetic produced a target or crop of
/// at most 8x4 (or threw first). That way the red-phase run could not allocate much or loop
/// for long. The fixed code rejects these rows before allocating.</summary>
public class RgbaImageTransformBoundaryTests
{
    private const int Max = int.MaxValue;
    private const int Min = int.MinValue;

    // ---- Crop: invalid rectangles ---------------------------------------------------------

    /// <summary>Each row comment records what the PRE-FIX code did with the row (the red phase):
    /// it either returned the wrong pixels without complaint, or already threw. The fixed Crop
    /// validates the rectangle up front, so every row is now expected to throw
    /// ArgumentOutOfRangeException.</summary>
    [Theory]
    // Byte offset wraps in 32 bits back into the buffer.
    [InlineData(4, 4, 1073741824, 0, 1, 1)]  // (2^30) * 4 = 2^32 -> offset 0: returns pixel (0,0)
    [InlineData(4, 4, 1073741825, 0, 1, 1)]  // 2^32 + 4 -> offset 4: returns pixel (1,0)
    [InlineData(4, 4, 0, 268435456, 1, 1)]   // (2^28 * 4) * 4 = 2^32 -> offset 0: pixel (0,0)
    [InlineData(8, 4, 0, 134217728, 1, 1)]   // (2^27 * 8) * 4 = 2^32 -> offset 0: pixel (0,0)
    // In range as a byte offset, but outside the rectangle: bleeds into a neighbouring row.
    [InlineData(4, 4, 4, 0, 1, 1)]           // x == Width: returns pixel (0,1)
    [InlineData(4, 4, 3, 0, 2, 1)]           // right edge past Width: returns (3,0), (0,1)
    [InlineData(4, 4, 0, 0, 5, 1)]           // wider than source: row 0 then (0,1)
    [InlineData(4, 4, -1, 1, 1, 1)]          // negative x on row 1: returns pixel (3,0)
    [InlineData(4, 4, -4, 1, 4, 1)]          // negative x on row 1: returns all of row 0
    // Already rejected before the fix (Array.Copy or the constructor threw); kept as controls.
    [InlineData(4, 4, -1, 0, 1, 1)]          // offset -4
    [InlineData(4, 4, 0, -1, 1, 1)]          // offset -16
    [InlineData(4, 4, 0, 4, 1, 1)]           // y == Height: offset 64 of 64
    [InlineData(4, 4, 0, 3, 1, 2)]           // bottom edge past Height
    [InlineData(4, 4, Max, 0, 1, 1)]         // Max * 4 wraps to -4
    [InlineData(4, 4, 0, Max, 1, 1)]         // Max * 4 * 4 wraps to -16
    [InlineData(4, 4, 0, 0, -1, 1)]          // negative width
    [InlineData(4, 4, 0, 0, 1, -1)]          // negative height
    public void Crop_RectangleNotInsideSource_ThrowsArgumentException(
        int srcWidth, int srcHeight, int x, int y, int w, int h)
    {
        var inside = x >= 0 && y >= 0 && w >= 0 && h >= 0 &&
                     (long)x + w <= srcWidth && (long)y + h <= srcHeight;
        Assert.False(inside, $"row premise: ({x},{y},{w},{h}) lies inside {srcWidth}x{srcHeight}");
        Assert.False(w == 0 || h == 0, "row premise: zero-area crops are not pinned here");

        var source = Source(srcWidth, srcHeight);
        AssertRejected($"{srcWidth}x{srcHeight}.Crop({x}, {y}, {w}, {h})", () => source.Crop(x, y, w, h));
    }

    // ---- Crop: valid rectangles -----------------------------------------------------------

    [Theory]
    [InlineData(4, 4, 0, 0, 4, 4)]  // whole image
    [InlineData(4, 4, 1, 1, 2, 2)]  // interior
    [InlineData(4, 4, 3, 3, 1, 1)]  // last pixel
    [InlineData(4, 4, 0, 3, 4, 1)]  // bottom row, full width
    [InlineData(4, 4, 3, 0, 1, 4)]  // right column, full height
    [InlineData(4, 4, 2, 1, 2, 3)]  // touches right and bottom edges
    [InlineData(5, 3, 4, 2, 1, 1)]  // non-square: last pixel
    [InlineData(5, 3, 1, 0, 4, 3)]  // non-square: full height, touches right edge
    [InlineData(5, 3, 0, 1, 5, 2)]  // non-square: full width, touches bottom edge
    public void Crop_RectangleInsideSource_CopiesThosePixels(
        int srcWidth, int srcHeight, int x, int y, int w, int h)
    {
        var source = Source(srcWidth, srcHeight);
        var snapshot = (byte[])source.Pixels.Clone();

        var crop = source.Crop(x, y, w, h);

        Assert.Equal(w, crop.Width);
        Assert.Equal(h, crop.Height);
        var expected = new byte[w * h * 4];
        for (var j = 0; j < h; j++)
        {
            for (var i = 0; i < w; i++)
            {
                Pixel(x + i, y + j).CopyTo(expected, (j * w + i) * 4);
            }
        }
        AssertBytes(expected, crop.Pixels, $"{srcWidth}x{srcHeight}.Crop({x}, {y}, {w}, {h})");
        AssertBytes(snapshot, source.Pixels, "source changed by Crop");
    }

    // ---- ScaleNearest: invalid factors ----------------------------------------------------

    /// <summary>Row comments record what the pre-fix unchecked 32-bit arithmetic produced. The
    /// fixed ScaleNearest computes sides in long and rejects all of these.</summary>
    [Theory]
    // True target size does not fit in int, and the 32-bit product wraps to a small size.
    [InlineData(4, 4, 1073741824)]   // 4 * 2^30 = 2^32 -> 0x0: returns an empty image
    [InlineData(8, 4, 1073741824)]   // 2^33, 2^32 -> 0x0
    [InlineData(4, 4, 1073741825)]   // 2^32 + 4 -> 4x4, every pixel = source (0,0)
    [InlineData(8, 4, 1073741825)]   // 2^33 + 8, 2^32 + 4 -> 8x4, every pixel = source (0,0)
    // Negative factor whose product wraps to a non-negative size.
    [InlineData(4, 4, -1073741824)]  // -2^32 -> 0x0
    [InlineData(4, 4, Min)]          // -2^33 -> 0x0
    [InlineData(4, 4, -1073741823)]  // -2^32 + 4 -> 4x4, every pixel = source (0,0)
    // Already rejected before the fix (the wrapped side was negative, so the constructor threw).
    [InlineData(4, 4, -1)]           // -4x-4
    [InlineData(4, 4, 536870912)]    // 4 * 2^29 = 2^31 -> int.MinValue
    [InlineData(4, 4, Max)]          // 2^33 - 4 -> -4
    public void ScaleNearest_NegativeOrUnrepresentableFactor_ThrowsArgumentException(
        int srcWidth, int srcHeight, int factor)
    {
        var fits = factor > 0 &&
                   (long)srcWidth * factor <= int.MaxValue && (long)srcHeight * factor <= int.MaxValue;
        Assert.False(fits, $"row premise: {srcWidth}x{srcHeight} * {factor} is representable");

        var source = Source(srcWidth, srcHeight);
        AssertRejected($"{srcWidth}x{srcHeight}.ScaleNearest({factor})", () => source.ScaleNearest(factor));
    }

    // ---- ScaleNearest: valid factors ------------------------------------------------------

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(4, 4, 1)]
    [InlineData(2, 1, 2)]
    [InlineData(1, 2, 3)]
    [InlineData(3, 2, 2)]
    [InlineData(2, 3, 3)]
    [InlineData(3, 2, 3)]
    public void ScaleNearest_WholeFactor_RepeatsEachPixelInAnFxFBlock(int srcWidth, int srcHeight, int factor)
    {
        var source = Source(srcWidth, srcHeight);
        var snapshot = (byte[])source.Pixels.Clone();

        var scaled = source.ScaleNearest(factor);

        var w = srcWidth * factor;
        var h = srcHeight * factor;
        Assert.Equal(w, scaled.Width);
        Assert.Equal(h, scaled.Height);
        var expected = new byte[w * h * 4];
        for (var j = 0; j < h; j++)
        {
            for (var i = 0; i < w; i++)
            {
                Pixel(i / factor, j / factor).CopyTo(expected, (j * w + i) * 4);
            }
        }
        AssertBytes(expected, scaled.Pixels, $"{srcWidth}x{srcHeight}.ScaleNearest({factor})");
        AssertBytes(snapshot, source.Pixels, "source changed by ScaleNearest");
    }

    /// <summary>The same expectation written out by hand, so the formula above is not the only
    /// oracle.</summary>
    [Fact]
    public void ScaleNearest_TwoByOneByTwo_IsLiteralBlockCopy()
    {
        var scaled = Source(2, 1).ScaleNearest(2);

        Assert.Equal(4, scaled.Width);
        Assert.Equal(2, scaled.Height);
        byte[][] row = [Pixel(0, 0), Pixel(0, 0), Pixel(1, 0), Pixel(1, 0)];
        var expected = row.Concat(row).SelectMany(p => p).ToArray();
        AssertBytes(expected, scaled.Pixels, "2x1.ScaleNearest(2)");
    }

    // ---- Helpers ---------------------------------------------------------------------------

    /// <summary>Distinct bytes for every pixel of any source up to 8x8 (the limit
    /// <see cref="Source"/> enforces), so a pixel taken from the wrong place cannot match by
    /// accident.</summary>
    private static byte[] Pixel(int x, int y) =>
        [(byte)(1 + x + 16 * y), (byte)(0x40 + x), (byte)(0x80 + y), (byte)(0xF0 - x - 8 * y)];

    private static RgbaImage Source(int width, int height)
    {
        Assert.InRange(width, 1, 8);
        Assert.InRange(height, 1, 8);
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                Pixel(x, y).CopyTo(pixels, (y * width + x) * 4);
            }
        }
        return new RgbaImage(width, height, pixels);
    }

    private static void AssertBytes(byte[] expected, byte[] actual, string label)
    {
        Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan()),
            $"{label}: expected [{string.Join(",", expected)}], got [{string.Join(",", actual)}]");
    }

    private static void AssertRejected(string label, Func<RgbaImage> act)
    {
        RgbaImage? accepted = null;

        var ex = Record.Exception(() => accepted = act());

        Assert.True(ex is not null,
            $"{label}: returned a {accepted?.Width}x{accepted?.Height} image " +
            $"[{string.Join(",", accepted?.Pixels ?? Array.Empty<byte>())}] instead of throwing");
        Assert.True(ex is ArgumentException,
            $"{label}: threw {ex!.GetType().Name} instead of an ArgumentException: {ex.Message}");
    }
}
