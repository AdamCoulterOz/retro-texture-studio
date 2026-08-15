using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games.StardewValley;

/// <summary>Which Content assets the studio cuts into tiles, and how.
///
/// Stardew's XNBs each hold one big sprite sheet; where one sprite ends and the next begins is
/// not in the file, it is in the game's C# and its data tables. So the grid has to be stated
/// here. Everything below is checked against a real 1.6 Content folder (see HISTORY) rather
/// than remembered, and any sheet whose dimensions do not divide by its stated cell is skipped
/// with a reason instead of being sliced into halves of two sprites.</summary>
public static class StardewSheets
{
    /// <summary>How a family of assets is cut up, and what the pipeline should call the
    /// result.</summary>
    /// <param name="Prefix">Two letters at the front of every tile id from this family. Stable
    /// forever — it is half of a persisted id.</param>
    /// <param name="Directory">Content directory, forward-slashed and without a trailing
    /// slash.</param>
    /// <param name="CellWidth">Sprite width, or 0 for "the whole sheet is one sprite".</param>
    /// <param name="CellHeight">Sprite height, or 0 for "the whole sheet is one sprite".</param>
    /// <param name="Kind">How the pipeline treats these tiles.</param>
    /// <param name="Recursive">Whether sub-directories belong to the family.</param>
    public sealed record Family(
        string Prefix,
        string Directory,
        int CellWidth,
        int CellHeight,
        TileKind Kind,
        bool Recursive = false);

    /// <summary>Villager walk cycles: 16x32 frames, four to a row — for most of them, see
    /// <see cref="CellOverrides"/>.
    ///
    /// <c>Characters/Farmer</c> and <c>Characters/Monsters</c> are deliberately not here.
    /// Neither is a walk sheet — Farmer holds colour ramps and hat atlases, and every monster
    /// has its own frame height defined in code — so both would need their own catalogue rather
    /// than this one's grid.</summary>
    public static readonly Family Characters = new("ch", "Characters", 16, 32, TileKind.Cutout);

    /// <summary>Portrait sets: 64x64 faces, two to a row. Every one of the 101 shipped portrait
    /// files divides cleanly, so this family has no exceptions at all.</summary>
    public static readonly Family Portraits = new("po", "Portraits", 64, 64, TileKind.Cutout);

    /// <summary>Buildings are one sprite per file rather than a grid, so the cell is the sheet.
    /// Cutout, not Full: a barn is an object standing in an empty cell with transparency around
    /// it, which is exactly what the cutout pipeline is for.</summary>
    public static readonly Family Buildings = new("bl", "Buildings", 0, 0, TileKind.Cutout);

    /// <summary>World terrain, 16x16. <see cref="TileKind.Full"/> — these tile edge to edge and
    /// are the closest thing Stardew has to Blake Stone's walls.</summary>
    public static readonly Family TileSheets = new("ts", "", 16, 16, TileKind.Full);

    public static readonly IReadOnlyList<Family> All = [Characters, Portraits, Buildings, TileSheets];

    /// <summary>The families as import choices. Counts are from a real 1.6 install and are the
    /// whole reason the picker exists: terrain alone is three quarters of the tiles, and a user
    /// after villager portraits should not pay for it.</summary>
    public static readonly IReadOnlyList<ImportGroup> ImportGroups =
    [
        new(Characters.Prefix, "Characters",
            "Villager walk sheets — 125 characters, about 4,000 frames."),
        new(Portraits.Prefix, "Portraits",
            "Conversation portraits — 101 sets, about 700 faces."),
        new(Buildings.Prefix, "Buildings",
            "Farm and town buildings — 35, one sprite each."),
        new(TileSheets.Prefix, "World tilesheets",
            "Seasonal terrain, interiors and craftables — 7 sheets, about 14,000 tiles."),
    ];

    /// <summary>Whether a family survives the user's import choice. An empty choice is
    /// "everything", so a workspace saved before the picker existed keeps importing what it
    /// always did.</summary>
    public static bool IsSelected(Family family, IReadOnlyCollection<string> groups) =>
        groups.Count == 0 || groups.Contains(family.Prefix);

    /// <summary>Terrain sheets the studio offers, named one by one rather than swept up by
    /// directory.
    ///
    /// This is a budget, not a taste. A 400x1264 seasonal sheet is 1,975 tiles on its own, and
    /// the studio decodes and mirrors every tile into the workspace when game data loads — so
    /// taking all 77 of Content/Maps' tilesheets would mean roughly 87,000 PNGs before the user
    /// has drawn anything. These are the sheets most of the visible world is actually built
    /// from; adding another is one line, and the cost of that line is stated above.</summary>
    private static readonly string[] TileSheetAssets =
    [
        "Maps/spring_outdoorsTileSheet",
        "Maps/summer_outdoorsTileSheet",
        "Maps/fall_outdoorsTileSheet",
        "Maps/winter_outdoorsTileSheet",
        "Maps/townInterior",
        "Maps/farmhouse_tiles",
        "TileSheets/Craftables",
        // TileSheets/furniture is deliberately absent. Its pieces run from 16x16 to whole
        // couches and rugs, with the bounds held per item in Data/Furniture, so no grid cuts it
        // without splitting sprites — and splitting one logical sprite across cells is the one
        // thing slicing must never do. Reading Data/Furniture would need a non-texture XNB
        // reader; until then, leaving it out is the honest option.
    ];

