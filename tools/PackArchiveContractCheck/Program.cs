// PackArchiveContractCheck: see README.md. UNRUN until the native supervisor runs it.
//
// Runs the REAL StardewArchive, StardewGame.PlanPack and PackComposer (linked from
// src/TextureStudio.Core, compiled for net10.0) against one tiny synthetic sheet. Nothing here
// copies app logic: the only ported code is the XNB *fixture writer* from
// tests/TextureStudio.Core.Tests/StardewTests.cs, because that file needs xUnit and cannot be
// linked. Every lookup passed to Compose is a test-owned, labelled fixture. StudioState is not
// executed and its lambda is not reproduced.
using TextureStudio.Core.Formats;
using TextureStudio.Core.Games;
using TextureStudio.Core.Games.StardewValley;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;
using static Fixture;
using static Verify;

var passed = 0;
var failed = 0;

void Check(string name, Func<string> body)
{
    try
    {
        var detail = body();
        passed++;
        Console.WriteLine($"PASS {name}: {detail}");
    }
    catch (CheckFailure failure)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {failure.Message}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: unexpected {ex.GetType().Name}: {ex.Message}");
    }
}

Console.WriteLine("INFO linked Core compiled for net10.0 (production targets net11.0); " +
                  "App/StudioState not built or executed; no files, network or game assets read.");

RgbaImage sheet, redraw;
byte[] xnb, xnbBefore, redrawBefore;
StardewArchive archive;
PackPlan plan;
try
{
    sheet = Paint(SheetWidth, CellH, SheetPixel);
    xnb = BuildUncompressedTextureXnb(sheet.Width, sheet.Height, Premultiplied(sheet));
    xnbBefore = (byte[])xnb.Clone();
    var game = new StardewGame();
    // Two files because OpenArchive refuses one (StardewGame.cs:138-144); the second is inert,
    // as in StardewTests.OpenOneSheet.
    archive = (StardewArchive)game.OpenArchive(
        [new GameAssetFile(AssetPath, xnb), new GameAssetFile(InertPath, [])]);
    // Data shape only: the layouts the archive recorded, as a project would persist them.
    var project = new Project
    {
        GameId = StardewGame.GameId,
        SheetLayouts = archive.SheetLayouts.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
    };
    plan = game.PlanPack(project, StardewGame.Standard, [ArtA]);
    redraw = Paint(CellW * Scale, CellH * Scale, PixRedraw);
    redrawBefore = (byte[])redraw.Pixels.Clone();
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL Setup: {ex.GetType().Name}: {ex.Message}");
    Console.WriteLine("SUMMARY 0 PASS, 1 FAIL (setup did not complete). Exit 2.");
    return 2;
}

// Test-owned fixtures for the lookups below. These are NOT the StudioState lambda.
var redraws = new Dictionary<string, RgbaImage>(StringComparer.Ordinal) { [ArtA] = redraw };
var members = archive.Tiles.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
RgbaImage? RedrawOf(string key) => redraws.GetValueOrDefault(key);

Check("Fixture_SyntheticSheetIsAsDescribed", () =>
{
    var (a, b, p) = (Colours(sheet, 0), Colours(sheet, 1), Colours(sheet, 2));
    Require(a > 1 && b > 1, $"art cells must be non-flat, have {a} and {b} colour(s)");
    Require(p == 1, $"padding cell must be flat, has {p} colours");
    Require(sheet.Pixels.Where((_, i) => i % 4 == 3).All(alpha => alpha == 255),
        "every sheet pixel must be alpha 255 so premultiplying is the identity");
    AssertImage("XnbFile.ReadTexture(fixture)", XnbFile.ReadTexture(xnb, AssetPath).Image,
        SheetWidth, CellH, SheetPixel);
    AssertSameBytes("XNB fixture bytes", xnbBefore, xnb);
    return $"48x32 sheet, colours per cell {a}/{b}/{p}, all opaque, {xnb.Length}-byte XNB reads back exact";
});

