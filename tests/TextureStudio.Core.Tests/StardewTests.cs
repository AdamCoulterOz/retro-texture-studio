using TextureStudio.Core.Formats;
using TextureStudio.Core.Games;
using TextureStudio.Core.Games.StardewValley;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace TextureStudio.Core.Tests;

/// <summary>The Stardew Valley plugin, and the sheet-stitching machinery it needed.
///
/// No game data is committed (none may be), so the fixtures here are synthetic: an XNB is built
/// byte by byte in its uncompressed form, and pack planning runs off a hand-written project. The
/// LZX path and the real catalogue are covered by a run against an actual install — see
/// <see cref="StardewArchive_SlicesRealContent"/>, which skips when there is none.</summary>
public class StardewTests
{
    /// <summary>A real Content folder, if this machine has one. Both known layouts are tried:
    /// the macOS app bundle buries it three levels deeper than everywhere else.</summary>
    private static readonly string? ContentPath = new[]
    {
        Environment.GetEnvironmentVariable("STARDEW_CONTENT"),
        Environment.ExpandEnvironmentVariables(
            "%HOME%/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/Resources/Content"),
        Environment.ExpandEnvironmentVariables(
            "%HOME%/.local/share/Steam/steamapps/common/Stardew Valley/Content"),
    }.FirstOrDefault(path => path is not null && Directory.Exists(path));

    // ---- catalogue ----

    [Fact]
    public void Sheets_ClaimTheFamiliesTheStudioSlices()
    {
        Assert.Equal(StardewSheets.Characters, StardewSheets.FamilyFor("Characters/Abigail"));
        Assert.Equal(StardewSheets.Portraits, StardewSheets.FamilyFor("Portraits/Abigail"));
        Assert.Equal(StardewSheets.Buildings, StardewSheets.FamilyFor("Buildings/Barn"));
        Assert.Equal(StardewSheets.TileSheets, StardewSheets.FamilyFor("Maps/spring_outdoorsTileSheet"));
    }

    [Fact]
    public void Sheets_RejectWhatIsNotWalkArt()
    {
        // Sub-directories of Characters are different beasts with their own frame sizes.
        Assert.Null(StardewSheets.FamilyFor("Characters/Monsters/Bat"));
        Assert.Null(StardewSheets.FamilyFor("Characters/Farmer/hats"));
        // Paint masks are colour-slot channels, not art.
        Assert.Null(StardewSheets.FamilyFor("Buildings/Big Shed_PaintMask"));
        // Tilesheets are named one by one, so an unlisted one stays out.
        Assert.Null(StardewSheets.FamilyFor("Maps/night_market_tilesheet_objects"));
        Assert.Null(StardewSheets.FamilyFor("Data/Characters"));
    }

    /// <summary>Stardew's own casing is inconsistent — "TileSheets/Craftables" sits beside
    /// "TileSheets/furniture" — and a case-sensitive match silently dropped Craftables from the
    /// catalogue. On a case-insensitive filesystem even a File.Exists check fails to catch it,
    /// so the guard lives here.</summary>
    [Fact]
    public void Sheets_MatchTileSheetNamesRegardlessOfCase()
    {
        Assert.Equal(StardewSheets.TileSheets, StardewSheets.FamilyFor("TileSheets/Craftables"));
        Assert.Equal(StardewSheets.TileSheets, StardewSheets.FamilyFor("TileSheets/craftables"));
    }

    [Fact]
    public void TileIds_RoundTripThroughTheirSheetAndFamily()
    {
        var key = StardewSheets.KeyFor("Characters/Abigail");
        Assert.Equal("ch-abigail", key);

        var id = StardewSheets.TileId(key, 7);
        Assert.Equal("ch-abigail.0007", id);
        Assert.Equal(key, StardewSheets.SheetKeyOf(id));
        Assert.Equal(StardewSheets.Characters, StardewSheets.FamilyOfTile(id));

        // A tilesheet's key keeps its directory, because the family sweeps no single one.
        Assert.Equal("ts-maps-spring-outdoorstilesheet",
            StardewSheets.KeyFor("Maps/spring_outdoorsTileSheet"));
    }

