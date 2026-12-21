namespace TextureStudio.Core.Imaging;

/// <summary>Uniform transform for a keyed cell image: scale about the top-left, translate
/// by cell-fraction offsets, then rotate about the placed rect's center (CSS rotate
/// semantics, positive = clockwise degrees). Identity = (1, 0, 0, 0).</summary>
public readonly record struct SpritePlacement(
    double Scale, double OffsetX, double OffsetY, double Rotation = 0)
{
    public static readonly SpritePlacement Identity = new(1, 0, 0);

    public bool IsIdentity =>
        Math.Abs(Scale - 1) < 1e-9 && Math.Abs(OffsetX) < 1e-9 && Math.Abs(OffsetY) < 1e-9 &&
        Math.Abs(Rotation) < 1e-9;
}

/// <summary>Restores a redrawn sprite's in-world footprint: models love enlarging small
/// pickups to fill their cell, but billboard scale is fixed by the engine — so the keyed
/// redraw is re-fitted into the ORIGINAL art's fractional bounding box (aspect preserved,
/// anchored bottom-center for floor contact).</summary>
public static class SpriteFootprint
{
    /// <summary>Bounding box of pixels with alpha above the threshold; null when empty.</summary>
    public static (int X, int Y, int W, int H)? OpaqueBounds(RgbaImage img, byte alphaThreshold = 32)
    {
        int minX = img.Width, minY = img.Height, maxX = -1, maxY = -1;
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (img.Pixels[img.Offset(x, y) + 3] > alphaThreshold)
                {
                    minX = Math.Min(minX, x);
                    minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x);
                    maxY = Math.Max(maxY, y);
                }
            }
        }
        return maxX < 0 ? null : (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>Bounds computed from rows/columns holding at least <paramref name="minCount"/>
    /// solidly-opaque pixels — immune to stray keying specks that would otherwise inflate the
    /// measured box to the whole tile.</summary>
    public static (int X, int Y, int W, int H)? SignificantBounds(
        RgbaImage img, byte alphaThreshold = 128, int minCount = 2)
    {
        var rowCounts = new int[img.Height];
        var colCounts = new int[img.Width];
        for (var y = 0; y < img.Height; y++)
        {
            for (var x = 0; x < img.Width; x++)
            {
                if (img.Pixels[img.Offset(x, y) + 3] > alphaThreshold)
                {
                    rowCounts[y]++;
                    colCounts[x]++;
                }
            }
        }
        int minX = -1, maxX = -1, minY = -1, maxY = -1;
        for (var y = 0; y < img.Height; y++)
        {
            if (rowCounts[y] >= minCount)
            {
                if (minY < 0)
                {
                    minY = y;
                }
                maxY = y;
            }
        }
        for (var x = 0; x < img.Width; x++)
        {
            if (colCounts[x] >= minCount)
            {
                if (minX < 0)
                {
                    minX = x;
                }
                maxX = x;
            }
        }
        return maxX < 0 || maxY < 0 ? null : (minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    /// <summary>The same refit expressed as a transform on the whole cell image (uniform
    /// scale about the top-left, then translate by cell-fraction offsets), so a placement
    /// UI can preview and hand-tune it before baking. Identity when Normalize would pass
    /// the image through untouched.</summary>
    public static SpritePlacement ComputePlacement(RgbaImage redraw, RgbaImage original)
    {
        var originalBox = OpaqueBounds(original);
        var redrawBox = SignificantBounds(redraw) ?? OpaqueBounds(redraw);
        if (originalBox is not { } ob || redrawBox is not { } rb)
        {
            return SpritePlacement.Identity;
        }
        var originalFraction = Math.Max(
            ob.W / (double)original.Width, ob.H / (double)original.Height);
        if (originalFraction > 0.85)
        {
            return SpritePlacement.Identity;
        }
        var targetX = ob.X * (double)redraw.Width / original.Width;
        var targetY = ob.Y * (double)redraw.Height / original.Height;
        var targetW = Math.Max(1.0, ob.W * (double)redraw.Width / original.Width);
        var targetH = Math.Max(1.0, ob.H * (double)redraw.Height / original.Height);
        var fit = Math.Min(targetW / rb.W, targetH / rb.H);
        var x = targetX + (targetW - rb.W * fit) / 2;   // centered horizontally in the box
        var y = targetY + (targetH - rb.H * fit);       // resting on the box floor
        return new SpritePlacement(fit,
            (x - rb.X * fit) / redraw.Width,
            (y - rb.Y * fit) / redraw.Height);
    }

    /// <summary>Transform that aspect-fits the image's significant art into an explicit
    /// target box (same pixel space), anchored bottom-center — used to align a new take
    /// with the bounds of an already-approved redraw. Identity when either box is empty.</summary>
    public static SpritePlacement PlacementIntoBox(
        RgbaImage redraw, (int X, int Y, int W, int H) targetBox)
    {
        var redrawBox = SignificantBounds(redraw) ?? OpaqueBounds(redraw);
        if (redrawBox is not { } rb || targetBox.W < 1 || targetBox.H < 1)
        {
            return SpritePlacement.Identity;
        }
        var fit = Math.Min(targetBox.W / (double)rb.W, targetBox.H / (double)rb.H);
        var x = targetBox.X + (targetBox.W - rb.W * fit) / 2;
        var y = targetBox.Y + (targetBox.H - rb.H * fit);
        return new SpritePlacement(fit,
            (x - rb.X * fit) / redraw.Width,
            (y - rb.Y * fit) / redraw.Height);
    }

    /// <summary>Bakes a placement: the image is uniformly resampled and drawn (clipped) onto
    /// a transparent canvas of the original size at the placement's offsets; a non-zero
    /// rotation spins the placed rect about its own center (matching the CSS preview).</summary>
    public static RgbaImage ApplyPlacement(RgbaImage redraw, SpritePlacement placement)
    {
        if (placement.IsIdentity)
        {
            return redraw;
        }
        var w = redraw.Width;
        var h = redraw.Height;
        if (Math.Abs(placement.Rotation) < 1e-9)
        {
            var scaledW = Math.Max(1, (int)Math.Round(w * placement.Scale));
            var scaledH = Math.Max(1, (int)Math.Round(h * placement.Scale));
            var scaled = redraw.Resample(scaledW, scaledH);
            var canvas = new RgbaImage(w, h); // fully transparent
            var dx = (int)Math.Round(placement.OffsetX * w);
            var dy = (int)Math.Round(placement.OffsetY * h);
            for (var sy = 0; sy < scaledH; sy++)
            {
                var ty = dy + sy;
                if (ty < 0 || ty >= h)
                {
                    continue;
                }
                var sx0 = Math.Max(0, -dx);
                var count = Math.Min(scaledW, w - dx) - sx0;
                if (count > 0)
                {
                    Array.Copy(scaled.Pixels, (sy * scaledW + sx0) * 4,
                        canvas.Pixels, (ty * w + dx + sx0) * 4, count * 4);
                }
            }
            return canvas;
        }
        // Rotated path: inverse-map every destination pixel through rotate-about-placed-
        // center then unscale/untranslate, sampling the source bilinearly. Taps outside the
        // source read as transparent black (0, 0, 0, 0).
        //
        // Alpha is the plain bilinear blend sum(w * a), clamped and truncated, exactly as it
        // has always been. RGB is weighted by alpha, sum(w * a * c) / sum(w * a), so neither
        // the matte colour a key leaves under alpha 0 nor the transparent black outside the
        // source tints or darkens visible output. Where every tap with non-zero weight has the
        // same alpha the weighting cancels, but the quotient can land an ULP off the plain blend
        // and truncate differently, so that case (which covers opaque interiors) keeps the plain
        // blend and its legacy bytes. A zero-coverage blend has no visible colour to weight, so
        // it keeps the plain blend too (and avoids dividing by zero).
        static int TapOffset(RgbaImage img, int sx, int sy) =>
            sx < 0 || sy < 0 || sx >= img.Width || sy >= img.Height ? -1 : img.Offset(sx, sy);
        static int Tap(byte[] pixels, int offset, int channel) =>
            offset < 0 ? 0 : pixels[offset + channel];
        // The bilinear blend in the exact operation order this sampler has always used, so
        // unchanged inputs give unchanged doubles.
        static double Bilerp(double v00, double v10, double v01, double v11, double fx, double fy)
        {
            var top = v00 * (1 - fx) + v10 * fx;
            var bottom = v01 * (1 - fx) + v11 * fx;
            return top * (1 - fy) + bottom * fy;
        }
        var result = new RgbaImage(w, h);
        var x0 = placement.OffsetX * w;
        var y0 = placement.OffsetY * h;
        var cx = x0 + w * placement.Scale / 2;
        var cy = y0 + h * placement.Scale / 2;
        var (cos, sin) = InverseRotation(placement.Rotation);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var relX = x + 0.5 - cx;
                var relY = y + 0.5 - cy;
                var ux = cx + relX * cos - relY * sin;
                var uy = cy + relX * sin + relY * cos;
                var srcX = (ux - x0) / placement.Scale - 0.5;
                var srcY = (uy - y0) / placement.Scale - 0.5;
                if (srcX < -0.5 || srcY < -0.5 || srcX > w - 0.5 || srcY > h - 0.5)
                {
                    continue;
                }
                var ix = (int)Math.Floor(srcX);
                var iy = (int)Math.Floor(srcY);
                var fx = srcX - ix;
                var fy = srcY - iy;
                var d = result.Offset(x, y);
                var px = redraw.Pixels;
                var o00 = TapOffset(redraw, ix, iy);
                var o10 = TapOffset(redraw, ix + 1, iy);
                var o01 = TapOffset(redraw, ix, iy + 1);
                var o11 = TapOffset(redraw, ix + 1, iy + 1);
                int a00 = Tap(px, o00, 3), a10 = Tap(px, o10, 3), a01 = Tap(px, o01, 3), a11 = Tap(px, o11, 3);

                // sum(w * a): the output alpha exactly as before, and the RGB denominator.
                var alpha = Bilerp(a00, a10, a01, a11, fx, fy);
                result.Pixels[d + 3] = (byte)Math.Clamp(alpha, 0, 255);

                // A tap has weight only when both of its blend factors are non-zero: column ix
                // needs 1 - fx != 0, column ix + 1 needs fx != 0, and likewise for rows. At
                // least one column and one row always qualify, so aRef is a real tap.
                var col0 = 1 - fx != 0;
                var col1 = fx != 0;
                var row0 = 1 - fy != 0;
                var row1 = fy != 0;
                var aRef = col0 && row0 ? a00 : col1 && row0 ? a10 : col0 ? a01 : a11;
                var uniform = (!(col0 && row0) || a00 == aRef) &&
                              (!(col1 && row0) || a10 == aRef) &&
                              (!(col0 && row1) || a01 == aRef) &&
                              (!(col1 && row1) || a11 == aRef);
                var plain = uniform || alpha == 0;
                for (var c = 0; c < 3; c++)
                {
                    int c00 = Tap(px, o00, c), c10 = Tap(px, o10, c), c01 = Tap(px, o01, c), c11 = Tap(px, o11, c);
                    var value = plain
                        ? Bilerp(c00, c10, c01, c11, fx, fy)
                        : Bilerp(a00 * c00, a10 * c10, a01 * c01, a11 * c11, fx, fy) / alpha;
                    result.Pixels[d + c] = (byte)Math.Clamp(value, 0, 255);
                }
            }
        }
        return result;
    }

    /// <summary>cos and sin of −<paramref name="degrees"/>, the inverse map's coefficients.
    /// A whole multiple of 90° (either sign, any number of turns) gets exact 0/±1:
    /// Math.Cos/Math.Sin leave ~1e−16 there (cos(−π/2) = 6.1e−17), which moved lattice
    /// samples a few ulps off the source centre — the truncating byte cast then read 255 as
    /// 254, even for a 360° no-op — and decided half-pixel edge inclusion asymmetrically.
    /// Only the coefficients change: the turn still runs through the bilinear path with the
    /// same centre, edge test and alpha handling. Fractional offsets and scale ≠ 1 go through
    /// the same formulas and the same straight-alpha policy, but at quarter turns their output
    /// bytes can still change, because the trig residue is gone: sampled values can differ
    /// and so can which edge pixels the closed edge test includes. No bound (such as one
    /// unit per channel) is promised. Every other angle is computed exactly as it always
    /// was.</summary>
    private static (double Cos, double Sin) InverseRotation(double degrees)
    {
        if (double.IsFinite(degrees) && degrees % 90 == 0)
        {
            // % is exact on doubles, so this is an integer in −3..3 with no rounding.
            var quarter = ((int)(degrees % 360 / 90) % 4 + 4) % 4;
            return quarter switch
            {
                0 => (1.0, 0.0),
                1 => (0.0, -1.0),
                2 => (-1.0, 0.0),
                _ => (0.0, 1.0),
            };
        }
        var rad = degrees * Math.PI / 180.0;
        return (Math.Cos(-rad), Math.Sin(-rad));
    }

    /// <summary>When the original art occupies well under the full tile (small objects), the
    /// redraw's opaque art is cropped, aspect-fit into the original's fractional box, and
    /// anchored bottom-center within it. Large art (actors) passes through untouched.</summary>
    public static RgbaImage Normalize(RgbaImage redraw, RgbaImage original)
    {
        var originalBox = OpaqueBounds(original);
        var redrawBox = SignificantBounds(redraw) ?? OpaqueBounds(redraw);
        if (originalBox is not { } ob || redrawBox is not { } rb)
        {
            return redraw;
        }
        var originalFraction = Math.Max(
            ob.W / (double)original.Width, ob.H / (double)original.Height);
        if (originalFraction > 0.85)
        {
            return redraw; // near-full-tile art: leave the model's framing alone
        }
        // Original box mapped into redraw pixel space.
        var targetX = (int)Math.Round(ob.X * (double)redraw.Width / original.Width);
        var targetY = (int)Math.Round(ob.Y * (double)redraw.Height / original.Height);
        var targetW = Math.Max(1, (int)Math.Round(ob.W * (double)redraw.Width / original.Width));
        var targetH = Math.Max(1, (int)Math.Round(ob.H * (double)redraw.Height / original.Height));

        var crop = redraw.Crop(rb.X, rb.Y, rb.W, rb.H);
        var fit = Math.Min(targetW / (double)rb.W, targetH / (double)rb.H);
        var newW = Math.Max(1, (int)Math.Round(rb.W * fit));
        var newH = Math.Max(1, (int)Math.Round(rb.H * fit));
        var scaled = crop.Resample(newW, newH);

        var canvas = new RgbaImage(redraw.Width, redraw.Height); // fully transparent
        var x = targetX + (targetW - newW) / 2;      // centered horizontally in the box
        var y = targetY + (targetH - newH);          // resting on the box floor
        canvas.Paste(scaled, Math.Max(0, x), Math.Max(0, y));
        return canvas;
    }
}
