using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Integer-extreme offsets and zero-area images for <see cref="RgbaImage.Paste"/>.
///
/// Complements (does not repeat) the small-offset matrix in RgbaImageClippingTests. Every
/// case is checked against an independent coordinate oracle computed in <c>long</c> (so the
/// oracle itself cannot overflow): destination pixel (x, y) must equal source pixel
/// (x - dx, y - dy), all four channels verbatim, when that lies inside the source, and must be
/// byte-identical to its original value otherwise. The source buffer must be unchanged. Each
/// case also carries a hand-counted number of copied pixels, so a vacuous oracle (one that
/// never expects a copy) cannot pass the edge-adjacent cases.
///
/// Only tiny buffers are allocated. Zero-area images with an extreme other side
/// (e.g. int.MaxValue x 0) have empty pixel buffers. Self-paste / aliased buffers are
/// deliberately not covered: there is no documented overlap contract.</summary>
public class RgbaImageOffsetBoundaryTests
{
    private const int Min = int.MinValue;
    private const int Max = int.MaxValue;

    [Theory]
    // ---- Integer extremes: always disjoint from a 4x3 destination ----------------------
    [InlineData(4, 3, 2, 2, Min, 0, 0)]
    [InlineData(4, 3, 2, 2, Max, 0, 0)]
    [InlineData(4, 3, 2, 2, 0, Min, 0)]
    [InlineData(4, 3, 2, 2, 0, Max, 0)]
    [InlineData(4, 3, 2, 2, Min, Min, 0)]
    [InlineData(4, 3, 2, 2, Max, Max, 0)]
    [InlineData(4, 3, 2, 2, Min, Max, 0)]
    [InlineData(4, 3, 2, 2, Max, Min, 0)]
    [InlineData(4, 3, 2, 2, Min + 1, 1, 0)]
    [InlineData(4, 3, 2, 2, Max - 1, 1, 0)]
    [InlineData(4, 3, 2, 2, 1, Min + 1, 0)]
    [InlineData(4, 3, 2, 2, 1, Max - 1, 0)]
    // dx + srcW / dy + srcH exceed int.MaxValue by one: an int sum would wrap negative.
    [InlineData(4, 3, 3, 3, Max - 2, 0, 0)]
    [InlineData(4, 3, 3, 3, 0, Max - 2, 0)]
    // Extreme on one axis while the other axis is fully inside the destination.
    [InlineData(4, 3, 2, 2, Min, 1, 0)]
    [InlineData(4, 3, 2, 2, 2, Max, 0)]
    // Source larger than the destination with an extreme offset is still disjoint.
    [InlineData(4, 3, 6, 5, Min, -1, 0)]
    [InlineData(4, 3, 6, 5, -1, Max, 0)]
    // ---- Ordinary edge-adjacent offsets, copied-pixel counts worked out by hand -------
    [InlineData(4, 3, 2, 2, -2, 0, 0)]  // touching the left edge
    [InlineData(4, 3, 2, 2, -1, 0, 2)]  // one column visible on the left
    [InlineData(4, 3, 2, 2, 3, 1, 2)]   // one column visible on the right
    [InlineData(4, 3, 2, 2, 4, 1, 0)]   // touching the right edge
    [InlineData(4, 3, 2, 2, 1, -2, 0)]  // touching the top edge
    [InlineData(4, 3, 2, 2, 1, -1, 2)]  // one row visible at the top
    [InlineData(4, 3, 2, 2, 1, 2, 2)]   // one row visible at the bottom
    [InlineData(4, 3, 2, 2, 1, 3, 0)]   // touching the bottom edge
    [InlineData(4, 3, 2, 2, -1, -1, 1)] // top-left corner pixel only
    [InlineData(4, 3, 2, 2, 3, 2, 1)]   // bottom-right corner pixel only
    [InlineData(4, 3, 2, 2, 0, 0, 4)]   // flush top-left
    [InlineData(4, 3, 2, 2, 2, 1, 4)]   // flush bottom-right
    [InlineData(4, 3, 6, 5, -1, -1, 12)] // source covers the destination
    [InlineData(4, 3, 6, 5, -3, -2, 9)]  // source's bottom-right 3x3 lands at the origin
    // ---- Zero-area images ------------------------------------------------------------
    [InlineData(0, 0, 2, 2, 0, 0, 0)]
    [InlineData(0, 3, 2, 2, 0, 0, 0)]
    [InlineData(4, 0, 2, 2, 0, 0, 0)]
    [InlineData(4, 3, 0, 0, 1, 1, 0)]
    [InlineData(4, 3, 0, 2, 1, 1, 0)]
    [InlineData(4, 3, 2, 0, 1, 1, 0)]
    [InlineData(4, 3, 0, 2, -1, -1, 0)]
    [InlineData(4, 3, 2, 0, Min, Max, 0)]
    // Zero area with an extreme other side: the buffer is empty, so nothing may be read.
    [InlineData(4, 3, Max, 0, 0, 0, 0)]
    [InlineData(4, 3, Max, 0, -5, 1, 0)]
    [InlineData(4, 3, Max, 0, Min, 0, 0)]
    [InlineData(4, 3, Max, 0, Min + 1, 0, 0)] // dx + srcW == 0 exactly
    [InlineData(4, 3, 0, Max, 1, -5, 0)]
    [InlineData(4, 3, 0, Max, 0, Min + 1, 0)]
    [InlineData(Max, 0, 2, 2, 0, 0, 0)]
    [InlineData(Max, 0, 2, 2, Max - 1, Min, 0)]
    [InlineData(0, Max, 2, 2, 0, 0, 0)]
    [InlineData(0, Max, 2, 2, Min, Max - 1, 0)]
    public void Paste_MatchesLongCoordinateOracle(
        int destW, int destH, int srcW, int srcH, int dx, int dy, int expectedCopied)
    {
        var label = $"dest {destW}x{destH}, src {srcW}x{srcH}, at ({dx},{dy})";
        var dest = Patterned(destW, destH, PatternDest);
        var src = Patterned(srcW, srcH, PatternSource);
        var destBefore = (byte[])dest.Pixels.Clone();
        var srcBefore = (byte[])src.Pixels.Clone();

        var ex = Record.Exception(() => dest.Paste(src, dx, dy));

        Assert.True(ex is null, $"{label}: threw {ex?.GetType().Name}: {ex?.Message}");
        Assert.True(srcBefore.SequenceEqual(src.Pixels), $"{label}: source pixels were modified");
        Assert.Equal(destW, dest.Width);
        Assert.Equal(destH, dest.Height);
        Assert.Equal(destBefore.Length, dest.Pixels.Length);

        var expected = (byte[])destBefore.Clone();
        var copied = 0;
        if (!IsEmpty(destW, destH))
        {
            for (long y = 0; y < destH; y++)
            {
                for (long x = 0; x < destW; x++)
                {
                    var sx = x - dx;
                    var sy = y - dy;
                    if (sx < 0 || sx >= srcW || sy < 0 || sy >= srcH)
                    {
                        continue;
                    }
                    copied++;
                    Array.Copy(srcBefore, (sy * srcW + sx) * 4, expected, (y * destW + x) * 4, 4);
                }
            }
        }

        Assert.True(expectedCopied == copied,
            $"{label}: oracle expects {copied} copied pixels, hand count is {expectedCopied}");
        if (expectedCopied == 0)
        {
            Assert.True(destBefore.SequenceEqual(dest.Pixels),
                $"{label}: disjoint paste changed the destination: {FirstDiff(destW, destBefore, dest.Pixels)}");
        }
        Assert.True(expected.SequenceEqual(dest.Pixels),
            $"{label}: {FirstDiff(destW, expected, dest.Pixels)}");
    }

