namespace TextureStudio.Core.Imaging;

/// <summary>A plain RGBA8888 bitmap. All Core image logic operates on these; the UI layer
/// converts to and from PNG via browser canvas interop.</summary>
public sealed class RgbaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    /// <summary>Creates a <paramref name="width"/> x <paramref name="height"/> image. When
    /// <paramref name="pixels"/> is supplied it is kept as-is (not copied) and must hold exactly
    /// width * height * 4 bytes; otherwise a zeroed buffer of that size is allocated.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative, or the byte count is
    /// larger than a single byte array can hold.</exception>
    /// <exception cref="ArgumentException"><paramref name="pixels"/> has the wrong length.</exception>
    public RgbaImage(int width, int height, byte[]? pixels = null)
    {
        var byteCount = ByteCount(width, height);
        if (pixels is not null && pixels.Length != byteCount)
        {
            throw new ArgumentException(
                $"Pixel buffer is {pixels.Length} bytes, but {width}x{height} RGBA needs {byteCount}.",
                nameof(pixels));
        }
        Width = width;
        Height = height;
        Pixels = pixels ?? new byte[byteCount];
    }

    /// <summary>width * height * 4, validated so that it, and therefore every in-bounds
    /// <see cref="Offset"/>, fits in int without wrapping.</summary>
    private static int ByteCount(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        // Both sides are at most int.MaxValue, so their product (< 2^62) cannot overflow long;
        // comparing pixels against the byte limit / 4 avoids ever multiplying that product by 4.
        var area = (long)width * height;
        if (area > Array.MaxLength / 4)
        {
            throw new ArgumentOutOfRangeException(nameof(width),
                $"{width}x{height} RGBA needs {area} * 4 bytes, more than one byte array can hold ({Array.MaxLength}).");
        }
        return (int)area * 4;
    }

    public int Offset(int x, int y) => (y * Width + x) * 4;

    public void Fill(byte r, byte g, byte b, byte a = 255)
    {
        for (var i = 0; i < Pixels.Length; i += 4)
        {
            Pixels[i] = r; Pixels[i + 1] = g; Pixels[i + 2] = b; Pixels[i + 3] = a;
        }
    }

    /// <summary>Copies <paramref name="src"/> so its origin lands at (dx, dy), clipped on every
    /// side. Destination pixel (x, y) takes source pixel (x - dx, y - dy) verbatim (all four
    /// channels, no blending) when that lies inside the source; every other pixel is unchanged.</summary>
    public void Paste(RgbaImage src, int dx, int dy)
    {
        // Visible destination rectangle [x0, x1) x [y0, y1). Computed in long so offsets near
        // int.MinValue / int.MaxValue cannot overflow; a fully offscreen paste exits here
        // without iterating.
        var x0 = Math.Max(0L, dx);
        var x1 = Math.Min(Width, (long)dx + src.Width);
        var y0 = Math.Max(0L, dy);
        var y1 = Math.Min(Height, (long)dy + src.Height);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        // All values below are inside one image or the other, so they fit in int.
        var count = (int)(x1 - x0) * 4;
        var sx = (int)(x0 - dx);
        var sy0 = (int)(y0 - dy);
        var rows = (int)(y1 - y0);
        for (var row = 0; row < rows; row++)
        {
            var srcRow = ((sy0 + row) * src.Width + sx) * 4;
            var dstRow = (((int)y0 + row) * Width + (int)x0) * 4;
            Array.Copy(src.Pixels, srcRow, Pixels, dstRow, count);
        }
    }

    /// <summary>Copies the <paramref name="w"/> x <paramref name="h"/> rectangle whose top-left is
    /// (x, y) into a new image; result pixel (i, j) is source pixel (x + i, y + j). The source is
    /// not modified.</summary>
    /// <remarks>The rectangle must lie wholly inside the source: x + w &lt;= Width and
    /// y + h &lt;= Height. Zero-area rectangles are allowed anywhere within those closed bounds
    /// (e.g. x == Width with w == 0) and return an empty image without copying.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">An origin or extent is negative, or the
    /// rectangle extends past the source.</exception>
    public RgbaImage Crop(int x, int y, int w, int h)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfNegative(w);
        ArgumentOutOfRangeException.ThrowIfNegative(h);
        // Width - w and Height - h are differences of non-negative ints, so they cannot overflow.
        if (w > Width || x > Width - w || h > Height || y > Height - h)
        {
            throw new ArgumentOutOfRangeException(nameof(x),
                $"Crop ({x}, {y}, {w}x{h}) extends past the {Width}x{Height} source.");
        }

        // Contained in the source, so w x h passes the constructor and every offset below lies
        // inside one of the two buffers (hence fits in int).
        var result = new RgbaImage(w, h);
        if (w == 0 || h == 0)
        {
            return result;
        }
        var count = w * 4;
        for (var row = 0; row < h; row++)
        {
            Array.Copy(Pixels, Offset(x, y + row), result.Pixels, row * count, count);
        }
        return result;
    }

    /// <summary>Enlarges by a whole <paramref name="factor"/>, repeating each source pixel in a
    /// factor x factor block; result pixel (i, j) is source pixel (i / factor, j / factor). The
    /// source is not modified.</summary>
    /// <remarks>Factor 0 is accepted and returns a 0x0 image (PackComposer.Fit can reach it for
    /// a 0x0 target); this method takes no position on whether that should remain valid.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factor"/> is negative, or the
    /// scaled size (a side, or its RGBA byte count) is not representable.</exception>
    public RgbaImage ScaleNearest(int factor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(factor);
        // Sides are computed in long (each product < 2^62) and checked before narrowing; the
        // constructor then enforces the byte-count limit on the area.
        var width = (long)Width * factor;
        var height = (long)Height * factor;
        if (width > int.MaxValue || height > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(factor),
                $"{Width}x{Height} scaled by {factor} is {width}x{height}, larger than int can hold.");
        }
        var result = new RgbaImage((int)width, (int)height);
        if (width == 0 || height == 0)
        {
            // Covers factor 0 and empty sources; skips iterating a tall zero-width target.
            return result;
        }
        for (var y = 0; y < result.Height; y++)
        {
            var sy = y / factor;
            for (var x = 0; x < result.Width; x++)
            {
                var so = Offset(x / factor, sy);
                var d = result.Offset(x, y);
                result.Pixels[d] = Pixels[so];
                result.Pixels[d + 1] = Pixels[so + 1];
                result.Pixels[d + 2] = Pixels[so + 2];
                result.Pixels[d + 3] = Pixels[so + 3];
            }
        }
        return result;
    }

    /// <summary>Resample to an arbitrary size: box-average when shrinking, bilinear when growing.
    /// Good enough for tile art; swap for a fancier kernel later if edges look soft.</summary>
    /// <remarks>Alpha is the plain weighted average of the source alphas, truncated. RGB is
    /// weighted by alpha as well, sum(w * a * c) / sum(w * a), so a transparent pixel's colour
    /// (such as the matte a key leaves behind) never tints visible output. Where every
    /// contributing pixel is fully transparent, RGB falls back to the plain weighted average.</remarks>
    public RgbaImage Resample(int newWidth, int newHeight)
    {
        if (newWidth == Width && newHeight == Height)
        {
            return this;
        }
        var result = new RgbaImage(newWidth, newHeight);
        var xRatio = (double)Width / newWidth;
        var yRatio = (double)Height / newHeight;
        var shrinking = xRatio > 1.0 || yRatio > 1.0;
        for (var y = 0; y < newHeight; y++)
        {
            for (var x = 0; x < newWidth; x++)
            {
                var d = result.Offset(x, y);
                if (shrinking)
                {
                    BoxSample(x * xRatio, y * yRatio, (x + 1) * xRatio, (y + 1) * yRatio, result.Pixels, d);
                }
                else
                {
                    BilinearSample((x + 0.5) * xRatio - 0.5, (y + 0.5) * yRatio - 0.5, result.Pixels, d);
                }
            }
        }
        return result;
    }

    private void BoxSample(double x0, double y0, double x1, double y1, byte[] dst, int d)
    {
        var ix0 = Math.Clamp((int)x0, 0, Width - 1);
        var iy0 = Math.Clamp((int)y0, 0, Height - 1);
        var ix1 = Math.Clamp((int)Math.Ceiling(x1), 1, Width);
        var iy1 = Math.Clamp((int)Math.Ceiling(y1), 1, Height);
        // Scalar accumulators — this runs per OUTPUT pixel, so no allocations allowed here.
        // Integer sums are exact. They are long because a window can span the whole image
        // (up to Array.MaxLength / 4 pixels): 255 * 255 per pixel overflows int but stays far
        // below 2^53, so each sum still converts to double without rounding.
        long sr = 0, sg = 0, sb = 0, sa = 0; // plain sums
        long pr = 0, pg = 0, pb = 0;         // alpha-weighted (premultiplied) sums
        var n = 0;
        for (var y = iy0; y < iy1; y++)
        {
            var o = (y * Width + ix0) * 4;
            for (var x = ix0; x < ix1; x++, o += 4)
            {
                var a = Pixels[o + 3];
                sr += Pixels[o]; sg += Pixels[o + 1]; sb += Pixels[o + 2]; sa += a;
                pr += a * Pixels[o]; pg += a * Pixels[o + 1]; pb += a * Pixels[o + 2];
                n++;
            }
        }
        if (n == 0)
        {
            n = 1;
        }
        if (sa == 0)
        {
            // Nothing visible in the window: keep the plain average.
            dst[d] = Channel((double)sr / n);
            dst[d + 1] = Channel((double)sg / n);
            dst[d + 2] = Channel((double)sb / n);
        }
        else
        {
            // Numerator and denominator are exact, so this is one correctly rounded division.
            // With uniform alpha a it is (a * S) / (a * n), whose true value equals S / n, so it
            // rounds to the same double as the plain average: opaque art keeps its bytes.
            dst[d] = Channel((double)pr / sa);
            dst[d + 1] = Channel((double)pg / sa);
            dst[d + 2] = Channel((double)pb / sa);
        }
        dst[d + 3] = Channel((double)sa / n);
    }

    private void BilinearSample(double sx, double sy, byte[] dst, int d)
    {
        var x0 = Math.Clamp((int)Math.Floor(sx), 0, Width - 1);
        var y0 = Math.Clamp((int)Math.Floor(sy), 0, Height - 1);
        var x1 = Math.Min(x0 + 1, Width - 1);
        var y1 = Math.Min(y0 + 1, Height - 1);
        var fx = Math.Clamp(sx - x0, 0, 1);
        var fy = Math.Clamp(sy - y0, 0, 1);
        var o00 = Offset(x0, y0);
        var o10 = Offset(x1, y0);
        var o01 = Offset(x0, y1);
        var o11 = Offset(x1, y1);
        int a00 = Pixels[o00 + 3], a10 = Pixels[o10 + 3], a01 = Pixels[o01 + 3], a11 = Pixels[o11 + 3];

        // sum(w * a): the output alpha exactly as before, and the RGB denominator.
        var alpha = Lerp(a00, a10, a01, a11, fx, fy);
        dst[d + 3] = Channel(alpha);

        // Alpha weighting cancels when every pixel with non-zero weight has the same alpha, but
        // the weighted quotient can land an ULP off the plain lerp and truncate differently. So
        // that case keeps the plain lerp, which also keeps opaque art byte-identical. Column x1
        // has weight only when fx > 0, row y1 only when fy > 0.
        var uniform = (fx == 0 || a10 == a00) &&
                      (fy == 0 || a01 == a00) &&
                      (fx == 0 || fy == 0 || a11 == a00);
        var plain = uniform || alpha == 0;
        for (var c = 0; c < 3; c++)
        {
            int c00 = Pixels[o00 + c], c10 = Pixels[o10 + c], c01 = Pixels[o01 + c], c11 = Pixels[o11 + c];
            dst[d + c] = Channel(plain
                ? Lerp(c00, c10, c01, c11, fx, fy)
                : Lerp(a00 * c00, a10 * c10, a01 * c01, a11 * c11, fx, fy) / alpha);
        }
    }

    /// <summary>The bilinear blend, in the exact operation order Resample has always used, so
    /// unchanged inputs give unchanged doubles.</summary>
    private static double Lerp(double v00, double v10, double v01, double v11, double fx, double fy)
    {
        var top = v00 * (1 - fx) + v10 * fx;
        var bottom = v01 * (1 - fx) + v11 * fx;
        return top * (1 - fy) + bottom * fy;
    }

    /// <summary>Clamps to 0..255 and truncates, as every sampler here always has.</summary>
    private static byte Channel(double value) => (byte)Math.Clamp(value, 0, 255);
}
