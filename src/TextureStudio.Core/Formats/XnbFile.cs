// XNB is XNA's compiled-content container. Format description:
// https://github.com/MonoGame/MonoGame/blob/develop/Documentation/ (XNB file format), and the
// original XNA Content Pipeline docs. Only the Texture2D path is implemented — the studio has
// no use for the sound, font, map or data readers a game's Content folder also holds.
//
//   byte[3] "XNB"
//   byte    target platform ('w' = Windows, 'm' = macOS, ...)
//   byte    format version (5 = XNA 4.0)
//   byte    flags: 0x01 HiDef profile, 0x40 LZ4 compressed, 0x80 LZX compressed
//   uint32  total file size, this header included
//   uint32  decompressed size            (compressed files only)
//   ...     body
using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Formats;

/// <summary>One texture read out of an XNB file.</summary>
/// <param name="Image">Straight-alpha RGBA. See <see cref="XnbFile"/> on why it is not the
/// premultiplied form the file actually stores.</param>
/// <param name="SurfaceFormat">The XNA surface format the file declared, for diagnostics.</param>
public sealed record XnbTexture(RgbaImage Image, int SurfaceFormat);

/// <summary>Reads a Texture2D out of an XNB.
///
/// XNA's content pipeline premultiplies alpha on build, and this un-premultiplies on read. That
/// is a lossy round trip — a pixel that was premultiplied to zero cannot say what colour it used
/// to be — but every stage downstream (alpha keying, content-box detection, the model itself)
/// assumes straight alpha, and a premultiplied sprite sent to an image model comes back with
/// dark fringing along every edge. SMAPI premultiplies PNGs again when it loads a pack, so the
/// round trip closes.</summary>
public static class XnbFile
{
    private const int HeaderSize = 10;
    private const byte FlagCompressedLzx = 0x80;
    private const byte FlagCompressedLz4 = 0x40;

    /// <summary>XNA's SurfaceFormat.Color: 8 bits per channel, R first in memory.</summary>
    private const int SurfaceFormatColor = 0;

    /// <summary>The LZX chunk framing XNA writes: frames are 32 KB unless a chunk says
    /// otherwise.</summary>
    private const int DefaultFrameSize = 0x8000;

    /// <summary>Enough decompressed bytes to hold any texture's manifest and header — one
    /// frame. The longest reader name in play is well under a hundred bytes.</summary>
    private const int HeaderProbeBytes = DefaultFrameSize;