    /// <summary>Sheets whose cells are not their family's default, with the grid read off the
    /// art itself.
    ///
    /// There is no useful cell size shared across a game's sheets — the greatest common divisor
    /// of everything here is 1x1, and even 16x16 would halve every villager frame, quarter every
    /// portrait and cut every big craftable in two. So the cell is a property of the sheet, and
    /// this is where the sheets that differ say so.
    ///
    /// <b>These were read off the rendered art, not derived.</b> Slicing is exact once a cell
    /// size is known, but nothing in a sheet says what that size is: sprites are packed edge to
    /// edge with no gutters or header, so 64x120 fits 16x24, 32x24 and 16x30 equally well. The
    /// game sets it per entity in its own C# — for villagers from <c>Data/Characters</c>'s
    /// <c>Size</c>, for everything else hardcoded — and only the villager half of that is
    /// readable data. Until it is read, a wrong entry here is a silent mis-slice, because the
    /// divisibility check below only rejects sizes that are impossible, never ones that merely
    /// disagree with the art.</summary>
    private static readonly Dictionary<string, (int Width, int Height)> CellOverrides =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // Big craftables are 16x32, eight to a row — the same rectangle the game's own
            // getSourceRectForBigCraftable cuts. At the family's 16x16 every one of the 368
            // objects came out as two half-objects.
            ["TileSheets/Craftables"] = (16, 32),

            // Villagers who are not built on the 16x32 walk grid. Each was measured against the
            // sheet rather than guessed: Stardew keeps real sprite sizes in Data/Characters,
            // which this plugin does not read, and a wrong height slices a sprite in half.
            ["Characters/Baby"] = (22, 16),
            ["Characters/Baby_dark"] = (22, 16),
            ["Characters/Dwarf"] = (16, 24),
            ["Characters/Krobus"] = (16, 24),
            ["Characters/robot"] = (35, 42),
            // A 1x1 placeholder. Whole-sheet keeps it as one tile instead of no tile.
            ["Characters/Grandpa"] = WholeSheet,

            // Not a villager and not on the walk grid: 8x8 of 16x16 forest spirits. This one is
            // the reason the divisibility check is not enough — 128x128 divides perfectly by
            // 16x32, so nothing complained while every tile held two Junimos stacked. A cell
            // size that is merely wrong, rather than impossible, is invisible to that check.
            ["Characters/Junimo"] = (16, 16),