Check("Archive_TilesAreOnlyTheTwoArtCellsAndLayoutIsThreeCells", () =>
{
    var ids = string.Join(",", archive.Tiles.Select(t => t.Id));
    Require(ids == $"{ArtA},{ArtB}", $"Tiles are [{ids}], expected [{ArtA},{ArtB}] with {Pad} excluded");
    foreach (var tile in archive.Tiles)
    {
        Require(tile.Kind == TileKind.Cutout, $"{tile.Id} is {tile.Kind}, expected Cutout");
        Require(tile.Units == new TileUnits(1, 2), $"{tile.Id} is {tile.Units}, expected 1×2");
    }
    Require(archive.BlankCellsSkipped == 1, $"BlankCellsSkipped {archive.BlankCellsSkipped}, expected 1");
    Require(archive.SkippedAssets.Count == 0, $"SkippedAssets: {string.Join("; ", archive.SkippedAssets)}");
    var keys = string.Join(",", archive.SheetLayouts.Keys);
    Require(keys == SheetKey, $"SheetLayouts keys [{keys}], expected [{SheetKey}]");
    var layout = archive.SheetLayouts[SheetKey];
    var expected = new SheetLayout(Asset, SheetWidth, CellH, CellW, CellH, Cells);
    Require(layout == expected, $"layout {layout}, expected {expected}");
    Require(layout.CellCount == Cells, $"CellCount {layout.CellCount}, expected {Cells}");
    return $"Tiles [{ids}], 1 blank cell skipped, layout {SheetWidth}x{CellH} of {Cells} {CellW}x{CellH} cells";
});

Check("Decode_KnownCellIsTheExactCropAndFixtureBytesAreUnchanged", () =>
{
    var b = archive.Decode(ArtB);
    AssertImage($"Decode({ArtB})", b, CellW, CellH, PixB);
    AssertImage($"Decode({ArtA})", archive.Decode(ArtA), CellW, CellH, PixA);
    b.Fill(1, 2, 3, 4); // a caller scribbling on its copy must not reach the decoded-sheet cache
    AssertImage($"Decode({ArtB}) after caller mutated an earlier result", archive.Decode(ArtB),
        CellW, CellH, PixB);
    AssertSameBytes("XNB fixture bytes", xnbBefore, xnb);
    return "both art cells match their closed-form crops exactly (512 px each); re-decode unaffected; fixture bytes unchanged";
});

Check("Decode_ExcludedFlatPaddingCellStillDecodesOpaque", () =>
{
    Require(!members.Contains(Pad), $"{Pad} is in Tiles; this check assumes it is excluded");
    AssertImage($"Decode({Pad})", archive.Decode(Pad), CellW, CellH, PixPad);
    AssertSameBytes("XNB fixture bytes", xnbBefore, xnb);
    return $"{Pad} is not in Tiles yet decodes to 512 opaque white px. EXPECTED current behaviour " +
           "(Decode never consults Tiles), and the reason a caller needs a membership guard";
});

Check("PlanPack_RedrawFirstThenOriginalForBothOtherCellsAtScale2", () =>
{
    Require(StardewGame.PackScale == Scale, $"PackScale {StardewGame.PackScale}, expected {Scale}");
    Require(plan.SkippedTileKeys.Count == 0, $"skipped [{string.Join(",", plan.SkippedTileKeys)}]");
    var entry = SingleEntry(plan);
    Require(entry.Path == $"assets/{Asset}.png", $"path {entry.Path}, expected assets/{Asset}.png");
    Require(entry.Canvas == new PackSize(CanvasW, CanvasH), $"canvas {entry.Canvas}, expected {CanvasW}x{CanvasH}");
    // Hand-derived: cell c lands at (c*16*2, 0), 32x64.
    PackPlacement[] want =
    [
        new(ArtA, PackTransform.None, new PackRect(0, 0, 32, 64), PackSource.Redraw),
        new(ArtB, PackTransform.None, new PackRect(32, 0, 32, 64), PackSource.Original),
        new(Pad, PackTransform.None, new PackRect(64, 0, 32, 64), PackSource.Original),
    ];
    Require(entry.Placements.Count == want.Length, $"{entry.Placements.Count} placements, expected {want.Length}");
    for (var i = 0; i < want.Length; i++)
    {
        Require(entry.Placements[i] == want[i], $"placement {i} is {entry.Placements[i]}, expected {want[i]}");
    }
    return $"1 entry {entry.Path} {CanvasW}x{CanvasH}: Redraw {ArtA}, Original {ArtB}, Original {Pad} (padding is planned too)";
});

