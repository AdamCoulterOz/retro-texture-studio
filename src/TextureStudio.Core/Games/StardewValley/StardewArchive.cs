using TextureStudio.Core.Formats;
using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Games.StardewValley;

/// <summary>A Stardew Valley Content folder as one archive: several hundred XNB sprite sheets,
/// presented as the individual sprites cut out of them.
///
/// Slicing happens here, on import, and stitching happens in
/// <see cref="StardewGame.PlanPack"/> on the way out. In between, every stage of the studio sees
/// ordinary small tiles and has no idea a sheet was ever involved — which is the whole reason
/// the seam is drawn at this class rather than somewhere the pipeline would have to know
/// about.</summary>
public sealed class StardewArchive : IGameArchive
{
    private readonly Dictionary<string, Sheet> _sheets = [];
    private readonly List<GameTile> _tiles = [];

    // Tiles are enumerated sheet by sheet and consumed in that order, so remembering the last
    // decoded sheet turns "decode once per tile" into "decode once per sheet". Holding more than
    // one would cost tens of megabytes to save nothing.
    private string? _decodedKey;
    private RgbaImage? _decoded;

    public string SourceName { get; }

    public IReadOnlyList<GameTile> Tiles => _tiles;

    /// <summary>Assets that were recognised but could not be sliced, and why. Surfaced rather
    /// than swallowed: a villager quietly missing from a 119-strong list is invisible, and the
    /// reasons are how the catalogue's grid rules get corrected.</summary>
    public IReadOnlyList<string> SkippedAssets { get; }

    /// <param name="files">The Content-relative XNBs to slice, as named bytes. Paths carry the
    /// <c>Content/</c> prefix the locator found them under.</param>
    /// <param name="sourceName">What to call this in status lines — the folder, not a file.</param>
    public StardewArchive(IReadOnlyList<GameAssetFile> files, string sourceName)
    {
        SourceName = sourceName;
        var skipped = new List<string>();

        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var asset = AssetNameOf(file.Path);
            var family = StardewSheets.FamilyFor(asset);
            if (family is null)
            {
                continue;
            }

            int width, height;
            try
            {
                (width, height) = XnbFile.ReadTextureSize(file.Bytes, file.Path);
            }
            catch (InvalidDataException ex)
            {
                skipped.Add($"{asset}: {ex.Message}");
                continue;
            }

            // A zero dimension means "one sprite per file" — a building, or a sheet that only
            // makes sense whole.
            var declared = StardewSheets.CellFor(asset, family);
            var cellWidth = declared.Width == 0 ? width : declared.Width;
            var cellHeight = declared.Height == 0 ? height : declared.Height;
            if (width % cellWidth != 0 || height % cellHeight != 0)
            {
                skipped.Add(
                    $"{asset}: {width}x{height} does not divide into {cellWidth}x{cellHeight} cells");
                continue;
            }

            var key = StardewSheets.KeyFor(asset);
            if (_sheets.ContainsKey(key))
            {
                skipped.Add($"{asset}: id '{key}' collides with another asset's");
                continue;
            }

            var columns = width / cellWidth;
            var rows = height / cellHeight;
            _sheets[key] = new Sheet(asset, file.Bytes, width, height, cellWidth, cellHeight, columns);
            // Every cell of a sheet is the same size, so the footprint is computed once.
            var units = TileUnits.For(cellWidth, cellHeight, StardewGame.WorldTilePixels);
            for (var cell = 0; cell < columns * rows; cell++)
            {
                _tiles.Add(new GameTile(StardewSheets.TileId(key, cell), family.Kind, units));
            }
        }

        if (_tiles.Count == 0)
        {
            throw new InvalidDataException(
                "No Stardew Valley sprite sheets were found. Grant the folder holding the game's " +
                "Content directory (Stardew Valley/Content, or Contents/Resources/Content inside " +
                "the macOS app bundle).");
        }
        SkippedAssets = skipped;
    }

    /// <summary>Strip any directory prefix above <c>Content/</c> and the extension, leaving the
    /// asset name the game itself uses ("Characters/Abigail").</summary>
    private static string AssetNameOf(string path)
    {
        var normalized = path.Replace('\\', '/');
        var marker = normalized.LastIndexOf("Content/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            normalized = normalized[(marker + "Content/".Length)..];
        }
        return normalized.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^4]
            : normalized;
    }

    public RgbaImage Decode(string tileId)
    {
        var (sheet, cell) = Locate(tileId);
        if (_decodedKey != StardewSheets.SheetKeyOf(tileId))
        {
            _decoded = XnbFile.ReadTexture(sheet.Bytes, sheet.Asset).Image;
            _decodedKey = StardewSheets.SheetKeyOf(tileId);
        }
        var x = cell % sheet.Columns * sheet.CellWidth;
        var y = cell / sheet.Columns * sheet.CellHeight;
        return _decoded!.Crop(x, y, sheet.CellWidth, sheet.CellHeight);
    }

    public IReadOnlyDictionary<string, SheetLayout> SheetLayouts =>
        _sheets.ToDictionary(
            pair => pair.Key,
            pair => new SheetLayout(pair.Value.Asset, pair.Value.Width, pair.Value.Height,
                                    pair.Value.CellWidth, pair.Value.CellHeight, pair.Value.Columns),
            StringComparer.Ordinal);

    private (Sheet Sheet, int Cell) Locate(string tileId)
    {
        var key = StardewSheets.SheetKeyOf(tileId);
        if (!_sheets.TryGetValue(key, out var sheet))
        {
            throw new KeyNotFoundException($"No sheet '{key}' in this archive (tile '{tileId}').");
        }
        var dot = tileId.LastIndexOf('.');
        if (dot < 0 || !int.TryParse(tileId[(dot + 1)..], out var cell))
        {
            throw new KeyNotFoundException($"Tile id '{tileId}' has no cell number.");
        }
        return (sheet, cell);
    }

    private sealed record Sheet(
        string Asset,
        byte[] Bytes,
        int Width,
        int Height,
        int CellWidth,
        int CellHeight,
        int Columns);
}