    /// <summary>KindOf has to answer from the id alone: the Pack CLI has project.json and
    /// nothing else.</summary>
    [Fact]
    public void KindOf_ReadsTheFamilyOffTheIdWithNoArchive()
    {
        var game = new StardewGame();
        Assert.Equal(TileKind.Cutout, game.KindOf("ch-abigail.0007"));
        Assert.Equal(TileKind.Cutout, game.KindOf("po-abigail.0003"));
        Assert.Equal(TileKind.Full, game.KindOf("ts-maps-spring-outdoorstilesheet.0142"));
    }

    // ---- cell sizes ----

    /// <summary>Cell size is a property of the sheet, not the game. Big craftables are 16x32 and
    /// were being halved by the family's 16x16; the villagers below are not on the 16x32 walk
    /// grid and were being skipped entirely.</summary>
    [Theory]
    [InlineData("TileSheets/Craftables", 16, 32)]
    [InlineData("Characters/Baby", 22, 16)]
    [InlineData("Characters/Dwarf", 16, 24)]
    [InlineData("Characters/Krobus", 16, 24)]
    [InlineData("Characters/robot", 35, 42)]
    [InlineData("Characters/Abigail", 16, 32)]   // the family default, unchanged
    [InlineData("Portraits/Abigail", 64, 64)]
    [InlineData("Maps/spring_outdoorsTileSheet", 16, 16)]
    public void CellFor_UsesTheSheetsOwnGrid(string asset, int width, int height)
    {
        var family = StardewSheets.FamilyFor(asset)!;
        Assert.Equal((width, height), StardewSheets.CellFor(asset, family));
    }

    /// <summary>A zero dimension means "one sprite", which is how a sheet with no grid at all
    /// stays a single tile rather than becoming none.</summary>
    [Fact]
    public void CellFor_TreatsGridlessSheetsAsOneSprite()
    {
        Assert.Equal((0, 0),
            StardewSheets.CellFor("Characters/Grandpa", StardewSheets.FamilyFor("Characters/Grandpa")!));
        Assert.Equal((0, 0),
            StardewSheets.CellFor("Buildings/Barn", StardewSheets.FamilyFor("Buildings/Barn")!));
    }

    /// <summary>Furniture pieces run from 16x16 to whole couches with their bounds in
    /// Data/Furniture, so no grid cuts it without splitting sprites.</summary>
    [Fact]
    public void Sheets_LeaveOutTheFurnitureSheetThatHasNoGrid()
    {
        Assert.Null(StardewSheets.FamilyFor("TileSheets/furniture"));
    }

    // ---- naming and grouping ----

    /// <summary>Every frame of a sheet shares one family, which is what makes the item layer
    /// collect them into a single item instead of 56 one-frame ones.</summary>
    [Fact]
    public void Metadata_GivesEveryFrameOfASheetTheSameFamilyAndName()
    {
        var metadata = new StardewMetadata();
        var edition = StardewGame.Standard;

        var families = Enumerable.Range(0, 56)
            .Select(cell => metadata.ActorFamily(edition, StardewSheets.TileId("ch-abigail", cell)))
            .Distinct()
            .ToList();
        Assert.Equal("ch-abigail", Assert.Single(families));

        var names = Enumerable.Range(0, 56)
            .Select(cell => metadata.Lookup(edition, StardewSheets.TileId("ch-abigail", cell))!.EngineName)
            .Distinct()
            .ToList();
        Assert.Equal("Abigail", Assert.Single(names));
    }

    /// <summary>The item layer is the thing that actually has to collapse, so assert on it
    /// rather than only on the family key it reads.</summary>
    [Fact]
    public void ItemLayer_CollapsesASheetIntoOneItem()
    {
        var metadata = new StardewMetadata();
        var keys = Enumerable.Range(0, 56).Select(c => StardewSheets.TileId("ch-abigail", c))
            .Concat(Enumerable.Range(0, 10).Select(c => StardewSheets.TileId("po-abigail", c)))
            .ToList();

        var items = ItemLayerBuilder.Build(
            keys, new Dictionary<string, TileMeta>(),
            key => metadata.ActorFamily(StardewGame.Standard, key));

        Assert.Equal(2, items.Count);   // the walk sheet and the portrait set, not 66 items
        Assert.Equal(56, items[0].TileKeys.Count);
        Assert.Equal(10, items[1].TileKeys.Count);
        Assert.All(items, item => Assert.True(item.IsAnimation));
    }