RgbaImage? guardedOutput = null;
Check("Compose_MembershipGuardedLookup_ExactRedrawNearestOriginalTransparentPadding", () =>
{
    var calls = new List<string>();
    // TEST-OWNED lookup: Original decodes from the real archive only for keys in archive.Tiles.
    PackComposer.ArtLookup guarded = (key, source) =>
    {
        calls.Add($"{key}:{source}");
        return source == PackSource.Redraw ? RedrawOf(key)
            : members.Contains(key) ? archive.Decode(key) : null;
    };
    var output = PackComposer.Compose(SingleEntry(plan), guarded, DarkParams.Default);
    AssertImage("guarded Compose", output, CanvasW, CanvasH, GuardedCanvas);
    var log = string.Join(",", calls);
    Require(log == $"{ArtA}:Redraw,{ArtB}:Original,{Pad}:Original", $"lookup calls [{log}]");
    AssertSameBytes("redraw input pixels", redrawBefore, redraw.Pixels);
    AssertSameBytes("XNB fixture bytes", xnbBefore, xnb);
    guardedOutput = output;
    return "all 24576 bytes exact: redraw copied, original x2 nearest-neighbour, padding transparent; inputs unchanged";
});

Check("Compose_UnguardedDecodeLookup_PaintsPaddingOpaque", () =>
{
    // TEST-OWNED contrast lookup: decodes every Original key, member or not.
    PackComposer.ArtLookup unguarded = (key, source) =>
        source == PackSource.Redraw ? RedrawOf(key) : archive.Decode(key);
    var output = PackComposer.Compose(SingleEntry(plan), unguarded, DarkParams.Default);
    AssertImage("unguarded Compose", output, CanvasW, CanvasH, UnguardedCanvas);
    return "padding slot (x 64..95) is 2048 opaque white px. EXPECTED current behaviour without a guard";
});

Check("Compose_ColdCacheOnlyLookup_ReproducesMissingOriginalHole", () =>
{
    var cache = new Dictionary<string, RgbaImage>(StringComparer.Ordinal); // cold: nothing decoded yet
    // TEST-OWNED cache-only lookup: the integration *pattern*, not the App's code.
    PackComposer.ArtLookup cacheOnly = (key, source) =>
        source == PackSource.Redraw ? RedrawOf(key) : cache.GetValueOrDefault(key);
    var output = PackComposer.Compose(SingleEntry(plan), cacheOnly, DarkParams.Default);
    Require(output is not null, "Compose returned null; expected a sheet (the redraw alone allocates one)");
    AssertImage("cold cache-only Compose", output, CanvasW, CanvasH, ColdCanvas);
    Require(cache.Count == 0, $"cache-only lookup populated {cache.Count} entries");
    AssertSameBytes("redraw input pixels", redrawBefore, redraw.Pixels);
    return $"REPRODUCED integration pattern: non-null sheet whose untouched art cell {ArtB} (x 32..63) " +
           "is 2048 transparent px, a missing-original hole a writer would keep. StudioState not executed";
});

Check("Compose_WarmCacheWithCorrectArt_AgreesWithGuardedLookup", () =>
{
    var cache = new Dictionary<string, RgbaImage>(StringComparer.Ordinal)
    {
        [ArtA] = Paint(CellW, CellH, PixA), // painted from the closed form, not decoded
        [ArtB] = Paint(CellW, CellH, PixB),
    };
    PackComposer.ArtLookup cacheOnly = (key, source) =>
        source == PackSource.Redraw ? RedrawOf(key) : cache.GetValueOrDefault(key);
    var output = PackComposer.Compose(SingleEntry(plan), cacheOnly, DarkParams.Default);
    AssertImage("warm cache-only Compose", output, CanvasW, CanvasH, GuardedCanvas);
    Require(guardedOutput is not null, "guarded Compose output unavailable (that check failed) to compare against");
    AssertSameBytes("warm output vs guarded output", guardedOutput!.Pixels, output!.Pixels);
    AssertSameBytes("redraw input pixels", redrawBefore, redraw.Pixels);
    return "byte-identical to the expected canvas and to the guarded-lookup output";
});

