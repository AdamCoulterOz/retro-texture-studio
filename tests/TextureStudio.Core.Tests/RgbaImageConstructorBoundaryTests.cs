using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Tests;

/// <summary>Geometry validation in the <see cref="RgbaImage"/> constructor.
///
/// Contract pinned here:
/// <list type="bullet">
/// <item>A negative width or height is rejected, even when the other side is zero or also
/// negative.</item>
/// <item>A shape whose true byte count (width * height * 4) does not fit in an int is rejected,
/// however that product wraps in 32-bit arithmetic (to zero, to a small positive number, or to
/// a negative number).</item>
/// <item>An explicit buffer whose length is not exactly width * height * 4 is rejected.</item>
/// <item>Rejection is an <see cref="ArgumentException"/> (or a subtype). OverflowException,
/// OutOfMemoryException or any other exception type does not count.</item>
/// <item>Zero-area shapes stay valid (existing behaviour), even when the other side is
/// int.MaxValue. Their buffer is empty.</item>
/// <item>For valid shapes, an explicit buffer is kept as the same instance with its bytes
/// unchanged. Without a buffer, exactly width * height * 4 zeroed bytes are allocated.</item>
/// </list>
///
/// Every oracle byte count is computed in <see cref="Int128"/>, so the oracle itself cannot
/// overflow (int.MaxValue squared times 4 is about 2^64, which does not fit in long). Every
/// oversize case passes an explicit buffer of at most 256 KiB. That way no case can trigger a
/// multi-GB allocation, even if a future implementation has a bug. All buffers go through
/// <see cref="Bounded"/>, which refuses anything above 1 MiB. Null-buffer cases use only small
/// sides (|side| &lt;= 4) or zero area, so they are bounded too.
///
/// The buffer lengths in the oversize rows are the 32-bit wrap of the true count. That is
/// exactly what an unchecked <c>width * height * 4</c> check would accept, and each row checks
/// this against the Int128 oracle so a typo cannot quietly turn a case into an easy one.</summary>
public class RgbaImageConstructorBoundaryTests
{
    private const int Min = int.MinValue;
    private const int Max = int.MaxValue;
    private const int MaxTestBufferBytes = 1 << 20;

    // ---- Negative dimensions -------------------------------------------------------------

    /// <summary>The buffer length is chosen to satisfy an unchecked <c>w * h * 4</c> check
    /// wherever that product is non-negative. The comment on each row gives what that product
    /// comes to.</summary>
    [Theory]
    [InlineData(-1, 0, 0)]      // product 0
    [InlineData(0, -1, 0)]      // product 0
    [InlineData(Min, 0, 0)]     // product 0
    [InlineData(0, Min, 0)]     // product 0
    [InlineData(-1, -1, 4)]     // two negatives: product +4
    [InlineData(-2, -3, 24)]    // two negatives: product +24
    [InlineData(Min, Min, 0)]   // two negatives: 2^62 * 4 wraps to 0
    [InlineData(Min, 1, 0)]     // Min * 4 wraps to 0
    [InlineData(-1, Min, 0)]    // -1 * Min wraps to Min, then * 4 wraps to 0
    [InlineData(Min, Max, 0)]   // wraps to 0
    [InlineData(-1, 4, 16)]     // product -16: buffer length is the magnitude
    [InlineData(4, -1, 0)]      // product -16
    public void Constructor_NegativeDimension_WithExplicitBuffer_ThrowsArgumentException(
        int width, int height, int bufferLength)
    {
        AssertRejected(width, height, Bounded(bufferLength));
    }

    /// <summary>No buffer supplied, so the constructor must validate before it allocates.
    /// Sides are small, so even a buggy allocation stays tiny.</summary>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(-1, -1)]
    [InlineData(-2, -3)]
    [InlineData(-1, 4)]
    [InlineData(4, -1)]
    public void Constructor_NegativeDimension_WithoutBuffer_ThrowsArgumentException(int width, int height)
    {
        AssertRejected(width, height, pixels: null);
    }

    // ---- Byte count beyond int -----------------------------------------------------------

    [Theory]
    // Wraps to exactly zero.
    [InlineData(65536, 16384, 0)]          // 2^32
    [InlineData(1073741824, 1, 0)]         // 2^32
    [InlineData(1, 1073741824, 0)]         // 2^32
    [InlineData(65536, 65536, 0)]          // 2^34
    // Wraps to a small positive number.
    [InlineData(65536, 16385, 262144)]     // 2^32 + 262144: row 16384 would alias row 0
    [InlineData(16385, 65536, 262144)]     // same, sides swapped
    [InlineData(1073741825, 1, 4)]         // 2^32 + 4
    [InlineData(46341, 46341, 18532)]      // width * height alone already exceeds int
    [InlineData(Max, Max, 4)]              // 2^64 - 2^34 + 4
    public void Constructor_ByteCountWrappingToNonNegative_ThrowsArgumentException(
        int width, int height, int wrappedLength)
    {
        var exact = ExactByteCount(width, height);
        Assert.True(exact > int.MaxValue, $"row premise: {width}x{height} = {exact} bytes fits in int");
        Assert.True(Wrap32(exact) == wrappedLength,
            $"row premise: {width}x{height} wraps to {Wrap32(exact)}, row says {wrappedLength}");

        AssertRejected(width, height, Bounded(wrappedLength));
    }

