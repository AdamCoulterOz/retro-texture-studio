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

    /// <summary>Villager walk cycles: 16x32 frames, four to a row.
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
        "TileSheets/furniture",
    ];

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
    public static IReadOnlyList<string> AssetsIn(IReadOnlyList<string> contentRelativeFiles) =>
        [.. contentRelativeFiles
            .Where(path => path.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
            .Select(path => path[..^4])
            .Where(asset => FamilyFor(asset) is not null)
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