    /// <summary>Regression for a defect outside Paste's own arithmetic, found during the red
    /// phase. The pre-fix constructor computed <c>width * height * 4</c> in unchecked int, so
    /// 65536 x 16385 (4,295,229,440 bytes = 2^32 + 262,144) was accepted with a 262,144-byte
    /// buffer. Paste's "values fit in int" premise then failed, and row 16384's offset
    /// ((16384 * 65536 + 0) * 4 = 2^32) wrapped to 0, overwriting pixel (0, 0).
    ///
    /// Either rejecting the size or refusing/no-op'ing the paste is acceptable; silently
    /// writing a remote row onto row 0 is not. The fixed constructor rejects the size
    /// (ArgumentOutOfRangeException), so the early-return path is the one now expected. The
    /// Paste branch stays as a guard in case the size check is ever relaxed. RgbaImageConstructorBoundaryTests
    /// pins the rejection itself. A supplied 256 KiB buffer keeps allocation bounded whichever
    /// path runs.</summary>
    [Fact]
    public void Paste_IntoImageWhoseByteCountOverflows_DoesNotWrapRemoteRowOntoRowZero()
    {
        RgbaImage dest;
        try
        {
            dest = new RgbaImage(65536, 16385, new byte[262144]);
        }
        catch (ArgumentException)
        {
            return; // rejecting the size is a correct outcome
        }
        byte[] sentinel = [0x01, 0x02, 0x03, 0x04];
        sentinel.CopyTo(dest.Pixels, 0);
        var src = new RgbaImage(1, 1, [0x99, 0x88, 0x77, 0x66]);

        var ex = Record.Exception(() => dest.Paste(src, 0, 16384));

        if (ex is null)
        {
            Assert.Equal(sentinel, dest.Pixels.AsSpan(0, 4).ToArray());
        }
    }