    /// <summary>Here the 32-bit product is negative, so no buffer can match it. These rows make
    /// sure a fix still throws ArgumentException (for example, not the OverflowException that a
    /// bare <c>checked</c> block would give).</summary>
    [Theory]
    [InlineData(536870912, 1, 0)]          // 2^31 wraps to int.MinValue
    [InlineData(1, 536870913, 4)]          // 2^31 + 4
    [InlineData(Max, 1, 4)]                // 2^33 - 4 wraps to -4
    [InlineData(46340, 46341, 0)]          // width * height fits, * 4 wraps to -166832
    public void Constructor_ByteCountWrappingToNegative_ThrowsArgumentException(
        int width, int height, int bufferLength)
    {
        var exact = ExactByteCount(width, height);
        Assert.True(exact > int.MaxValue, $"row premise: {width}x{height} = {exact} bytes fits in int");
        Assert.True(Wrap32(exact) < 0, $"row premise: {width}x{height} wraps to {Wrap32(exact)}, not negative");

        AssertRejected(width, height, Bounded(bufferLength));
    }

    // ---- Explicit buffer mismatch ---------------------------------------------------------

    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, 3)]
    [InlineData(1, 1, 5)]
    [InlineData(2, 2, 12)]      // one pixel short
    [InlineData(2, 2, 15)]      // one byte short
    [InlineData(2, 2, 17)]      // one byte over
    [InlineData(2, 2, 20)]      // one pixel over
    [InlineData(3, 1, 8)]
    [InlineData(1, 3, 16)]
    [InlineData(0, 5, 4)]       // zero area needs an empty buffer
    [InlineData(5, 0, 4)]
    [InlineData(0, 0, 1)]
    [InlineData(1024, 1024, 4)] // valid 4 MiB shape, tiny buffer: must not be accepted or grown
    public void Constructor_ExplicitBufferLengthMismatch_ThrowsArgumentException(
        int width, int height, int bufferLength)
    {
        Assert.NotEqual(ExactByteCount(width, height), (Int128)bufferLength);
        AssertRejected(width, height, Bounded(bufferLength));
    }

    // ---- Valid ordinary shapes -------------------------------------------------------------

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(2, 3)]
    [InlineData(7, 1)]
    [InlineData(1, 7)]
    [InlineData(256, 256)]
    public void Constructor_ExplicitBufferOfExactLength_IsRetainedUnchanged(int width, int height)
    {
        var length = checked(width * height * 4);
        var pixels = Bounded(length);
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 31 + 7);
        }
        var snapshot = (byte[])pixels.Clone();

        var image = new RgbaImage(width, height, pixels);

        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        Assert.Same(pixels, image.Pixels);
        Assert.True(snapshot.AsSpan().SequenceEqual(image.Pixels.AsSpan()), $"{width}x{height}: buffer contents changed");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(2, 3)]
    [InlineData(7, 1)]
    [InlineData(1, 7)]
    [InlineData(256, 256)]
    public void Constructor_WithoutBuffer_AllocatesExactZeroedBuffer(int width, int height)
    {
        Assert.True(ExactByteCount(width, height) <= MaxTestBufferBytes, "row premise: shape too large for this test");

        var image = new RgbaImage(width, height);
        var other = new RgbaImage(width, height);

        Assert.Equal(width, image.Width);
        Assert.Equal(height, image.Height);
        Assert.Equal(ExactByteCount(width, height), (Int128)image.Pixels.Length);
        Assert.True(image.Pixels.AsSpan().IndexOfAnyExcept((byte)0) < 0, $"{width}x{height}: fresh buffer is not zeroed");
        Assert.NotSame(image.Pixels, other.Pixels);
    }

    // ---- Valid zero-area shapes ------------------------------------------------------------

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, 65536)]
    [InlineData(65536, 0)]
    [InlineData(0, Max)]
    [InlineData(Max, 0)]
    public void Constructor_ZeroArea_IsAcceptedWithEmptyBuffer(int width, int height)
    {
        var withoutBuffer = new RgbaImage(width, height);
        Assert.Equal(width, withoutBuffer.Width);
        Assert.Equal(height, withoutBuffer.Height);
        Assert.Empty(withoutBuffer.Pixels);

        var empty = Bounded(0);
        var withBuffer = new RgbaImage(width, height, empty);
        Assert.Equal(width, withBuffer.Width);
        Assert.Equal(height, withBuffer.Height);
        Assert.Same(empty, withBuffer.Pixels);
    }

    // ---- Helpers ---------------------------------------------------------------------------

    private static Int128 ExactByteCount(int width, int height) => (Int128)width * height * 4;

    /// <summary>The low 32 bits of <paramref name="exact"/> as a signed int: what an unchecked
    /// <c>width * height * 4</c> comes to.</summary>
    private static int Wrap32(Int128 exact) => unchecked((int)(uint)(exact & uint.MaxValue));

    /// <summary>Allocates a test buffer, refusing anything outside [0, 1 MiB].</summary>
    private static byte[] Bounded(int length)
    {
        Assert.InRange(length, 0, MaxTestBufferBytes);
        return new byte[length];
    }

    private static void AssertRejected(int width, int height, byte[]? pixels)
    {
        var label = $"{width}x{height} (exact {ExactByteCount(width, height)} bytes) with " +
                    (pixels is null ? "no buffer" : $"a {pixels.Length}-byte buffer");
        RgbaImage? accepted = null;

        var ex = Record.Exception(() => accepted = new RgbaImage(width, height, pixels));

        Assert.True(ex is not null,
            $"{label}: accepted, Pixels.Length = {accepted?.Pixels.Length}");
        Assert.True(ex is ArgumentException,
            $"{label}: threw {ex!.GetType().Name} instead of an ArgumentException: {ex.Message}");
    }
}