var exit = failed == 0 ? 0 : 1;
Console.WriteLine($"SUMMARY {passed} PASS, {failed} FAIL. Exit {exit}.");
return exit;

readonly record struct Rgba(byte R, byte G, byte B, byte A)
{
    public override string ToString() => $"rgba({R},{G},{B},{A})";
}

/// <summary>The synthetic sheet, described independently of any Core code. Three 16x32 cells,
/// every pixel opaque: A and B are gradients, the third is flat white padding.</summary>
static class Fixture
{
    public const string Asset = "Characters/SyntheticFixture"; // Characters family, default 16x32
    public const string AssetPath = "Content/" + Asset + ".xnb";
    public const string InertPath = "Content/Data/Inert.xnb";  // no family, not a reference table
    public const string SheetKey = "ch-syntheticfixture";       // hand-derived per StardewSheets.KeyFor
    public const string ArtA = SheetKey + ".0000", ArtB = SheetKey + ".0001", Pad = SheetKey + ".0002";
    public const int CellW = 16, CellH = 32, Cells = 3, Scale = 2;
    public const int SheetWidth = CellW * Cells, CanvasW = SheetWidth * Scale, CanvasH = CellH * Scale;

    public static Rgba P(int r, int g, int b, int a = 255) =>
        new[] { r, g, b, a }.All(v => v is >= 0 and <= 255)
            ? new Rgba((byte)r, (byte)g, (byte)b, (byte)a)
            : throw new ArgumentOutOfRangeException(nameof(r), $"fixture colour ({r},{g},{b},{a}) out of range");

    public static Rgba PixA(int x, int y) => P(16 + 8 * x, 8 + 4 * y, 40);
    public static Rgba PixB(int x, int y) => P(220, 12 * x, 200 - 5 * y);
    public static Rgba PixPad(int x, int y) => P(255, 255, 255);
    public static Rgba PixRedraw(int x, int y) => P(3 + 7 * x, 250 - 3 * y, x ^ y, x == 0 ? 128 : 255);
    public static readonly Rgba Clear = new(0, 0, 0, 0);

    public static Rgba SheetPixel(int x, int y) => (x / CellW) switch
    {
        0 => PixA(x % CellW, y),
        1 => PixB(x % CellW, y),
        _ => PixPad(x % CellW, y),
    };

    // Expected 96x64 pack canvases. Slots: [0,32) redraw, [32,64) cell B, [64,96) padding.
    public static Rgba GuardedCanvas(int x, int y) =>
        x < 32 ? PixRedraw(x, y) : x < 64 ? PixB((x - 32) / 2, y / 2) : Clear;
    public static Rgba UnguardedCanvas(int x, int y) => x < 64 ? GuardedCanvas(x, y) : PixPad((x - 64) / 2, y / 2);
    public static Rgba ColdCanvas(int x, int y) => x < 32 ? PixRedraw(x, y) : Clear;