    // ---- Helpers ----------------------------------------------------------------------

    private static bool IsEmpty(int w, int h) => w == 0 || h == 0;

    /// <summary>Destination pixel i: G is 0x5A and B is 0xF0 (neither ever produced by the
    /// source), alpha alternates 0x00 / 0x80 so preserved transparent pixels are checked.</summary>
    private static void PatternDest(byte[] px, int i)
    {
        px[i * 4] = (byte)(0xC0 + i);
        px[i * 4 + 1] = 0x5A;
        px[i * 4 + 2] = 0xF0;
        px[i * 4 + 3] = (byte)(i % 2 == 0 ? 0x00 : 0x80);
    }

    /// <summary>Source pixel i: unique R, G 0xA5, B 0x3C; alpha 0x00 at the origin (a
    /// transparent source pixel must still replace, not blend), then 0x7F / 0xFF.</summary>
    private static void PatternSource(byte[] px, int i)
    {
        px[i * 4] = (byte)(0x10 + i);
        px[i * 4 + 1] = 0xA5;
        px[i * 4 + 2] = 0x3C;
        px[i * 4 + 3] = (byte)(i == 0 ? 0x00 : i % 2 == 1 ? 0x7F : 0xFF);
    }

    private static RgbaImage Patterned(int w, int h, Action<byte[], int> pattern)
    {
        var img = new RgbaImage(w, h);
        // Zero-area images (including int.MaxValue x 0) have an empty buffer: never iterate.
        for (var i = 0; i < img.Pixels.Length / 4; i++)
        {
            pattern(img.Pixels, i);
        }
        return img;
    }

    private static string FirstDiff(int width, byte[] expected, byte[] actual)
    {
        if (expected.Length != actual.Length)
        {
            return $"length {actual.Length}, expected {expected.Length}";
        }
        for (var o = 0; o < expected.Length; o += 4)
        {
            if (!expected.AsSpan(o, 4).SequenceEqual(actual.AsSpan(o, 4)))
            {
                var p = o / 4;
                return $"pixel ({p % width},{p / width}) expected " +
                       $"{Convert.ToHexString(expected, o, 4)}, got {Convert.ToHexString(actual, o, 4)}";
            }
        }
        return "no difference";
    }
}