    [Fact]
    public void Metadata_NamesSheetsFromTheirAssetNotTheirDirectory()
    {
        var metadata = new StardewMetadata();
        var edition = StardewGame.Standard;

        Assert.Equal("Big Shed", metadata.Lookup(edition, "bl-big-shed.0000")!.EngineName);
        // A tilesheet key carries its directory ("maps-"); the name should not.
        Assert.Equal("Spring Outdoorstilesheet",
            metadata.Lookup(edition, "ts-maps-spring-outdoorstilesheet.0142")!.EngineName);
        Assert.Equal("Craftables", metadata.Lookup(edition, "ts-tilesheets-craftables.0000")!.EngineName);
    }

    /// <summary>Walk sheets are four frames to a row in a fixed facing order, so the label can
    /// say which; rows past the four directions are numbered rather than invented.</summary>
    [Fact]
    public void Metadata_LabelsWalkFramesByFacingAndStep()
    {
        var metadata = new StardewMetadata();
        var edition = StardewGame.Standard;

        Assert.Equal("down · step 1/4", metadata.Lookup(edition, "ch-abigail.0000")!.FrameLabel);
        Assert.Equal("right · step 4/4", metadata.Lookup(edition, "ch-abigail.0007")!.FrameLabel);
        Assert.Equal("row 6 · 1/4", metadata.Lookup(edition, "ch-abigail.0020")!.FrameLabel);
        Assert.Equal("frame 3", metadata.Lookup(edition, "po-abigail.0003")!.FrameLabel);
    }

    /// <summary>Nothing to fetch: the app skips the HTTP round trip when AssetPath is empty,
    /// so a provider that computes its answers must still report itself loaded.</summary>
    [Fact]
    public void Metadata_NeedsNoTable()
    {
        var metadata = new StardewMetadata();
        Assert.Equal("", metadata.AssetPath);
        metadata.Load([]);
        Assert.True(metadata.IsLoaded);
    }

    // ---- import groups ----

    [Fact]
    public void ImportGroups_FilterWhatGetsRead()
    {
        var game = new StardewGame();
        string[] listing =
        [
            "Content/Characters/Abigail.xnb",
            "Content/Portraits/Abigail.xnb",
            "Content/Buildings/Barn.xnb",
            "Content/Maps/spring_outdoorsTileSheet.xnb",
        ];

        Assert.Equal(4, game.AssetPathsFor(StardewGame.Standard, listing, []).Count);

        var portraitsOnly = game.AssetPathsFor(StardewGame.Standard, listing, ["po"]);
        Assert.Equal("Content/Portraits/Abigail.xnb", Assert.Single(portraitsOnly));

        var twoKinds = game.AssetPathsFor(StardewGame.Standard, listing, ["ch", "bl"]);
        Assert.Equal(2, twoKinds.Count);
    }

    [Fact]
    public void ImportGroups_CoverEveryFamilyAndBlakeStoneOffersNone()
    {
        Assert.Equal(
            StardewSheets.All.Select(family => family.Prefix).OrderBy(id => id),
            new StardewGame().ImportGroups.Select(group => group.Id).OrderBy(id => id));
        Assert.Empty(new Games.BlakeStone.BlakeStoneGame().ImportGroups);
    }

    // ---- pack planning ----

    /// <summary>The load-bearing behaviour of the whole plugin: a sheet is replaced whole, so
    /// every cell must be placed, and the cells nobody redrew have to come from the original art
    /// or they are transparent holes in game.</summary>
    [Fact]
    public void PlanPack_FillsEveryCellAndFallsBackToOriginals()
    {
        var game = new StardewGame();
        var project = new Project
        {
            GameId = StardewGame.GameId,
            SheetLayouts = new Dictionary<string, SheetLayout>
            {
                // 4 columns x 3 rows of 16x32 frames.
                ["ch-abigail"] = new("Characters/Abigail", 64, 96, 16, 32, 4),
            },
        };

        var plan = game.PlanPack(project, StardewGame.Standard, ["ch-abigail.0005"]);

        var entry = Assert.Single(plan.Entries);
        Assert.Equal("assets/Characters/Abigail.png", entry.Path);
        Assert.Equal(new PackSize(128, 192), entry.Canvas);   // 2x
        Assert.Equal(12, entry.Placements.Count);             // every cell, not just the redrawn one

        var redrawn = Assert.Single(entry.Placements, p => p.Source == PackSource.Redraw);
        Assert.Equal("ch-abigail.0005", redrawn.SourceTileKey);
        // Cell 5 is row 1, column 1 — at 2x that is (32, 64), 32x64 in size.
        Assert.Equal(new PackRect(32, 64, 32, 64), redrawn.Target);
        Assert.Equal(11, entry.Placements.Count(p => p.Source == PackSource.Original));
        Assert.Empty(plan.SkippedTileKeys);
    }