    /// <summary>True when the bytes at least claim to be an XNB. Cheap enough to call on every
    /// file in a directory walk.</summary>
    public static bool LooksLikeXnb(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= HeaderSize && bytes[0] == 'X' && bytes[1] == 'N' && bytes[2] == 'B';

    /// <summary>Read the file's single Texture2D.</summary>
    /// <exception cref="InvalidDataException">The bytes are not an XNB, are compressed in a way
    /// this cannot read, or hold something other than a Texture2D.</exception>
    public static XnbTexture ReadTexture(byte[] bytes, string fileName)
    {
        var content = Decompress(bytes, fileName);
        var reader = new ContentReader(content);
        var (width, height, _) = ReadTextureHeader(reader, fileName);

        // Mip 0 is the full-size level and the only one the studio wants.
        var dataSize = reader.ReadInt32();
        var expected = width * height * 4;
        if (dataSize != expected)
        {
            throw new InvalidDataException(
                $"{fileName}: mip 0 is {dataSize} bytes, but {width}x{height} Color needs {expected}.");
        }

        var pixels = reader.ReadBytes(dataSize);
        UnpremultiplyInPlace(pixels);
        return new XnbTexture(new RgbaImage(width, height, pixels), SurfaceFormatColor);
    }

    /// <summary>Just the sheet's dimensions, without paying for its pixels.
    ///
    /// A texture's header sits at the very front of the content stream, so this stops the
    /// decompressor after one frame. Cataloguing a Content folder means asking a few hundred
    /// files how big they are, and doing that by decompressing each one in full would be
    /// several seconds of work to read a few hundred integers.</summary>
    public static (int Width, int Height) ReadTextureSize(byte[] bytes, string fileName)
    {
        var prefix = Decompress(bytes, fileName, HeaderProbeBytes);
        var (width, height, _) = ReadTextureHeader(new ContentReader(prefix), fileName);
        return (width, height);
    }

    /// <summary>Read a <c>Dictionary&lt;string, string&gt;</c> asset — the shape most of a
    /// game's reference tables take.
    ///
    /// Only this one shape, deliberately. Stardew's richer tables (objects, buildings,
    /// characters) use <c>ReflectiveReader</c> over typed models, which means replicating each
    /// C# class's exact field order against a specific game build — <c>Data/Characters</c> alone
    /// declares 23 readers. A string dictionary is two, and it covers the tables worth having:
    /// animation descriptions, dialogue, gift tastes, display strings.</summary>
    /// <exception cref="InvalidDataException">Not an XNB, or not a string dictionary.</exception>
    public static IReadOnlyDictionary<string, string> ReadStringDictionary(
        byte[] bytes, string fileName)
    {
        var reader = new ContentReader(Decompress(bytes, fileName));
        var readerNames = ReadTypeReaders(reader, fileName);

        var sharedResourceCount = reader.Read7BitEncodedInt();
        if (sharedResourceCount != 0)
        {
            throw new InvalidDataException(
                $"{fileName}: shared resources are not supported (found {sharedResourceCount}).");
        }
        var typeId = reader.Read7BitEncodedInt();
        if (typeId == 0 || !IsStringDictionary(readerNames[typeId - 1]))
        {
            throw new InvalidDataException(
                $"{fileName}: is not a Dictionary<string, string>.");
        }

        var count = reader.ReadInt32();
        if (count < 0 || count > 1_000_000)
        {
            throw new InvalidDataException($"{fileName}: {count} entries is not plausible.");
        }
        var entries = new Dictionary<string, string>(count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            // Last write wins: a table with a duplicate key is the game's business, not a
            // reason to refuse the other few hundred entries.
            entries[ReadElementString(reader, readerNames, fileName)] =
                ReadElementString(reader, readerNames, fileName);
        }
        return entries;
    }

    /// <summary>Read one string element of a collection.
    ///
    /// Every element of a reference type is preceded by its own type-reader index — a byte that
    /// is easy to miss, because the length prefix that follows it looks like a plausible length
    /// on its own and the read simply drifts one byte per string until it runs off the end.
    /// Index 0 is null, which XNA writes for an absent value.</summary>
    private static string ReadElementString(
        ContentReader reader, string[] readerNames, string fileName)
    {
        var typeId = reader.Read7BitEncodedInt();
        if (typeId == 0)
        {
            return "";
        }
        if (typeId > readerNames.Length ||
            !readerNames[typeId - 1].Contains("StringReader", StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{fileName}: expected a string element, got type reader {typeId}.");
        }
        return reader.ReadString();
    }

    /// <summary>Whether a reader name is the string-to-string dictionary.
    ///
    /// Matched on shape rather than parsed: the name carries assembly qualifiers whose commas
    /// sit inside the generic brackets, so splitting it is a trap. Both type arguments are
    /// counted with a single leading bracket — the first reads <c>[[System.String</c> and the
    /// second <c>],[System.String</c>, so requiring a doubled bracket finds only one of
    /// them.</summary>
    private static bool IsStringDictionary(string readerName) =>
        readerName.Contains("DictionaryReader", StringComparison.Ordinal) &&
        System.Text.RegularExpressions.Regex.Matches(readerName, @"\[System\.String[,\]]").Count >= 2;

    /// <summary>Read the manifest of type readers an asset declares.</summary>
    private static string[] ReadTypeReaders(ContentReader reader, string fileName)
    {
        var readerCount = reader.Read7BitEncodedInt();
        if (readerCount is < 1 or > 256)
        {
            throw new InvalidDataException($"{fileName}: {readerCount} type readers is not plausible.");
        }
        var readerNames = new string[readerCount];
        for (var i = 0; i < readerCount; i++)
        {
            readerNames[i] = reader.ReadString();
            reader.ReadInt32(); // reader version, unused
        }
        return readerNames;
    }

    /// <summary>Parse the type-reader manifest and the Texture2D header, leaving the reader
    /// positioned on mip 0's size.</summary>
    private static (int Width, int Height, int MipCount) ReadTextureHeader(
        ContentReader reader, string fileName)
    {
        var readerCount = reader.Read7BitEncodedInt();
        if (readerCount is < 1 or > 256)
        {
            throw new InvalidDataException($"{fileName}: {readerCount} type readers is not plausible.");
        }
        var readerNames = new string[readerCount];
        for (var i = 0; i < readerCount; i++)
        {
            readerNames[i] = reader.ReadString();
            reader.ReadInt32(); // reader version, unused
        }

        var sharedResourceCount = reader.Read7BitEncodedInt();
        if (sharedResourceCount != 0)
        {
            throw new InvalidDataException(
                $"{fileName}: shared resources are not supported (found {sharedResourceCount}).");
        }

        var typeId = reader.Read7BitEncodedInt();
        if (typeId == 0)
        {
            throw new InvalidDataException($"{fileName}: the primary asset is null.");
        }
        var typeName = readerNames[typeId - 1];
        if (!typeName.Contains("Texture2DReader", StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{fileName}: holds {ShortTypeName(typeName)}, not a Texture2D.");
        }

        var surfaceFormat = reader.ReadInt32();
        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        var mipCount = reader.ReadInt32();
        if (width <= 0 || height <= 0 || mipCount <= 0)
        {
            throw new InvalidDataException(
                $"{fileName}: implausible texture header ({width}x{height}, {mipCount} mips).");
        }
        if (surfaceFormat != SurfaceFormatColor)
        {
            throw new InvalidDataException(
                $"{fileName}: surface format {surfaceFormat} is not the uncompressed Color format. " +
                "Only Color is supported; a DXT-compressed asset would need a block decoder.");
        }
        return (width, height, mipCount);
    }

    /// <summary>Strip the assembly-qualified tail off a type reader name so an error message is
    /// readable ("SpriteFontReader", not four lines of version and public key token).</summary>
    private static string ShortTypeName(string typeName)
    {
        var comma = typeName.IndexOf(',');
        var name = comma < 0 ? typeName : typeName[..comma];
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }

    /// <param name="maxOutput">Stop once this many bytes are out. Callers that only want the
    /// header pass a frame's worth; everything else takes the whole file.</param>
    private static byte[] Decompress(byte[] bytes, string fileName, int maxOutput = int.MaxValue)
    {
        if (!LooksLikeXnb(bytes))
        {
            throw new InvalidDataException($"{fileName}: not an XNB file.");
        }

        var formatVersion = bytes[4];
        if (formatVersion != 5)
        {
            throw new InvalidDataException(
                $"{fileName}: XNB format version {formatVersion} is not the XNA 4.0 format (5).");
        }

        var flags = bytes[5];
        var fileSize = ReadUInt32(bytes, 6);
        if (fileSize > bytes.Length)
        {
            throw new InvalidDataException(
                $"{fileName}: header claims {fileSize} bytes but the file is {bytes.Length}.");
        }

        if ((flags & FlagCompressedLz4) != 0)
        {
            throw new InvalidDataException(
                $"{fileName}: LZ4-compressed XNB (a MonoGame build) is not supported; " +
                "this reads the LZX form XNA and Stardew Valley ship.");
        }
        if ((flags & FlagCompressedLzx) == 0)
        {
            var body = bytes[HeaderSize..(int)fileSize];
            return body.Length <= maxOutput ? body : body[..maxOutput];
        }

        var decompressedSize = (int)ReadUInt32(bytes, HeaderSize);
        var wanted = Math.Min(decompressedSize, maxOutput);
        var output = new byte[decompressedSize];
        var decoder = new LzxDecoder();

        var position = HeaderSize + 4;
        var end = (int)fileSize;
        var written = 0;
        while (position < end && written < decompressedSize)
        {
            // Chunk framing: a leading 0xFF introduces an explicit frame size, otherwise the
            // frame is the default 32 KB and only the compressed block size is given.
            int frameSize;
            int blockSize;
            if (bytes[position] == 0xFF)
            {
                if (position + 5 > end)
                {
                    throw new InvalidDataException($"{fileName}: truncated LZX chunk header.");
                }
                frameSize = (bytes[position + 1] << 8) | bytes[position + 2];
                blockSize = (bytes[position + 3] << 8) | bytes[position + 4];
                position += 5;
            }
            else
            {
                if (position + 2 > end)
                {
                    throw new InvalidDataException($"{fileName}: truncated LZX chunk header.");
                }
                frameSize = DefaultFrameSize;
                blockSize = (bytes[position] << 8) | bytes[position + 1];
                position += 2;
            }

            if (frameSize == 0 || blockSize == 0)
            {
                break;
            }
            if (position + blockSize > end)
            {
                throw new InvalidDataException($"{fileName}: LZX chunk runs past the end of the file.");
            }
            // The last frame is usually short; the container still states the full 32 KB, so
            // trust the declared output size over the frame header.
            frameSize = Math.Min(frameSize, decompressedSize - written);

            decoder.Decompress(bytes, position, blockSize, output, written, frameSize);
            position += blockSize;
            written += frameSize;
        }

        if (written != decompressedSize)
        {
            throw new InvalidDataException(
                $"{fileName}: decompressed {written} bytes, header said {decompressedSize}.");
        }
        return output;
    }

    /// <summary>Undo the content pipeline's premultiplication. Fully transparent pixels keep
    /// their stored colour rather than being forced to black — the keyer downstream reads colour
    /// under zero alpha when it reconstructs a footprint.</summary>
    private static void UnpremultiplyInPlace(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (alpha is 0 or 255)
            {
                continue;
            }
            pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / alpha);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / alpha);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / alpha);
        }
    }

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        (uint)(bytes[offset]
            | (bytes[offset + 1] << 8)
            | (bytes[offset + 2] << 16)
            | (bytes[offset + 3] << 24));

    /// <summary>The handful of BinaryReader primitives the content stream uses. Written out
    /// rather than wrapping a MemoryStream so bounds failures read as format errors.</summary>
    private sealed class ContentReader(byte[] data)
    {
        private int _position;

        public int Read7BitEncodedInt()
        {
            var result = 0;
            var shift = 0;
            while (shift < 35)
            {
                var b = ReadByte();
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return result;
                }
                shift += 7;
            }
            throw new InvalidDataException("Malformed 7-bit encoded integer.");
        }

        public string ReadString()
        {
            var length = Read7BitEncodedInt();
            var bytes = ReadBytes(length);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        public int ReadInt32()
        {
            var bytes = ReadBytes(4);
            return bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24);
        }

        public byte ReadByte()
        {
            if (_position >= data.Length)
            {
                throw new InvalidDataException("Content stream ended mid-value.");
            }
            return data[_position++];
        }

        public byte[] ReadBytes(int count)
        {
            if (count < 0 || _position + count > data.Length)
            {
                throw new InvalidDataException($"Content stream ended while reading {count} bytes.");
            }
            var result = data[_position..(_position + count)];
            _position += count;
            return result;
        }
    }
}
