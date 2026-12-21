using System.Buffers.Binary;

namespace AppWorkflowTests.Fakes;

/// <summary>Bytes that are not a well-formed FAKE image reached a fake codec call.</summary>
internal sealed class RevisionFakeImageFormatException(string message)
    : Exception("AppWorkflowTests (revision): " + message);

/// <summary>The tiny stand-in for PNG used by the revision-persistence fakes. It is NOT PNG and
/// proves nothing about browser PNG encode/decode; it only lets the fake interop round-trip
/// exact RGBA through the real StudioState/ImageCodec code paths.
///
/// Layout: ASCII "FAKE" (4 bytes), width (int32 little-endian), height (int32 little-endian),
/// then width*height*4 RGBA bytes, nothing else. Sides are capped at <see cref="MaxSide"/> so a
/// malformed header can never allocate more than a few hundred bytes.</summary>
internal static class RevisionFakeImage
{
    public const int HeaderLength = 12;
    public const int MaxSide = 16;

    private static ReadOnlySpan<byte> Magic => "FAKE"u8;
    private static ReadOnlySpan<byte> AnnotationMagic => "ANNO"u8;

    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        CheckSides(width, height);
        if (rgba.Length != width * height * 4)
        {
            throw new RevisionFakeImageFormatException(
                $"{width}x{height} needs {width * height * 4} RGBA bytes, got {rgba.Length}.");
        }
        var bytes = new byte[HeaderLength + rgba.Length];
        Magic.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8, 4), height);
        rgba.CopyTo(bytes.AsSpan(HeaderLength));
        return bytes;
    }

    /// <summary>Strict decode: magic, sides and exact total length must all agree. Returns a
    /// fresh pixel array (never a view of <paramref name="bytes"/>).</summary>
    public static (int Width, int Height, byte[] Rgba) Decode(byte[] bytes)
    {
        var (width, height) = Size(bytes);
        return (width, height, bytes.AsSpan(HeaderLength).ToArray());
    }

    /// <summary>Header read, with the same full-length validation as <see cref="Decode"/>.</summary>
    public static (int Width, int Height) Size(byte[] bytes)
    {
        if (bytes.Length < HeaderLength || !bytes.AsSpan(0, 4).SequenceEqual(Magic))
        {
            throw new RevisionFakeImageFormatException(
                $"not a FAKE image ({bytes.Length} bytes, does not start with \"FAKE\").");
        }
        var width = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4));
        CheckSides(width, height);
        if (bytes.Length != HeaderLength + width * height * 4)
        {
            throw new RevisionFakeImageFormatException(
                $"FAKE {width}x{height} must be {HeaderLength + width * height * 4} bytes, got {bytes.Length}.");
        }
        return (width, height);
    }

    /// <summary>Deterministic "preview data URL": the full bytes in hex, so two previews are
    /// equal exactly when the bytes they were built from are equal. The production maxWidth
    /// argument is validated by the fake runtime but deliberately not part of the string.</summary>
    public static string Preview(byte[] bytes)
    {
        Size(bytes);
        return "data:image/x-revision-fake;hex," + Convert.ToHexString(bytes);
    }

    /// <summary>What the fake annotatePng returns: "ANNO" + the source bytes. Deliberately NOT
    /// a FAKE image, so any later attempt to decode/size/preview annotated bytes fails loudly.</summary>
    public static byte[] Annotated(byte[] source)
    {
        var bytes = new byte[AnnotationMagic.Length + source.Length];
        AnnotationMagic.CopyTo(bytes);
        source.CopyTo(bytes.AsSpan(AnnotationMagic.Length));
        return bytes;
    }

    public static byte[] Rgba(params (byte R, byte G, byte B, byte A)[] pixels)
    {
        var rgba = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            rgba[i * 4] = pixels[i].R;
            rgba[i * 4 + 1] = pixels[i].G;
            rgba[i * 4 + 2] = pixels[i].B;
            rgba[i * 4 + 3] = pixels[i].A;
        }
        return rgba;
    }

    /// <summary>Human-readable pixels for assertion messages: "(10,20,30,255) (40,80,120,255)".
    /// Bytes that are not a FAKE image are described as such instead of throwing.</summary>
    public static string Describe(byte[]? bytes)
    {
        if (bytes is null)
        {
            return "<null>";
        }
        try
        {
            var (width, height, rgba) = Decode(bytes);
            var pixels = Enumerable.Range(0, width * height)
                .Select(i => $"({rgba[i * 4]},{rgba[i * 4 + 1]},{rgba[i * 4 + 2]},{rgba[i * 4 + 3]})");
            return $"{width}x{height} " + string.Join(" ", pixels);
        }
        catch (RevisionFakeImageFormatException)
        {
            return $"<{bytes.Length} non-FAKE bytes>";
        }
    }

    private static void CheckSides(int width, int height)
    {
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
        {
            throw new RevisionFakeImageFormatException(
                $"FAKE sides must be 1..{MaxSide}, got {width}x{height}.");
        }
    }
}