    [Fact]
    public void PlanPack_WritesNothingForSheetsNobodyDrewInto()
    {
        var game = new StardewGame();
        var project = new Project
        {
            SheetLayouts = new Dictionary<string, SheetLayout>
            {
                ["ch-abigail"] = new("Characters/Abigail", 64, 96, 16, 32, 4),
                ["ch-alex"] = new("Characters/Alex", 64, 96, 16, 32, 4),
            },
        };

        var plan = game.PlanPack(project, StardewGame.Standard, ["ch-alex.0000"]);

        Assert.Equal("assets/Characters/Alex.png", Assert.Single(plan.Entries).Path);
    }

    /// <summary>A workspace that knows a sheet's redraws but not its grid cannot stitch it. That
    /// is reported per tile rather than dropped, so the pack summary's "had no art" count means
    /// the same thing it does for every other game.</summary>
    [Fact]
    public void PlanPack_ReportsRedrawsWhoseSheetGridWasNeverRecorded()
    {
        var game = new StardewGame();
        var plan = game.PlanPack(new Project(), StardewGame.Standard, ["ch-abigail.0000", "ch-abigail.0001"]);

        Assert.Empty(plan.Entries);
        Assert.Equal(2, plan.SkippedTileKeys.Count);
    }

    [Fact]
    public void OpenArchive_RefusesASingleFileAndSaysWhy()
    {
        var game = new StardewGame();
        var error = Assert.Throws<InvalidDataException>(
            () => game.OpenArchive([new GameAssetFile("Characters/Abigail.xnb", [1, 2, 3])]));
        Assert.Contains("Grant the folder", error.Message);
    }

    // ---- stitching ----

    [Fact]
    public void PackComposer_StitchesPlacementsIntoOneCanvas()
    {
        var red = Solid(1, 1, 255, 0, 0);
        var blue = Solid(1, 1, 0, 0, 255);
        var entry = new PackEntry("sheet.png",
        [
            new PackPlacement("a", PackTransform.None, new PackRect(0, 0, 2, 2)),
            new PackPlacement("b", PackTransform.None, new PackRect(2, 0, 2, 2)),
        ], new PackSize(4, 2));

        var sheet = PackComposer.Compose(
            entry, (key, _) => key == "a" ? red : blue, DarkParams.Default);

        Assert.NotNull(sheet);
        Assert.Equal(4, sheet.Width);
        Assert.Equal(255, sheet.Pixels[sheet.Offset(0, 0)]);       // red on the left
        Assert.Equal(255, sheet.Pixels[sheet.Offset(3, 1) + 2]);   // blue on the right
    }

    /// <summary>Pixel art enlarged bilinearly is a blur, and the art being enlarged is exactly
    /// the tiles the user has not redrawn yet — so it would read as the tool smearing the game
    /// rather than as a placeholder.</summary>
    [Fact]
    public void PackComposer_EnlargesByWholeMultiplesWithoutBlurring()
    {
        var art = new RgbaImage(2, 1);
        Write(art, 0, 0, 0, 0, 0);
        Write(art, 1, 0, 255, 255, 255);

        var entry = new PackEntry("sheet.png",
            [new PackPlacement("a", PackTransform.None, new PackRect(0, 0, 8, 4))],
            new PackSize(8, 4));
        var sheet = PackComposer.Compose(entry, (_, _) => art, DarkParams.Default)!;

        // Every pixel is still pure black or pure white: nothing was interpolated across the edge.
        for (var x = 0; x < 8; x++)
        {
            var value = sheet.Pixels[sheet.Offset(x, 2)];
            Assert.True(value is 0 or 255, $"x={x} became {value}, so the edge was interpolated");
        }
    }

    [Fact]
    public void PackComposer_SkipsAFileWhoseArtIsAllMissing()
    {
        var entry = new PackEntry("sheet.png",
            [new PackPlacement("gone", PackTransform.None, new PackRect(0, 0, 2, 2))],
            new PackSize(2, 2));

        Assert.Null(PackComposer.Compose(entry, (_, _) => null, DarkParams.Default));
    }

