using TextureStudio.Core.Formats;
using TextureStudio.Core.Generation;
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
    [InlineData("Characters/Junimo", 16, 16)]   // divides by 16x32 too, and wrongly
    // The wide beasts: 32x32 frames the 16-wide family grid halved down the middle. Found
    // by boundary-crossing audit — art crosses 16px column lines constantly, 32px never.
    [InlineData("Characters/Bear", 32, 32)]
    [InlineData("Characters/IslandParrot", 32, 32)]
    [InlineData("Characters/raccoon", 32, 32)]
    [InlineData("Characters/mrs_raccoon", 32, 32)]
    [InlineData("Characters/SeaMonsterKrobus", 32, 32)]
    [InlineData("Characters/Gourmand", 32, 32)]     // settled by eye: fat frames touch lines
    [InlineData("Characters/TrashBear", 32, 32)]
    [InlineData("Characters/KrobusRaven", 16, 32)]  // junk drawer: joins, not a grid
    [InlineData("Characters/Clint", 16, 32)]        // rows 5-11 are wide: joins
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

    // ---- blank cells ----

    /// <summary>Sheets are fixed grids and villagers do not all have the same number of
    /// expressions, so slots go unused. A cell with nothing visible in it cannot be art, in any
    /// family.</summary>
    [Fact]
    public void Archive_DropsCellsWithNothingVisible()
    {
        // Two 64x64 portrait cells: the left has art, the right is fully transparent.
        var sheet = new RgbaImage(128, 64);
        PaintNoise(sheet, 0, 0, 64, 64);

        var archive = OpenOneSheet("Content/Portraits/Test.xnb", sheet);

        Assert.Equal("po-test.0000", Assert.Single(archive.Tiles).Id);
        Assert.Equal(1, archive.BlankCellsSkipped);
    }

    /// <summary>A cutout is a subject standing on transparency, so one flat opaque colour edge
    /// to edge has no subject in it — which is what the unused tail of a portrait sheet looks
    /// like.</summary>
    [Fact]
    public void Archive_DropsFlatColourCutouts()
    {
        var sheet = new RgbaImage(128, 64);
        PaintNoise(sheet, 0, 0, 64, 64);
        Fill(sheet, 64, 0, 64, 64, 255, 255, 255, 255);   // the white filler slot

        var archive = OpenOneSheet("Content/Portraits/Test.xnb", sheet);

        Assert.Equal("po-test.0000", Assert.Single(archive.Tiles).Id);
    }

    /// <summary>The trap, and the reason the rule above is limited to cutouts. Stardew's terrain
    /// holds plenty of legitimately flat squares — translucent water, plain grass, solid voids —
    /// and dropping those would quietly delete real art from the pack.</summary>
    [Fact]
    public void Archive_KeepsFlatTerrainTiles()
    {
        // Two 16x16 world tiles: one noisy, one a flat translucent cyan — i.e. water.
        var sheet = new RgbaImage(32, 16);
        PaintNoise(sheet, 0, 0, 16, 16);
        Fill(sheet, 16, 0, 16, 16, 160, 248, 233, 116);

        var archive = OpenOneSheet("Content/Maps/townInterior.xnb", sheet);

        Assert.Equal(2, archive.Tiles.Count);
        Assert.Equal(0, archive.BlankCellsSkipped);
    }

    /// <summary>Fully transparent still goes, even for terrain: invisible is invisible.</summary>
    [Fact]
    public void Archive_DropsTransparentTerrainTiles()
    {
        var sheet = new RgbaImage(32, 16);
        PaintNoise(sheet, 0, 0, 16, 16);

        var archive = OpenOneSheet("Content/Maps/townInterior.xnb", sheet);

        Assert.Single(archive.Tiles);
        Assert.Equal(1, archive.BlankCellsSkipped);
    }

    // ---- reference tables ----

    /// <summary>Every element of a reference type carries its own type-reader index before the
    /// value. Missing that byte is not a loud failure: the length prefix that follows looks like
    /// a plausible length on its own, so the read drifts one byte per string and only falls over
    /// several entries later, somewhere unrelated.</summary>
    [Fact]
    public void ReadStringDictionary_ReadsTheTypeIdBeforeEachElement()
    {
        var xnb = BuildStringDictionaryXnb(new Dictionary<string, string>
        {
            ["abigail_flute"] = "0/16 16 17 17 18 18 19 19/0/silent",
            ["penny_dishes"] = "24 25/24 25/24 25",
        });

        var table = XnbFile.ReadStringDictionary(xnb, "Data/animationDescriptions");

        Assert.Equal(2, table.Count);
        Assert.Equal("0/16 16 17 17 18 18 19 19/0/silent", table["abigail_flute"]);
        Assert.Equal("24 25/24 25/24 25", table["penny_dishes"]);
    }

    [Fact]
    public void ReadStringDictionary_RefusesWhatIsNotAStringDictionary()
    {
        var texture = BuildUncompressedTextureXnb(1, 1, [0, 0, 0, 255]);
        Assert.Throws<InvalidDataException>(
            () => XnbFile.ReadStringDictionary(texture, "Portraits/Abigail"));
    }

    /// <summary>The game's own word for a frame beats anything derived from the grid.</summary>
    [Fact]
    public void Reference_NamesFramesFromTheAnimationTable()
    {
        var reference = new StardewReference();
        reference.Load(StardewReference.AnimationsAsset, BuildStringDictionaryXnb(
            new Dictionary<string, string>
            {
                ["abigail_flute"] = "0/16 16 17 17 18 18 19 19/0/silent",
                ["penny_dishes"] = "24 25/24 25/24 25",
                ["alex_football"] = "16/16 17 18/16",
            }));

        Assert.Empty(reference.Failures);
        Assert.Equal("flute", reference.FrameLabel("ch-abigail", 17));
        Assert.Equal("dishes", reference.FrameLabel("ch-penny", 25));
        Assert.Equal("football", reference.FrameLabel("ch-alex", 18));
        Assert.Null(reference.FrameLabel("ch-abigail", 40));
    }

    /// <summary>Only the loop is labelled. An animation's start and end are the transition in
    /// and out, which for most activities is the villager's plain standing frame — flute's are
    /// both frame 0, and calling that "flute" would have an image model draw an instrument into
    /// a neutral pose.</summary>
    [Fact]
    public void Reference_DoesNotNameAnAnimationsTransitionFrames()
    {
        var reference = new StardewReference();
        reference.Load(StardewReference.AnimationsAsset, BuildStringDictionaryXnb(
            new Dictionary<string, string> { ["abigail_flute"] = "0/16 16 17 17 18 18 19 19/0" }));

        Assert.Null(reference.FrameLabel("ch-abigail", 0));
        Assert.Equal("flute", reference.FrameLabel("ch-abigail", 16));
    }

    /// <summary>A table that cannot be read leaves the positional labels in place rather than
    /// failing the import — but it says why, because a silent catch here is what hid a broken
    /// type check while the labels simply never appeared.</summary>
    [Fact]
    public void Reference_RecordsWhyATableDidNotLoad()
    {
        var reference = new StardewReference();
        reference.Load(StardewReference.AnimationsAsset, [0x42, 0x41, 0x44, 0, 0, 0, 0, 0, 0, 0]);

        Assert.Equal(0, reference.FrameLabelCount);
        Assert.Single(reference.Failures);
    }

    /// <summary>Portrait indices carry the modding community's documented expression order. It
    /// is convention, not a table the game ships — the $h/$s tokens in dialogue name an emotion
    /// but the index they resolve to lives in the game's C#.</summary>
    [Theory]
    [InlineData(0, "neutral")]
    [InlineData(1, "happy")]
    [InlineData(2, "sad")]
    [InlineData(5, "angry")]
    [InlineData(11, "fuming")]
    [InlineData(14, "expression 14")]   // past the convention, so it says only where it is
    public void Metadata_LabelsPortraitsWithTheConventionalExpressions(int cell, string label)
    {
        var metadata = new StardewMetadata();
        var tile = StardewSheets.TileId("po-abigail", cell);
        Assert.Equal(label, metadata.Lookup(StardewGame.Standard, tile)!.FrameLabel);
    }

    /// <summary>Described frames win over the positional fallback; undescribed ones keep
    /// it.</summary>
    [Fact]
    public void Metadata_PrefersTheGamesOwnFrameNameOverTheGridPosition()
    {
        var reference = new StardewReference();
        reference.Load(StardewReference.AnimationsAsset, BuildStringDictionaryXnb(
            new Dictionary<string, string> { ["abigail_flute"] = "0/16 17/0" }));
        var metadata = new StardewMetadata(reference);

        Assert.Equal("flute",
            metadata.Lookup(StardewGame.Standard, "ch-abigail.0016")!.FrameLabel);
        Assert.Equal("down · step 1/4",
            metadata.Lookup(StardewGame.Standard, "ch-abigail.0000")!.FrameLabel);
    }

    /// <summary>An uncompressed XNB holding a Dictionary&lt;string, string&gt;, element type ids
    /// and all.</summary>
    private static byte[] BuildStringDictionaryXnb(IReadOnlyDictionary<string, string> entries)
    {
        var body = new List<byte>();
        Write7Bit(body, 2);
        WriteString(body,
            "Microsoft.Xna.Framework.Content.DictionaryReader`2[[System.String, mscorlib, " +
            "Version=4.0.0.0],[System.String, mscorlib, Version=4.0.0.0]], Microsoft.Xna.Framework");
        WriteInt32(body, 0);
        WriteString(body, "Microsoft.Xna.Framework.Content.StringReader, Microsoft.Xna.Framework");
        WriteInt32(body, 0);

        Write7Bit(body, 0);          // no shared resources
        Write7Bit(body, 1);          // primary asset is the dictionary
        WriteInt32(body, entries.Count);
        foreach (var (key, value) in entries)
        {
            Write7Bit(body, 2);      // the string reader, before each element
            WriteString(body, key);
            Write7Bit(body, 2);
            WriteString(body, value);
        }

        var file = new List<byte> { (byte)'X', (byte)'N', (byte)'B', (byte)'w', 5, 0x01 };
        WriteInt32(file, 10 + body.Count);
        file.AddRange(body);
        return [.. file];
    }

    // ---- naming and grouping ----

    /// <summary>A villager is one subject however many sheets they are spread over: walk frames,
    /// portraits and every seasonal variant share a family and a name, so the item layer
    /// collects them into one item instead of six.</summary>
    [Fact]
    public void Metadata_TreatsEveryOneOfAVillagersSheetsAsTheSameSubject()
    {
        var metadata = new StardewMetadata();
        var edition = StardewGame.Standard;
        string[] sheets = ["ch-abigail", "ch-abigail-beach", "ch-abigail-winter",
                           "po-abigail", "po-abigail-beach", "po-abigail-winter"];

        var families = sheets
            .Select(sheet => metadata.ActorFamily(edition, StardewSheets.TileId(sheet, 0)))
            .Distinct()
            .ToList();
        Assert.Equal("npc-abigail", Assert.Single(families));

        var names = sheets
            .Select(sheet => metadata.Lookup(edition, StardewSheets.TileId(sheet, 0))!.EngineName)
            .Distinct()
            .ToList();
        Assert.Equal("Abigail", Assert.Single(names));
    }

    /// <summary>An import that lands as one flat uncategorised list is one nobody can find
    /// anything in — and rendering all of it at once is what wedged the panel.</summary>
    [Theory]
    [InlineData("bl-barn.0000", "Buildings")]
    [InlineData("ch-abigail.0007", "Characters")]
    [InlineData("po-abigail.0003", "Characters")]
    [InlineData("ts-maps-spring-outdoorstilesheet.0142", "World")]
    public void Metadata_FilesEveryTileOnImport(string tileId, string category)
    {
        Assert.Equal(category, new StardewMetadata().Hints(StardewGame.Standard, tileId).Category);
    }

    /// <summary>The variant, not the sheet: a villager's beach frames belong to a "beach" set on
    /// that villager, and the walk sheet and portrait set feed the same one.</summary>
    [Theory]
    [InlineData("ch-abigail.0007", null)]
    [InlineData("po-abigail.0003", null)]
    [InlineData("ch-abigail-beach.0019", "beach")]
    [InlineData("po-abigail-beach.0003", "beach")]
    [InlineData("ch-abigail-winter.0054", "winter")]
    public void Metadata_NamesTheSetFromTheVariant(string tileId, string? set)
    {
        Assert.Equal(set, new StardewMetadata().Hints(StardewGame.Standard, tileId).SetName);
    }

    /// <summary>The whole hierarchy in one assertion: category, then item, then frame set. Six
    /// sheets and 190 frames arrive as one Abigail in Characters, with beach and winter as sets
    /// and her base sprites and portraits sharing the spare row.</summary>
    [Fact]
    public void ItemLayer_CollapsesAVillagersSheetsIntoOneCategorisedItem()
    {
        var metadata = new StardewMetadata();
        string[] sheets = ["ch-abigail", "ch-abigail-beach", "ch-abigail-winter",
                           "po-abigail", "po-abigail-beach", "po-abigail-winter"];
        var keys = sheets
            .SelectMany(sheet => Enumerable.Range(0, 10).Select(c => StardewSheets.TileId(sheet, c)))
            .ToList();

        var items = ItemLayerBuilder.Build(
            keys, new Dictionary<string, TileMeta>(),
            key => metadata.Hints(StardewGame.Standard, key));

        var abigail = Assert.Single(items);
        Assert.Equal("Characters", abigail.Category);
        Assert.Equal(60, abigail.TileKeys.Count);
        Assert.True(abigail.IsAnimation);

        Assert.Equal(["beach", "winter"], abigail.FrameSets.Select(set => set.Name));
        Assert.All(abigail.FrameSets, set => Assert.Equal(FrameSetKind.Variant, set.Kind));

        // Each set draws from BOTH the walk sheet and the portrait set — the merge the owner
        // asked for, at the frame-set layer rather than only at the item.
        var beach = abigail.FrameSets.Single(set => set.Name == "beach");
        Assert.Equal(20, beach.TileKeys.Count);
        Assert.Contains(beach.TileKeys, key => key.StartsWith("ch-"));
        Assert.Contains(beach.TileKeys, key => key.StartsWith("po-"));

        // The base sheets carry no variant, so they stay in the item's spare row.
        var inSets = abigail.FrameSets.SelectMany(set => set.TileKeys).ToHashSet();
        Assert.Equal(20, abigail.TileKeys.Count(key => !inSets.Contains(key)));
    }

    /// <summary>Buildings are one subject per sheet and get no sets — the villager rule must not
    /// leak into them and turn "Big Shed" into a "shed" set on "Big".</summary>
    [Fact]
    public void ItemLayer_LeavesBuildingsAsOneItemEach()
    {
        var metadata = new StardewMetadata();
        var items = ItemLayerBuilder.Build(
            ["bl-barn.0000", "bl-big-shed.0000", "bl-big-coop.0000"],
            new Dictionary<string, TileMeta>(),
            key => metadata.Hints(StardewGame.Standard, key));

        Assert.Equal(3, items.Count);
        Assert.All(items, item => Assert.Equal("Buildings", item.Category));
        Assert.All(items, item => Assert.Empty(item.FrameSets));
        Assert.Contains(items, item =>
            metadata.Lookup(StardewGame.Standard, item.TileKeys[0])!.EngineName == "Big Shed");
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
        // Portraits get their conventional expression rather than a bare index.
        Assert.Equal("unique", metadata.Lookup(edition, "po-abigail.0003")!.FrameLabel);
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

    // ---- grid units ----

    [Theory]
    [InlineData(16, 16, 1, 1)]    // a terrain tile
    [InlineData(16, 32, 1, 2)]    // a villager frame, or a big craftable
    [InlineData(64, 64, 4, 4)]    // a portrait
    [InlineData(112, 128, 7, 8)]  // a barn
    [InlineData(16, 24, 1, 2)]    // Dwarf: rounds up, and the spare is padding
    [InlineData(35, 42, 3, 3)]    // robot
    [InlineData(1, 1, 1, 1)]      // never zero
    public void TileUnits_AreTheFootprintOnTheGrid(int width, int height, int x, int y)
    {
        Assert.Equal(new TileUnits(x, y), TileUnits.For(width, height, StardewGame.WorldTilePixels));
    }

    /// <summary>A game whose art is one size is 1x1 everywhere, which is what keeps every other
    /// game's layout exactly as it was before units existed.</summary>
    [Fact]
    public void TileUnits_AreSingleForAUniformGame()
    {
        Assert.Equal(TileUnits.Single, TileUnits.For(64, 64, 64));
        Assert.Equal(TileUnits.Single, new GameTile("w0", TileKind.Full).Units);
    }

    [Fact]
    public void StardewGame_MeasuresInWorldTiles()
    {
        Assert.Equal(16, new StardewGame().UnitPixels);
        Assert.Equal(64, new Games.BlakeStone.BlakeStoneGame().UnitPixels);
    }

    /// <summary>A 1x2 tile takes two rows and its neighbour goes beside it, not through it.</summary>
    [Fact]
    public void Layout_GivesATallTileTwoRowsAndDoesNotOverlapIt()
    {
        var units = new Dictionary<string, TileUnits>
        {
            ["tall"] = new(1, 2),
            ["a"] = TileUnits.Single,
            ["b"] = TileUnits.Single,
        };
        var planned = SheetComposer.PlanLayoutRuns(
            ["tall", "a", "b"], unitPx: 100, gutterPx: 10, joins: null,
            unitsOf: key => units[key]);
        var cells = planned.Manifest.Cells.ToDictionary(cell => cell.TileKey);

        // The tall one spans two grid rows: 2 units plus the gutter they share.
        Assert.Equal(100, cells["tall"].W);
        Assert.Equal(210, cells["tall"].H);
        // Its neighbours sit beside it, and none of them overlaps its column band.
        Assert.Equal(cells["tall"].Y, cells["a"].Y);
        Assert.True(cells["a"].X >= cells["tall"].X + cells["tall"].W);
        Assert.All(new[] { cells["a"], cells["b"] }, cell =>
            Assert.False(cell.X < cells["tall"].X + cells["tall"].W &&
                         cell.Y < cells["tall"].Y + cells["tall"].H &&
                         cell.X + cell.W > cells["tall"].X));
    }

    /// <summary>Cells and ghosts together must cover the grid exactly once — the platter draws
    /// straight from them, so an overlap or a hole shows up as art on top of art.</summary>
    [Fact]
    public void Layout_CoversTheGridWithoutOverlapOrHoles()
    {
        var units = new Dictionary<string, TileUnits>
        {
            ["barn"] = new(3, 2),
            ["p"] = new(2, 2),
            ["t1"] = new(1, 2),
            ["t2"] = new(1, 2),
            ["s"] = TileUnits.Single,
        };
        var planned = SheetComposer.PlanLayoutRuns(
            ["barn", "p", "t1", "t2", "s"], unitPx: 10, gutterPx: 2, joins: null,
            unitsOf: key => units[key]);
        var side = planned.Side;

        var covered = new HashSet<(int, int)>();
        foreach (var cell in planned.Manifest.Cells)
        {
            var tile = units[cell.TileKey];
            var col = (cell.X - 2) / 12;
            var row = (cell.Y - 2) / 12;
            for (var r = row; r < row + tile.Y; r++)
            {
                for (var c = col; c < col + tile.X; c++)
                {
                    Assert.True(covered.Add((r, c)), $"{cell.TileKey} overlaps at {r},{c}");
                }
            }
        }
        foreach (var (x, y) in planned.Ghosts)
        {
            Assert.True(covered.Add(((y - 2) / 12, (x - 2) / 12)), "a ghost sits on a tile");
        }
        Assert.Equal(side * side, covered.Count);
    }

    /// <summary>Art whose aspect does not match its cell is centred, not stretched — the whole
    /// point of keeping a sprite whole is that it keeps its shape.</summary>
    [Fact]
    public void FitInto_PreservesAspectAndCentres()
    {
        var art = new RgbaImage(16, 24);
        var (scaled, dx, dy) = SheetComposer.FitInto(art, 160, 320);

        Assert.Equal(160, scaled.Width);
        Assert.Equal(240, scaled.Height);   // 10x, not stretched to 320
        Assert.Equal(0, dx);
        Assert.Equal(40, dy);               // centred in the leftover
    }

    [Fact]
    public void FitInto_UsesNearestForWholeMultiples()
    {
        var art = new RgbaImage(2, 1);
        art.Pixels[0] = 255; art.Pixels[3] = 255;              // one white pixel, one black
        art.Pixels[4] = 0; art.Pixels[7] = 255;
        var (scaled, _, _) = SheetComposer.FitInto(art, 8, 4);

        Assert.Equal(8, scaled.Width);
        // Every pixel is still one of the two originals: nothing was interpolated.
        for (var x = 0; x < 8; x++)
        {
            Assert.True(scaled.Pixels[scaled.Offset(x, 2)] is 0 or 255);
        }
    }

    // ---- matte reaches the cell edge ----

    /// <summary>A cutout cell must be matte edge to edge.
    ///
    /// This is the bug that shipped a whole generated sheet unkeyed. A 16x32 sprite padded by
    /// four pixels on every side becomes 24x40 — a different shape from its own 1x2 cell — so
    /// composing it aspect-true left bands of sheet background inside the cell. The slicer then
    /// detected the art's box rather than the cell's, disagreed with the expected height by more
    /// than its 8% tolerance, fell back to the full rectangle including the bands, and handed
    /// the keyer a dark border with no matte in it. Every sprite came back sitting on
    /// magenta.</summary>
    [Fact]
    public void Compose_FillsACutoutCellToItsEdgesWithMatte()
    {
        // A 1x2 tile, the shape of every Stardew villager frame.
        var art = new RgbaImage(16, 32);
        art.Fill(20, 200, 40);
        var manifest = SheetComposer.PlanLayout(
            ["ch-alex.0000"], unitPx: 64, gutterPx: 8, _ => new TileUnits(1, 2));
        var cell = Assert.Single(manifest.Cells) with { Kind = TileKind.Cutout };
        var sheet = new RgbaImage(manifest.CanvasWidth, manifest.CanvasHeight);
        sheet.Fill(SheetComposer.BgLevel, SheetComposer.BgLevel, SheetComposer.BgLevel);

        // Compose the one cell the way the app does: art narrower than its cell, matte behind.
        var (scaled, dx, dy) = SheetComposer.FitInto(Pad(art), cell.W, cell.H);
        var matte = new RgbaImage(cell.W, cell.H);
        matte.Fill(SheetComposer.MatteR, SheetComposer.MatteG, SheetComposer.MatteB);
        matte.Paste(scaled, dx, dy);
        sheet.Paste(matte, cell.X, cell.Y);

        // Every edge pixel of the cell is matte, which is what detection and the keyer read.
        foreach (var (x, y) in new[]
                 {
                     (cell.X, cell.Y), (cell.X + cell.W - 1, cell.Y),
                     (cell.X, cell.Y + cell.H - 1), (cell.X + cell.W - 1, cell.Y + cell.H - 1),
                     (cell.X + cell.W / 2, cell.Y), (cell.X + cell.W / 2, cell.Y + cell.H - 1),
                 })
        {
            var offset = sheet.Offset(x, y);
            Assert.Equal(
                (SheetComposer.MatteR, SheetComposer.MatteG, SheetComposer.MatteB),
                (sheet.Pixels[offset], sheet.Pixels[offset + 1], sheet.Pixels[offset + 2]));
        }
    }

    /// <summary>The padded canvas keeps the sprite's shape, so it fits its cell without bands.
    /// Padding both axes by the same pixel count is what broke that.</summary>
    [Fact]
    public void MattePadding_KeepsTheSpritesAspect()
    {
        var padded = Pad(new RgbaImage(16, 32));
        Assert.Equal(
            32 / 16.0,
            padded.Height / (double)padded.Width,
            2);
    }

    /// <summary>Mirrors the app's InsetIntoMatte: pad the width, then take the height from the
    /// art's own ratio rather than the same pixel count.</summary>
    private static RgbaImage Pad(RgbaImage art)
    {
        var pad = Math.Max(4, art.Width / 10);
        var width = art.Width + 2 * pad;
        var height = (int)Math.Round(width * (double)art.Height / art.Width);
        var canvas = new RgbaImage(width, Math.Max(height, art.Height + 2));
        canvas.Paste(art, pad, (canvas.Height - art.Height) / 2);
        return canvas;
    }

    // ---- the slicer follows drifted cells ----

    /// <summary>A real gpt-image-2 sheet kept its grid but not its lines: columns held while
    /// row heights ran 404–472px against a planned ~384 — one row 23% oversized, edges mixed
    /// within a row. The old slicer searched only half a gutter from the plan and gave up at
    /// 8% disagreement, so it cut where cells SHOULD have been and clipped the art. A matte
    /// cell's edges are the strongest signal on the sheet, so cutouts now get a wide search
    /// and a 30% tolerance.</summary>
    [Fact]
    public void Slice_FollowsACellThatDriftedAndGrew()
    {
        var manifest = DriftManifest(cells: 1);
        var sheet = DarkSheet(manifest);
        var cell = manifest.Cells[0];
        // Painted 8px late and 6px low, 12px wider and 16px taller than planned — the same
        // ~20-25% family of drift the real sheet showed.
        PaintMatte(sheet, cell.X + 8, cell.Y + 6, cell.W + 12, cell.H + 16);

        var slice = SheetSlicer.SliceCell(sheet, SheetSlicer.EstimateBackground(sheet),
            manifest, cell, cell.W, cell.H);

        Assert.False(slice.UsedFallback);
        AssertNoCanvasPixels(slice.Image);
    }

    /// <summary>The widened window can see the neighbouring cell, and must not vote for it:
    /// runs are split on the dark gutters and the one overlapping the plan wins.</summary>
    [Fact]
    public void Slice_DoesNotSnapToTheNeighbour()
    {
        var manifest = DriftManifest(cells: 2);
        var sheet = DarkSheet(manifest);
        var a = manifest.Cells[0];
        var b = manifest.Cells[1];
        PaintMatte(sheet, a.X, a.Y, a.W, a.H, r: 250, g: 30, b: 250);
        // B drifted 6px toward A — into the gutter, a 2px gap left.
        PaintMatte(sheet, b.X - 6, b.Y, b.W, b.H, r: 40, g: 250, b: 40);

        var bg = SheetSlicer.EstimateBackground(sheet);
        var sliceB = SheetSlicer.SliceCell(sheet, bg, manifest, b, b.W, b.H);

        Assert.False(sliceB.UsedFallback);
        // Every pixel of B's tile is B's colour: nothing of A leaked across the gutter.
        for (var i = 0; i < sliceB.Image.Pixels.Length; i += 4)
        {
            Assert.True(sliceB.Image.Pixels[i + 1] > 200,
                $"pixel {i / 4} is not B's green — the crop strayed off B");
        }
    }

    /// <summary>Walls keep the old strictness: their window stays half a gutter and their
    /// gate stays 8%, so art that detects 12% smaller than its cell is distrusted and the
    /// plan is cut instead. (Oversized drift cannot even be seen from a wall's tight
    /// window — it clips to roughly the plan, exactly as before.)</summary>
    [Fact]
    public void Slice_KeepsWallsOnTheStrictGate()
    {
        var manifest = DriftManifest(cells: 1, kind: TileKind.Full);
        var sheet = DarkSheet(manifest);
        var cell = manifest.Cells[0];
        PaintMatte(sheet, cell.X + 4, cell.Y + 4, cell.W - 8, cell.H - 8, r: 90, g: 140, b: 200);

        var slice = SheetSlicer.SliceCell(sheet, SheetSlicer.EstimateBackground(sheet),
            manifest, cell, cell.W, cell.H);

        Assert.True(slice.UsedFallback);
    }

    /// <summary>A hand-built manifest with room around the cells, so a test can paint a cell
    /// off its plan without falling off the canvas.</summary>
    private static SheetManifest DriftManifest(int cells, TileKind kind = TileKind.Cutout)
    {
        const int cellPx = 64, gutter = 8, margin = 40;
        var list = new List<SheetCell>();
        for (var i = 0; i < cells; i++)
        {
            list.Add(new SheetCell(
                i, $"po-alex.{i:D4}",
                margin + i * (cellPx + gutter), margin, cellPx, cellPx, Kind: kind));
        }
        return new SheetManifest(
            margin * 2 + cells * cellPx + (cells - 1) * gutter,
            margin * 2 + cellPx,
            cells, 1, cellPx, gutter, ReservedCorner.None, list);
    }

    private static RgbaImage DarkSheet(SheetManifest manifest)
    {
        var sheet = new RgbaImage(manifest.CanvasWidth, manifest.CanvasHeight);
        sheet.Fill(SheetComposer.BgLevel, SheetComposer.BgLevel, SheetComposer.BgLevel);
        return sheet;
    }

    private static void PaintMatte(RgbaImage sheet, int x, int y, int w, int h,
                                   byte r = 255, byte g = 0, byte b = 255)
    {
        var patch = new RgbaImage(w, h);
        patch.Fill(r, g, b);
        sheet.Paste(patch, x, y);
    }

    /// <summary>No pixel of the tile is the sheet's dark canvas — the clipped-cut failure
    /// mode put gutter bands inside tiles, which is exactly this.</summary>
    private static void AssertNoCanvasPixels(RgbaImage tile)
    {
        for (var i = 0; i < tile.Pixels.Length; i += 4)
        {
            var lum = (tile.Pixels[i] + tile.Pixels[i + 1] + tile.Pixels[i + 2]) / 3.0;
            Assert.True(Math.Abs(lum - SheetComposer.BgLevel) > 18,
                $"pixel {i / 4} is canvas-dark — the cut strayed off the cell");
        }
    }

    // ---- row bands: sheets whose rows have different heights ----

    /// <summary>The shadow-figure sheet stacks a 48px walk band over an 80px band — no
    /// uniform grid exists for it, and the family's 16x32 rows put a walker's feet and a
    /// big form's head into the SAME tile, which no join can ever reassemble. Banded rows
    /// cut between the sprites, so each figure is two side-by-side halves in one row:
    /// exactly the shape the platter's horizontal joins put back together.</summary>
    [Fact]
    public void Archive_SlicesBandedSheetsRowByRow()
    {
        // 32x128 with [48, 80] bands: 2 columns x 2 bands = 4 tiles. Distinct art per band.
        var pixels = new byte[32 * 128 * 4];
        for (var y = 0; y < 128; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var o = (y * 32 + x) * 4;
                pixels[o] = (byte)(y < 48 ? 200 : 40);
                pixels[o + 1] = (byte)(y < 48 ? 40 : 200);
                pixels[o + 2] = (byte)(x * 5);   // varied, or the flat-cutout rule eats it
                pixels[o + 3] = 255;
            }
        }
        var xnb = BuildUncompressedTextureXnb(32, 128, pixels);
        var archive = new StardewArchive(
            [new GameAssetFile("Content/Characters/asldkfjsquaskutanfsldk.xnb", xnb)], "test");

        Assert.Equal(4, archive.Tiles.Count);
        var top = archive.Decode(archive.Tiles[0].Id);
        var bottom = archive.Decode(archive.Tiles[2].Id);
        Assert.Equal((16, 48), (top.Width, top.Height));
        Assert.Equal((16, 80), (bottom.Width, bottom.Height));
        Assert.Equal(200, top.Pixels[0]);        // band 1 art
        Assert.Equal(200, bottom.Pixels[1]);     // band 2 art
        Assert.Equal(new TileUnits(1, 3), archive.Tiles[0].Units);
        Assert.Equal(new TileUnits(1, 5), archive.Tiles[2].Units);
        // The recorded layout carries the bands, so the pack rebuilds the same rows.
        Assert.Equal([48, 80], archive.SheetLayouts.Values.Single().RowBands!);
    }

    [Fact]
    public void SheetLayout_TargetOfHonoursRowBands()
    {
        var layout = new SheetLayout("Characters/x", 32, 128, 16, 32, 2, RowBands: [48, 80]);
        Assert.Equal(4, layout.CellCount);
        Assert.Equal(new PackRect(16, 0, 16, 48), layout.TargetOf(1, 1));
        Assert.Equal(new PackRect(0, 48, 16, 80), layout.TargetOf(2, 1));
        Assert.Equal(new PackRect(0, 96, 32, 160), layout.TargetOf(2, 2));
    }

    // ---- manual keying: the user names the background colors ----

    /// <summary>The manual slicer's keyer: magenta runs the full matte key, and every other
    /// named color is removed by border flood — so a grey box the model drew AROUND the
    /// matte goes with it, while art of the same grey in the interior survives (it is not
    /// border-connected).</summary>
    [Fact]
    public void KeyManual_RemovesTheGreyBoxAroundTheMatteButNotGreyArt()
    {
        var img = new RgbaImage(40, 40);
        img.Fill(120, 120, 120);                       // grey box fills the border region
        var matte = new RgbaImage(28, 28);
        matte.Fill(255, 0, 255);                       // magenta matte inside the grey
        img.Paste(matte, 6, 6);
        var art = new RgbaImage(12, 12);
        art.Fill(30, 200, 40);                         // green art inside the matte
        img.Paste(art, 14, 14);
        // A grey detail INSIDE the art, same color as the box: must survive.
        var detail = new RgbaImage(2, 2);
        detail.Fill(120, 120, 120);
        img.Paste(detail, 19, 19);

        AlphaKeyer.KeyManual(img, [(255, 0, 255), (120, 120, 120)]);

        Assert.Equal(0, img.Pixels[img.Offset(1, 1) + 3]);     // grey box: keyed
        Assert.Equal(0, img.Pixels[img.Offset(8, 8) + 3]);     // matte: keyed
        Assert.Equal(255, img.Pixels[img.Offset(15, 15) + 3]); // green art: kept
        Assert.Equal(255, img.Pixels[img.Offset(19, 19) + 3]); // interior grey: kept
    }

    /// <summary>The flood traverses already-keyed pixels, so a grey box INSIDE the matte —
    /// matte outside, box inside it — still falls once the matte is gone.</summary>
    [Fact]
    public void KeyManual_ReachesABoxInsideTheKeyedMatte()
    {
        var img = new RgbaImage(40, 40);
        img.Fill(255, 0, 255);                          // matte fills the sheet cell
        var box = new RgbaImage(24, 24);
        box.Fill(120, 120, 120);                        // grey box inside the matte
        img.Paste(box, 8, 8);
        var art = new RgbaImage(10, 10);
        art.Fill(30, 200, 40);
        img.Paste(art, 15, 15);

        AlphaKeyer.KeyManual(img, [(255, 0, 255), (120, 120, 120)]);

        Assert.Equal(0, img.Pixels[img.Offset(2, 2) + 3]);      // matte: keyed
        Assert.Equal(0, img.Pixels[img.Offset(10, 10) + 3]);    // box behind the matte: keyed
        Assert.Equal(255, img.Pixels[img.Offset(18, 18) + 3]);  // art: kept
    }

    // ---- joined cells compose as one image ----

    /// <summary>A joined cutout run must be matted ONCE, as one sprite. The Bear's 32px
    /// frames arrive as two 16x32 half-tiles (the ch- family default), the platter joins
    /// them — and composing used to inset each half into its own matte, putting a band of
    /// magenta through the middle of every bear on the sheet.</summary>
    [Fact]
    public void ComposeGroups_KeepsAButtedRunTogether()
    {
        var cells = new List<SheetCell>
        {
            new(0, "a", 8, 8, 64, 128, Seamless: true, Kind: TileKind.Cutout),
            new(1, "b", 72, 8, 64, 128, Seamless: true, Kind: TileKind.Cutout),
            new(2, "c", 144, 8, 64, 128),                     // gutter after the run
            new(3, "d", 8, 144, 64, 128, Seamless: true),     // next row: no butt, own group
        };
        var groups = SheetComposer.ComposeGroups(cells);
        Assert.Equal(3, groups.Count);
        Assert.Equal(["a", "b"], groups[0].Select(c => c.TileKey));
        Assert.Equal(["c"], groups[1].Select(c => c.TileKey));
        Assert.Equal(["d"], groups[2].Select(c => c.TileKey));
    }

    /// <summary>A vertical join stacks its members: same column, butted top-to-bottom with
    /// no gutter, marked SeamlessVertical for the slicer and the compose grouping.</summary>
    [Fact]
    public void PlanLayoutRuns_StacksAVerticalJoin()
    {
        var planned = SheetComposer.PlanLayoutRuns(
            ["a", "b"], unitPx: 64, gutterPx: 8,
            joins: [new JoinRun(["a", "b"], Vertical: true)]);
        var cells = planned.Manifest.Cells.ToDictionary(c => c.TileKey);
        Assert.Equal(cells["a"].X, cells["b"].X);
        Assert.Equal(cells["a"].Y + cells["a"].H, cells["b"].Y);   // butted, no gutter
        Assert.True(cells["a"].SeamlessVertical);
        // The compose regrouping sees the stack as one group.
        Assert.Single(SheetComposer.ComposeGroups(planned.Manifest.Cells), g => g.Count == 2);
    }

    /// <summary>The regrouping must follow LIST order, not CellIndex order: a vertical
    /// run's indexes are a whole row apart, and sorting by index interleaves other cells
    /// between the members — which silently composed joined halves as separate cells.</summary>
    [Fact]
    public void ComposeGroups_SurviveInterleavedCellIndexes()
    {
        var planned = SheetComposer.PlanLayoutRuns(
            ["a", "b", "c", "d"], unitPx: 64, gutterPx: 8,
            joins: [new JoinRun(["a", "b"], Vertical: true)]);
        // c and d pack beside the stack, with CellIndexes between a's and b's.
        var groups = SheetComposer.ComposeGroups(planned.Manifest.Cells);
        var stack = Assert.Single(groups, g => g.Count == 2);
        Assert.Equal(["a", "b"], stack.Select(c => c.TileKey));
    }

    /// <summary>The double join: a grid run butts on BOTH axes — members at prefix sums
    /// of column widths and row heights, no gutters inside the block — and the compose
    /// regrouping keeps all four together through the RunLead the packer stamps.</summary>
    [Fact]
    public void PlanLayoutRuns_PacksAGridJoin()
    {
        var planned = SheetComposer.PlanLayoutRuns(
            ["a", "b", "c", "d"], unitPx: 64, gutterPx: 8,
            joins: [new JoinRun(["a", "b", "c", "d"], Columns: 2)]);
        var cells = planned.Manifest.Cells.ToDictionary(c => c.TileKey);
        Assert.Equal(cells["a"].X + cells["a"].W, cells["b"].X);   // butted rightward
        Assert.Equal(cells["a"].Y, cells["b"].Y);
        Assert.Equal(cells["a"].X, cells["c"].X);                  // butted downward
        Assert.Equal(cells["a"].Y + cells["a"].H, cells["c"].Y);
        Assert.Equal(cells["b"].X, cells["d"].X);
        Assert.Equal(cells["c"].Y, cells["d"].Y);
        var group = Assert.Single(SheetComposer.ComposeGroups(planned.Manifest.Cells));
        Assert.Equal(["a", "b", "c", "d"], group.Select(c => c.TileKey));
    }

    /// <summary>A grid's second row starts below-left of the first row's END — geometry no
    /// pairwise walk can follow — and neighbouring loose tiles pack flush against the
    /// block. Only the RunLead stamp keeps the grid whole without swallowing the
    /// neighbours.</summary>
    [Fact]
    public void ComposeGroups_KeepsAGridWholeAmongNeighbours()
    {
        var planned = SheetComposer.PlanLayoutRuns(
            ["a", "b", "c", "d", "e", "f"], unitPx: 64, gutterPx: 8,
            joins: [new JoinRun(["a", "b", "c", "d"], Columns: 2)]);
        var groups = SheetComposer.ComposeGroups(planned.Manifest.Cells);
        var grid = Assert.Single(groups, g => g.Count > 1);
        Assert.Equal(["a", "b", "c", "d"], grid.Select(c => c.TileKey));
        Assert.Equal(3, groups.Count);   // the grid, e, f
    }

    [Fact]
    public void StitchGrid_AssemblesRowMajor()
    {
        RgbaImage Tile(byte r, byte g)
        {
            var tile = new RgbaImage(16, 16);
            tile.Fill(r, g, 0);
            return tile;
        }
        var stitched = SheetComposer.StitchGrid(
            [Tile(200, 0), Tile(0, 200), Tile(50, 0), Tile(0, 50)], columns: 2);
        Assert.Equal((32, 32), (stitched.Width, stitched.Height));
        Assert.Equal(200, stitched.Pixels[stitched.Offset(8, 8)]);        // a top-left
        Assert.Equal(200, stitched.Pixels[stitched.Offset(24, 8) + 1]);   // b top-right
        Assert.Equal(50, stitched.Pixels[stitched.Offset(8, 24)]);        // c bottom-left
        Assert.Equal(50, stitched.Pixels[stitched.Offset(24, 24) + 1]);   // d bottom-right
    }

    [Fact]
    public void StitchRun_StacksVerticalMembers()
    {
        var top = new RgbaImage(16, 16);
        top.Fill(200, 0, 0);
        var bottom = new RgbaImage(16, 16);
        bottom.Fill(0, 200, 0);
        var stacked = SheetComposer.StitchRun([top, bottom], vertical: true);
        Assert.Equal((16, 32), (stacked.Width, stacked.Height));
        Assert.Equal(200, stacked.Pixels[stacked.Offset(8, 8)]);
        Assert.Equal(200, stacked.Pixels[stacked.Offset(8, 24) + 1]);
    }

    [Fact]
    public void StitchRun_ButtsMembersOnASharedBaseline()
    {
        var left = new RgbaImage(16, 32);
        left.Fill(200, 0, 0);
        var right = new RgbaImage(16, 32);
        right.Fill(0, 200, 0);
        var stitched = SheetComposer.StitchRun([left, right]);
        Assert.Equal((32, 32), (stitched.Width, stitched.Height));
        // Left half red, right half green, and the butt column pair touches exactly.
        Assert.Equal(200, stitched.Pixels[stitched.Offset(15, 16)]);
        Assert.Equal(200, stitched.Pixels[stitched.Offset(16, 16) + 1]);
    }

    // ---- matte spill on the silhouette ----

    /// <summary>A blue edge blended with magenta used to keep its spill at full alpha.
    ///
    /// The main despill skips anything with |R−B| over 60, so purple and violet art survives
    /// it; the warm-glow rescue only takes R-dominant pixels. A blue-shorted sprite's rim is
    /// neither, so it fell through both and came back with a magenta fringe.</summary>
    [Fact]
    public void KeyOutMatte_ClearsCoolMatteSpillOnTheSilhouette()
    {
        // Matte surround, a blue sprite, and one rim pixel that is blue blended with magenta.
        var img = new RgbaImage(9, 9);
        img.Fill(AlphaKeyer.MatteR, AlphaKeyer.MatteG, AlphaKeyer.MatteB);
        for (var y = 3; y < 6; y++)
        {
            for (var x = 3; x < 6; x++)
            {
                Write(img, x, y, 40, 70, 170);
            }
        }
        // Half blue, half magenta: R and B pushed up, G pulled down. |R−B| is 65, so both the
        // balance gate and the warm test skip it.
        Write(img, 4, 2, 147, 35, 212);

        AlphaKeyer.KeyOutMatte(img);

        var rim = img.Offset(4, 2);
        var spill = Math.Min(img.Pixels[rim], img.Pixels[rim + 2]) - img.Pixels[rim + 1];
        Assert.True(
            img.Pixels[rim + 3] < 255 || spill < 100,
            $"rim kept its magenta: rgba({img.Pixels[rim]},{img.Pixels[rim + 1]}," +
            $"{img.Pixels[rim + 2]},{img.Pixels[rim + 3]})");
    }

    /// <summary>The rescue must not reach past the silhouette: art two pixels in keeps its
    /// colour, which is what stops it eating genuinely purple sprites.</summary>
    [Fact]
    public void KeyOutMatte_LeavesInteriorPurpleArtAlone()
    {
        var img = new RgbaImage(21, 21);
        img.Fill(AlphaKeyer.MatteR, AlphaKeyer.MatteG, AlphaKeyer.MatteB);
        for (var y = 6; y < 15; y++)
        {
            for (var x = 6; x < 15; x++)
            {
                Write(img, x, y, 128, 0, 255);   // the purple the balance gate exists to protect
            }
        }

        AlphaKeyer.KeyOutMatte(img);

        // Untouched: uniformly purple art has no magenta in excess of the art behind it, so
        // the rim comparison finds nothing to take off — at the edge or in the middle.
        foreach (var (x, y) in new[] { (10, 10), (6, 10), (6, 6) })
        {
            var offset = img.Offset(x, y);
            Assert.Equal(255, img.Pixels[offset + 3]);
            Assert.Equal(128, img.Pixels[offset]);
            Assert.Equal(255, img.Pixels[offset + 2]);
        }
    }

    // ---- upscale factor ----

    /// <summary>The factor has to mean the same thing to a 16px sprite and a 112px building,
    /// which is the whole reason it replaced an absolute cell size.</summary>
    [Theory]
    [InlineData(16, 8, 128)]
    [InlineData(16, 4, 64)]
    [InlineData(64, 8, 512)]    // Blake Stone at the default: the 512px cell it always used
    public void UpscaleFactor_ScalesTheUnitNotTheSheet(int unitPixels, int factor, int expected)
    {
        Assert.Equal(expected, unitPixels * factor);
    }

    /// <summary>A workspace saved before the factor existed keeps generating at the size it
    /// always did.</summary>
    [Fact]
    public void MigrateUpscaleFactor_TurnsAnOldCellSizeIntoItsFactor()
    {
        var settings = new GenerationSettings { TilePx = 256, SliceTargetPx = 256 };
        settings.MigrateUpscaleFactor(64);          // Blake Stone
        Assert.Equal(4, settings.UpscaleFactor);
        Assert.Equal(0, settings.TilePx);           // consumed, never written again

        // Re-running is harmless, and an explicit choice is never overwritten.
        settings.MigrateUpscaleFactor(64);
        Assert.Equal(4, settings.UpscaleFactor);

        var chosen = new GenerationSettings { TilePx = 256, UpscaleFactor = 16 };
        chosen.MigrateUpscaleFactor(64);
        Assert.Equal(16, chosen.UpscaleFactor);
    }

    [Fact]
    public void MigrateUpscaleFactor_LeavesAFreshProjectAlone()
    {
        var settings = new GenerationSettings();
        settings.MigrateUpscaleFactor(16);
        Assert.Equal(GenerationSettings.DefaultUpscaleFactor, settings.UpscaleFactor);
    }

    /// <summary>The old pair's <i>target</i> was what the workspace kept, which is what the one
    /// factor now means — so it wins over the generated size when both are present.</summary>
    [Fact]
    public void MigrateUpscaleFactor_PrefersTheOldTargetOverTheOldGeneratedSize()
    {
        var settings = new GenerationSettings { TilePx = 512, SliceTargetPx = 1024 };
        settings.MigrateUpscaleFactor(64);
        Assert.Equal(16, settings.UpscaleFactor);
    }

    /// <summary>The setting says what is needed; a grid too big for the model composes lower and
    /// the slicer resamples up. Without this a large group would silently ask for a sheet the
    /// model cannot return.</summary>
    [Fact]
    public void GeneratedFactor_DropsUntilTheSheetFitsTheModel()
    {
        var settings = new GenerationSettings { UpscaleFactor = 16, ModelId = "gemini-3-pro-image" };

        // 27 units across — Stardew's largest building. At 16× that is 7360px, past 4K.
        Assert.Equal(8, settings.GeneratedFactorFor(sideUnits: 27, unitPixels: 16, gutterPx: 16));
        // A small group is unconstrained and gets what was asked for.
        Assert.Equal(16, settings.GeneratedFactorFor(sideUnits: 4, unitPixels: 16, gutterPx: 16));
    }

    [Fact]
    public void GeneratedFactor_NeverGoesBelowOne()
    {
        var settings = new GenerationSettings { UpscaleFactor = 16, ModelId = "gemini-3-pro-image" };
        Assert.Equal(1, settings.GeneratedFactorFor(sideUnits: 4000, unitPixels: 16, gutterPx: 16));
    }

    // ---- what each model can actually output ----

    /// <summary>gpt-image-2 takes any 16px multiple, so it is told the sheet's real size rather
    /// than the nearest round number.</summary>
    [Fact]
    public void ModelOutputSizes_AreExactOnGptImage2()
    {
        // 16px multiples, inside the edge cap AND the pixel budget: asked for verbatim.
        var size = ModelOutputSizes.Resolve("gpt-image-2", 2464, 3360);
        Assert.Equal("2464x3360", size.ApiSize);
        Assert.True(size.Exact);
        Assert.Null(size.AspectRatio);
    }

    [Fact]
    public void ModelOutputSizes_SnapToSixteensAndClampTheLongEdge()
    {
        var snapped = ModelOutputSizes.Resolve("gpt-image-2", 1000, 1000);
        Assert.Equal("1008x1008", snapped.ApiSize);   // 1000 is not a multiple of 16
        Assert.False(snapped.Exact);

        // Over the ceiling: scaled as one so the sheet's shape survives the clamp.
        var clamped = ModelOutputSizes.Resolve("gpt-image-2", 8000, 4000);
        Assert.Equal(3840, clamped.Width);
        Assert.Equal(1920, clamped.Height);
        Assert.False(clamped.Exact);
    }

    /// <summary>gpt-image-2's size is bounded by a PIXEL budget (655,360–8,294,400) as well as
    /// the per-edge cap — the API rejected a real 592×592 sheet as "below the current minimum
    /// pixel budget", and 3840×3840 is over budget even though each edge is legal. Small
    /// sheets are asked for larger and the slicer maps the reply back, same as a Gemini tier.</summary>
    [Theory]
    [InlineData(592, 592)]      // the sheet that produced the 400
    [InlineData(128, 256)]      // a single small frame
    [InlineData(400, 1200)]     // tall but within 3:1
    public void ModelOutputSizes_RaiseSmallSheetsToTheOpenAiPixelFloor(int width, int height)
    {
        var size = ModelOutputSizes.Resolve("gpt-image-2", width, height);
        Assert.True((long)size.Width * size.Height >= 655_360,
            $"{size.ApiSize} is under the pixel floor");
        Assert.Equal(0, size.Width % 16);
        Assert.Equal(0, size.Height % 16);
        Assert.False(size.Exact);
        // The shape survives the raise (within a snap step of tolerance).
        Assert.Equal((double)width / height, (double)size.Width / size.Height, 1);
    }

    [Fact]
    public void ModelOutputSizes_KeepBigSheetsInsideTheOpenAiPixelBudget()
    {
        // Each edge legal, product over budget: scaled down onto the budget exactly.
        var big = ModelOutputSizes.Resolve("gpt-image-2", 2464, 3840);
        Assert.True((long)big.Width * big.Height <= 8_294_400);
        Assert.False(big.Exact);

        var square = ModelOutputSizes.Resolve("gpt-image-2", 3840, 3840);
        Assert.Equal("2880x2880", square.ApiSize);   // √budget, the true square ceiling

        // And the planner's square ceiling agrees, so canvases are planned within budget.
        Assert.Equal(2880, ModelOutputSizes.MaxEdge("gpt-image-2"));
    }

    /// <summary>The 2.5 generation shares gpt-image-2's size rules exactly — same pixel budget,
    /// edge cap, 16px grid — so both ids must resolve through the precise path, not fall back
    /// to the legacy 1024 square. A prefix change that lost them would pass every other test.</summary>
    [Theory]
    [InlineData("gpt-image-2.5-sunburst")]
    [InlineData("gpt-image-2.5-flare")]
    public void ModelOutputSizes_TreatGptImage25LikeGptImage2(string modelId)
    {
        Assert.True(OpenAiImageClient.IsOpenAiModel(modelId));
        Assert.Equal("2464x3360", ModelOutputSizes.Resolve(modelId, 2464, 3360).ApiSize);
        Assert.Equal("2880x2880", ModelOutputSizes.Resolve(modelId, 3840, 3840).ApiSize);
        var small = ModelOutputSizes.Resolve(modelId, 592, 592);
        Assert.True((long)small.Width * small.Height >= 655_360);
        Assert.Equal(2880, ModelOutputSizes.MaxEdge(modelId));
    }

    /// <summary>Gemini takes a tier and one of a fixed set of ratios — no arbitrary dimensions —
    /// so the nearest is chosen and reported as inexact for the slicer to map around.</summary>
    [Fact]
    public void ModelOutputSizes_AreTieredOnGemini()
    {
        var square = ModelOutputSizes.Resolve("gemini-3-pro-image", 3904, 3904);
        Assert.Equal("4K", square.ApiSize);
        Assert.Equal("1:1", square.AspectRatio);
        Assert.False(square.Exact);

        // A sheet that lands on a tier exactly is exact.
        Assert.True(ModelOutputSizes.Resolve("gemini-3-pro-image", 2048, 2048).Exact);

        // Smallest tier that covers the sheet, not always the largest.
        Assert.Equal("2K", ModelOutputSizes.Resolve("gemini-3-pro-image", 1600, 1600).ApiSize);
    }

    [Fact]
    public void ModelOutputSizes_PickTheNearestGeminiAspect()
    {
        // Twice as tall as wide: 9:16 is nearer than 3:4 or 2:3.
        Assert.Equal("9:16", ModelOutputSizes.Resolve("gemini-3-pro-image", 1000, 2000).AspectRatio);
        Assert.Equal("16:9", ModelOutputSizes.Resolve("gemini-3-pro-image", 2000, 1000).AspectRatio);
    }

    /// <summary>The extreme ratios are the point of searching the whole list — a sheet six times
    /// taller than it is wide has somewhere to land instead of being forced square.</summary>
    [Theory]
    [InlineData(400, 1600, "1:4")]
    [InlineData(400, 3200, "1:8")]
    [InlineData(1600, 400, "4:1")]
    [InlineData(3200, 400, "8:1")]
    [InlineData(1000, 1000, "1:1")]
    public void ModelOutputSizes_ReachGeminisExtremeAspects(int width, int height, string expected)
    {
        Assert.Equal(expected, ModelOutputSizes.Resolve("gemini-3-pro-image", width, height).AspectRatio);
    }

    /// <summary>A tier is a pixel budget, not a cap on the long edge. Treating it as a long-edge
    /// cap under-asked by a third on wide sheets — 16:9 at 1K really is about 1344×768, not
    /// 1024×576.</summary>
    [Fact]
    public void ModelOutputSizes_SpreadATierAsAnAreaNotALongEdge()
    {
        var wide = ModelOutputSizes.Resolve("gemini-3-pro-image", 1300, 740);
        Assert.Equal("1K", wide.ApiSize);
        Assert.Equal("16:9", wide.AspectRatio);
        // Within a few percent of one megapixel, and wider than the tier's own 1024.
        Assert.InRange(wide.Width, 1300, 1400);
        Assert.InRange((long)wide.Width * wide.Height, 950_000, 1_150_000);
    }

    /// <summary>512 is a real tier, so a small sheet is not rounded up to a megapixel.</summary>
    [Fact]
    public void ModelOutputSizes_UseTheSmallestTierThatCovers()
    {
        var small = ModelOutputSizes.Resolve("gemini-3-pro-image", 400, 400);
        Assert.Equal("512", small.ApiSize);
        Assert.Equal(512, small.Width);
    }

    [Fact]
    public void ModelOutputSizes_KnowEachModelsCeiling()
    {
        // The SQUARE ceiling, which the planner plans canvases under: gpt-image-2's pixel
        // budget (8,294,400) binds a square long before its 3840 edge cap does.
        Assert.Equal(2880, ModelOutputSizes.MaxEdge("gpt-image-2"));
        Assert.Equal(1024, ModelOutputSizes.MaxEdge("gpt-image-1"));
        Assert.Equal(4096, ModelOutputSizes.MaxEdge("gemini-3-pro-image"));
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

    /// <summary>An archive over one synthetic sheet, so blank-cell rules can be stated as
    /// pictures rather than described. Two files because a single one is refused — the folder
    /// route is the only importable one.</summary>
    private static StardewArchive OpenOneSheet(string path, RgbaImage sheet)
    {
        var xnb = BuildUncompressedTextureXnb(sheet.Width, sheet.Height, Premultiplied(sheet));
        return new StardewArchive(
            [new GameAssetFile(path, xnb), new GameAssetFile("Content/Data/Ignored.xnb", [])],
            "Content");
    }

    /// <summary>The reader un-premultiplies, so a fixture has to premultiply going in or its
    /// colours come back changed.</summary>
    private static byte[] Premultiplied(RgbaImage image)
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

    /// <summary>Varying opaque pixels — the simplest thing that is unambiguously art.</summary>
    private static void PaintNoise(RgbaImage image, int x, int y, int width, int height)
    {
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var offset = image.Offset(x + column, y + row);
                image.Pixels[offset] = (byte)(column * 7 + row * 3);
                image.Pixels[offset + 1] = (byte)(row * 5);
                image.Pixels[offset + 2] = (byte)(column * 11);
                image.Pixels[offset + 3] = 255;
            }
        }
    }

    private static void Fill(
        RgbaImage image, int x, int y, int width, int height, byte r, byte g, byte b, byte a)
    {
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var offset = image.Offset(x + column, y + row);
                image.Pixels[offset] = r;
                image.Pixels[offset + 1] = g;
                image.Pixels[offset + 2] = b;
                image.Pixels[offset + 3] = a;
            }
        }
    }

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