            // The wide beasts: 32x32 frames the family's 16-wide grid halved down the middle
            // — invisible to both the divisibility check AND the Junimo gap scan, because the
            // butted halves leave no gap to find. The first five came from a boundary-crossing
            // audit (art crosses the 16px column lines constantly, the 32px lines never);
            // Gourmand and TrashBear dodged the audit — their fat frames touch the 32px lines
            // — and were settled by looking at the sheets: both are clean 32x32 grids.
            //
            // Deliberately NOT here, checked by eye: KrobusRaven (a junk drawer of creatures,
            // a banner, and oddments on no uniform grid), the shadow-figure sheet
            // (asldkfjsquaskutanfsldk — two bands of DIFFERENT frame heights), and Clint
            // (rows 5-11 are 32-wide forge frames on an otherwise standard walk sheet).
            // Their wide sprites are joined in the platter, which composes them whole.
            ["Characters/Bear"] = (32, 32),
            ["Characters/IslandParrot"] = (32, 32),
            ["Characters/raccoon"] = (32, 32),
            ["Characters/mrs_raccoon"] = (32, 32),
            ["Characters/SeaMonsterKrobus"] = (32, 32),
            ["Characters/Gourmand"] = (32, 32),
            ["Characters/TrashBear"] = (32, 32),
        };

    /// <summary>Sheets whose rows have DIFFERENT heights — no uniform grid exists for them,
    /// and any uniform slice puts pieces of two sprites into one tile. Cell width stays the
    /// family's; each entry lists the row heights top to bottom (they must sum to the sheet
    /// height). Measured from the art's own empty gaps:
    /// the shadow-figure sheet holds a walk band (art rows 6-47) over a large-forms band
    /// (53-95) with a clean gap at 48-52; KrobusRaven stacks ravens (32), watermelon-hat
    /// Krobus (32), witches with shadows (art to 102) and the banner row (from 105), with
    /// its one clean gap at 103-104.</summary>
    private static readonly Dictionary<string, int[]> RowBandOverrides =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Characters/asldkfjsquaskutanfsldk"] = [48, 80],
            ["Characters/KrobusRaven"] = [32, 32, 40, 56],
        };

    /// <summary>The per-row cell heights for a sheet with non-uniform rows, or null for the
    /// ordinary uniform grid.</summary>
    public static int[]? BandsFor(string assetPath) =>
        RowBandOverrides.GetValueOrDefault(assetPath);

    /// <summary>Cell size meaning "this sheet is one sprite".</summary>
    private static readonly (int Width, int Height) WholeSheet = (0, 0);

    /// <summary>The cell this sheet is cut into: its own if it declares one, otherwise its
    /// family's. A zero dimension means the whole sheet is a single sprite.</summary>
    public static (int Width, int Height) CellFor(string assetPath, Family family) =>
        CellOverrides.TryGetValue(assetPath, out var cell)
            ? cell
            : (family.CellWidth, family.CellHeight);

    /// <summary><c>_PaintMask</c> files are channel masks for the building painter, not art.
    /// Redrawing one would produce a beautiful picture the game reads as three colour
    /// slots.</summary>
    private const string PaintMaskSuffix = "_PaintMask";

    /// <summary>Whether a Content-relative asset path (no extension) belongs to a family the
    /// studio slices, and which one.</summary>
    public static Family? FamilyFor(string assetPath)
    {
        if (assetPath.EndsWith(PaintMaskSuffix, StringComparison.Ordinal))
        {
            return null;
        }
        // Case-insensitively, because the names above are transcribed from a directory listing
        // and Stardew's own casing is not consistent ("TileSheets/Craftables" beside
        // "TileSheets/furniture"). A case-sensitive match silently dropped Craftables, and on a
        // case-insensitive filesystem even checking the file exists does not catch that.
        if (TileSheetAssets.Contains(assetPath, StringComparer.OrdinalIgnoreCase))
        {
            return TileSheets;
        }
        foreach (var family in All)
        {
            if (family.Directory.Length == 0 || !assetPath.StartsWith(family.Directory + "/", StringComparison.Ordinal))
            {
                continue;
            }
            var rest = assetPath[(family.Directory.Length + 1)..];
            // Sub-directories are a different kind of thing in every family that has them
            // (Characters/Monsters, Characters/Farmer), so a family claims only its own level.
            return family.Recursive || !rest.Contains('/') ? family : null;
        }
        return null;
    }

    /// <summary>Every Content asset the studio wants out of a listing of the content tree.
    /// Order is the listing's, so tile order is stable across imports.</summary>
    public static IReadOnlyList<string> AssetsIn(
        IReadOnlyList<string> contentRelativeFiles, IReadOnlyCollection<string> groups) =>
        [.. contentRelativeFiles
            .Where(path => path.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
            .Select(path => path[..^4])
            .Where(asset => FamilyFor(asset) is { } family && IsSelected(family, groups))
            .OrderBy(asset => asset, StringComparer.Ordinal)];

    /// <summary>Id-safe short name for an asset: the family prefix and a slug of the path below
    /// its directory. Stable forever — it is persisted in every project.json and is half of
    /// every file name in the workspace.</summary>
    public static string KeyFor(string assetPath)
    {
        var family = FamilyFor(assetPath)
            ?? throw new ArgumentException($"'{assetPath}' is not a sliced asset.", nameof(assetPath));
        var name = family.Directory.Length == 0 || !assetPath.StartsWith(family.Directory + "/", StringComparison.Ordinal)
            ? assetPath
            : assetPath[(family.Directory.Length + 1)..];
        var slug = new string([.. name.Select(c =>
            char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-')]);
        return $"{family.Prefix}-{slug}";
    }

    /// <summary>Tile id for one cell of a sheet.</summary>
    public static string TileId(string sheetKey, int cell) => $"{sheetKey}.{cell:0000}";

    /// <summary>The sheet key half of a tile id, which is all <see cref="StardewGame.KindOf"/>
    /// needs — and it needs it with no archive open, because the CLIs only ever have
    /// project.json.</summary>
    public static string SheetKeyOf(string tileId)
    {
        var dot = tileId.LastIndexOf('.');
        return dot < 0 ? tileId : tileId[..dot];
    }

    /// <summary>The family a tile id came from, read back off its prefix.</summary>
    public static Family? FamilyOfTile(string tileId)
    {
        var dash = tileId.IndexOf('-');
        if (dash < 0)
        {
            return null;
        }
        var prefix = tileId[..dash];
        return All.FirstOrDefault(family => family.Prefix == prefix);
    }
}