    // ---- XNB container ----

    /// <summary>Uncompressed rather than LZX: nothing here can produce an LZX stream, and a
    /// committed compressed fixture would be game data. The compressed path is covered by the
    /// real-install test below.</summary>
    [Fact]
    public void XnbFile_ReadsAnUncompressedTextureAndUndoesPremultiplication()
    {
        // Half-alpha white, stored premultiplied as (128,128,128,128).
        var xnb = BuildUncompressedTextureXnb(1, 1, [128, 128, 128, 128]);

        var texture = XnbFile.ReadTexture(xnb, "test.xnb");

        Assert.Equal(1, texture.Image.Width);
        Assert.Equal(128, texture.Image.Pixels[3]);
        // 128 * 255 / 128 == 255: the colour comes back to full white.
        Assert.Equal(255, texture.Image.Pixels[0]);
        Assert.Equal((1, 1), XnbFile.ReadTextureSize(xnb, "test.xnb"));
    }

    [Fact]
    public void XnbFile_RejectsWhatIsNotATexture()
    {
        var error = Assert.Throws<InvalidDataException>(
            () => XnbFile.ReadTexture([0x42, 0x41, 0x44, 0, 0, 0, 0, 0, 0, 0], "bad.xnb"));
        Assert.Contains("not an XNB", error.Message);
    }

    // ---- against a real install, when there is one ----

    /// <summary>Slice a real Content folder and stitch it straight back. Slice and stitch have to
    /// be exact inverses or every pack is subtly wrong, and an off-by-one row in a 14-row walk
    /// sheet is not something a smaller check would catch.</summary>
    [Fact]
    public void StardewArchive_SlicesRealContent()
    {
        if (ContentPath is null)
        {
            return; // No game data on this machine.
        }
        var game = new StardewGame();
        var listing = Directory.GetFiles(ContentPath, "*", SearchOption.AllDirectories)
            .Select(path => "Content/" +
                Path.GetRelativePath(ContentPath, path).Replace(Path.DirectorySeparatorChar, '/'))
            .ToList();
        var files = game.AssetPathsFor(StardewGame.Standard, listing, [])
            .Select(path => new GameAssetFile(
                path, File.ReadAllBytes(Path.Combine(ContentPath, path["Content/".Length..]))))
            .ToList();

        var archive = (StardewArchive)game.OpenArchive(files);

        Assert.True(archive.Tiles.Count > 10_000, $"only {archive.Tiles.Count} tiles");
        Assert.Contains(archive.SheetLayouts, pair => pair.Key == "ch-abigail");

        var layout = archive.SheetLayouts["ch-abigail"];
        Assert.Equal(16, layout.CellWidth);
        Assert.Equal(32, layout.CellHeight);

        // Stitch every cell back at 1:1 and require the source sheet, byte for byte.
        var entry = new PackEntry(
            "round-trip.png",
            [.. Enumerable.Range(0, layout.CellCount).Select(cell => new PackPlacement(
                StardewSheets.TileId("ch-abigail", cell), PackTransform.None,
                layout.TargetOf(cell, 1), PackSource.Original))],
            new PackSize(layout.Width, layout.Height));
        var stitched = PackComposer.Compose(entry, (key, _) => archive.Decode(key), DarkParams.Default)!;

        var source = files.First(f => f.Path.EndsWith("/Characters/Abigail.xnb", StringComparison.Ordinal));
        var original = XnbFile.ReadTexture(source.Bytes, "Characters/Abigail").Image;
        Assert.Equal(original.Pixels, stitched.Pixels);
    }

    // ---- fixtures ----

    private static RgbaImage Solid(int width, int height, byte r, byte g, byte b)
    {
        var image = new RgbaImage(width, height);
        image.Fill(r, g, b);
        return image;
    }

    private static void Write(RgbaImage image, int x, int y, byte r, byte g, byte b)
    {
        var offset = image.Offset(x, y);
        image.Pixels[offset] = r;
        image.Pixels[offset + 1] = g;
        image.Pixels[offset + 2] = b;
        image.Pixels[offset + 3] = 255;
    }

    /// <summary>An XNB carrying one Texture2D, uncompressed — header, type-reader manifest,
    /// surface format, dimensions, one mip.</summary>
    private static byte[] BuildUncompressedTextureXnb(int width, int height, byte[] pixels)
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