    public static RgbaImage Paint(int width, int height, Func<int, int, Rgba> pixel)
    {
        var image = new RgbaImage(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (o, c) = (image.Offset(x, y), pixel(x, y));
                (image.Pixels[o], image.Pixels[o + 1], image.Pixels[o + 2], image.Pixels[o + 3]) = (c.R, c.G, c.B, c.A);
            }
        }
        return image;
    }

    // ---- Fixture writer, ported verbatim from StardewTests.cs:1568-1580 and :1632-1671 ----

    public static byte[] Premultiplied(RgbaImage image)
    {
        var pixels = (byte[])image.Pixels.Clone();
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            for (var c = 0; c < 3; c++)
            {
                pixels[i + c] = (byte)(pixels[i + c] * alpha / 255);
            }
        }
        return pixels;
    }

    public static byte[] BuildUncompressedTextureXnb(int width, int height, byte[] pixels)
    {
        var body = new List<byte>();
        Write7Bit(body, 1);                                          // one type reader
        WriteString(body, "Microsoft.Xna.Framework.Content.Texture2DReader, Microsoft.Xna.Framework");
        WriteInt32(body, 0);                                         // reader version
        Write7Bit(body, 0);                                          // no shared resources
        Write7Bit(body, 1);                                          // primary asset is reader #1
        WriteInt32(body, 0);                                         // SurfaceFormat.Color
        WriteInt32(body, width);
        WriteInt32(body, height);
        WriteInt32(body, 1);                                         // one mip
        WriteInt32(body, pixels.Length);
        body.AddRange(pixels);

        var file = new List<byte> { (byte)'X', (byte)'N', (byte)'B', (byte)'w', 5, 0x01 };
        WriteInt32(file, 10 + body.Count);                           // total size, header included
        file.AddRange(body);
        return [.. file];
    }

    private static void WriteInt32(List<byte> into, int value) =>
        into.AddRange(BitConverter.GetBytes(value));

    private static void Write7Bit(List<byte> into, int value)
    {
        while (value >= 0x80)
        {
            into.Add((byte)(value | 0x80));
            value >>= 7;
        }
        into.Add((byte)value);
    }

    private static void WriteString(List<byte> into, string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        Write7Bit(into, bytes.Length);
        into.AddRange(bytes);
    }
}

static class Verify
{
    public static void Require(bool condition, string diagnostic)
    {
        if (!condition)
        {
            throw new CheckFailure(diagnostic);
        }
    }

    public static PackEntry SingleEntry(PackPlan plan) =>
        plan.Entries.Count == 1
            ? plan.Entries[0]
            : throw new CheckFailure($"plan has {plan.Entries.Count} entries, expected 1");

    public static Rgba At(RgbaImage image, int x, int y)
    {
        var o = image.Offset(x, y);
        return new(image.Pixels[o], image.Pixels[o + 1], image.Pixels[o + 2], image.Pixels[o + 3]);
    }

    public static int Colours(RgbaImage sheet, int cell) =>
        Enumerable.Range(0, CellH)
            .SelectMany(y => Enumerable.Range(cell * CellW, CellW).Select(x => At(sheet, x, y)))
            .Distinct()
            .Count();

    /// <summary>Every byte of every pixel, against the closed-form expectation.</summary>
    public static void AssertImage(string what, RgbaImage? actual, int width, int height,
                                   Func<int, int, Rgba> expected)
    {
        if (actual is null)
        {
            throw new CheckFailure($"{what}: got null, expected a {width}x{height} image");
        }
        Require(actual.Width == width && actual.Height == height,
            $"{what}: got {actual.Width}x{actual.Height}, expected {width}x{height}");
        Require(actual.Pixels.Length == width * height * 4,
            $"{what}: buffer {actual.Pixels.Length} bytes, expected {width * height * 4}");
        var differing = 0;
        string? first = null;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (want, got) = (expected(x, y), At(actual, x, y));
                if (want != got)
                {
                    differing++;
                    first ??= $"first at ({x},{y}): expected {want}, got {got}";
                }
            }
        }
        Require(differing == 0, $"{what}: {differing} of {width * height} pixels differ; {first}");
    }

    public static void AssertSameBytes(string what, byte[] expected, byte[] actual)
    {
        Require(expected.Length == actual.Length, $"{what}: length {actual.Length}, expected {expected.Length}");
        var index = Enumerable.Range(0, expected.Length).FirstOrDefault(i => expected[i] != actual[i], -1);
        if (index >= 0)
        {
            throw new CheckFailure($"{what}: byte {index} is {actual[index]}, expected {expected[index]}");
        }
    }
}

sealed class CheckFailure(string message) : Exception(message);
