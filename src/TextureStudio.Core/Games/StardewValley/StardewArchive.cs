using TextureStudio.Core.Formats;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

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

    // A small LRU of decoded sheets. Sequential consumers (the import pass) only ever need
    // the newest entry, but lazy on-demand access arrives interleaved across a screenful of
    // sheets — a portrait row, a character row, a spare row — and a single-slot cache pays a
    // full LZX decode on every flip between them. Four sheets is a screenful; beyond that the
    // caller's own per-tile cache has taken over. Newest last.
    private readonly List<(string Key, RgbaImage Image)> _decodedSheets = [];
    private const int DecodedSheetsKept = 4;

    public string SourceName { get; }

    public IReadOnlyList<GameTile> Tiles => _tiles;

    /// <summary>Assets that were recognised but could not be sliced, and why. Surfaced rather
    /// than swallowed: a villager quietly missing from a 119-strong list is invisible, and the
    /// reasons are how the catalogue's grid rules get corrected.</summary>
    public IReadOnlyList<string> SkippedAssets { get; }

    /// <param name="files">The Content-relative XNBs to slice, as named bytes. Paths carry the
    /// <c>Content/</c> prefix the locator found them under.</param>
    /// <param name="sourceName">What to call this in status lines — the folder, not a file.</param>
    /// <param name="reference">Filled with the game's own reference tables as they are met.
    /// Null when nobody wants them, which is every caller that only needs pixels.</param>
    public StardewArchive(
        IReadOnlyList<GameAssetFile> files, string sourceName, StardewReference? reference = null)
    {
        SourceName = sourceName;
        var skipped = new List<string>();
        var blankCells = 0;

        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var asset = AssetNameOf(file.Path);
            if (StardewReference.IsReferenceAsset(asset))
            {
                // Not art: a table saying what the art depicts.
                reference?.Load(asset, file.Bytes);
                continue;
            }
            var family = StardewSheets.FamilyFor(asset);
            if (family is null)
            {
                continue;
            }

            RgbaImage sheetImage;
            try
            {
                sheetImage = XnbFile.ReadTexture(file.Bytes, file.Path).Image;
            }
            catch (InvalidDataException ex)
            {
                skipped.Add($"{asset}: {ex.Message}");
                continue;
            }
            var (width, height) = (sheetImage.Width, sheetImage.Height);

            // A zero dimension means "one sprite per file" — a building, or a sheet that only
            // makes sense whole.
            var declared = StardewSheets.CellFor(asset, family);
            var cellWidth = declared.Width == 0 ? width : declared.Width;
            var cellHeight = declared.Height == 0 ? height : declared.Height;
            // A banded sheet's rows each have their own height — no uniform grid exists for
            // it, and slicing one uniformly puts pieces of two sprites into a single tile.
            var bands = StardewSheets.BandsFor(asset);
            if (bands is not null && bands.Sum() != height)
            {
                skipped.Add($"{asset}: row bands sum to {bands.Sum()}, sheet is {height} tall");
                continue;
            }
            if (width % cellWidth != 0 || (bands is null && height % cellHeight != 0))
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
            var sheet = new Sheet(asset, file.Bytes, width, height, cellWidth, cellHeight,
                                  columns, bands);
            _sheets[key] = sheet;
            for (var cell = 0; cell < columns * sheet.Rows; cell++)
            {
                var (x, y, w, h) = sheet.RectOf(cell);
                if (IsBlank(sheetImage, x, y, w, h, family.Kind))
                {
                    blankCells++;
                    continue;
                }
                _tiles.Add(new GameTile(
                    StardewSheets.TileId(key, cell), family.Kind,
                    TileUnits.For(w, h, StardewGame.WorldTilePixels)));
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
        BlankCellsSkipped = blankCells;
    }

    /// <summary>Grid slots that held no art and so produced no tile. Reported rather than
    /// silent: a sheet whose villager is missing three walk frames should be explicable, and
    /// the number is how anyone would notice the rule had gone wrong.</summary>
    public int BlankCellsSkipped { get; }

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
        var sheetKey = StardewSheets.SheetKeyOf(tileId);
        var slot = _decodedSheets.FindIndex(entry => entry.Key == sheetKey);
        RgbaImage image;
        if (slot >= 0)
        {
            image = _decodedSheets[slot].Image;
            if (slot != _decodedSheets.Count - 1)
            {
                _decodedSheets.RemoveAt(slot);
                _decodedSheets.Add((sheetKey, image));
            }
        }
        else
        {
            image = XnbFile.ReadTexture(sheet.Bytes, sheet.Asset).Image;
            _decodedSheets.Add((sheetKey, image));
            if (_decodedSheets.Count > DecodedSheetsKept)
            {
                _decodedSheets.RemoveAt(0);
            }
        }
        var (x, y, w, h) = sheet.RectOf(cell);
        return image.Crop(x, y, w, h);
    }

    public IReadOnlyDictionary<string, SheetLayout> SheetLayouts =>
        _sheets.ToDictionary(
            pair => pair.Key,
            pair => new SheetLayout(pair.Value.Asset, pair.Value.Width, pair.Value.Height,
                                    pair.Value.CellWidth, pair.Value.CellHeight, pair.Value.Columns,
                                    pair.Value.Bands),
            StringComparer.Ordinal);

    /// <summary>Whether a cell holds no art, and so should never have become a tile.
    ///
    /// Sheets are fixed grids and villagers do not all have the same number of expressions or
    /// animations, so slots go unused — 5.9% of a full import. They are not a decoding failure;
    /// the source really is blank. Two signals, and only two, because the third candidate is a
    /// trap:
    ///
    /// <list type="bullet">
    /// <item>Nothing visible at all. Definitive in any family — a cell with no opaque pixel
    /// cannot be art.</item>
    /// <item>One flat colour, <b>and only for a cutout</b>. A cutout is a subject standing on
    /// transparency, so a single opaque colour edge to edge has no subject in it.</item>
    /// </list>
    ///
    /// The trap is applying that second rule to <see cref="TileKind.Full"/> tiles. Stardew's
    /// terrain sheets hold plenty of legitimately flat squares — translucent water, plain grass,
    /// solid dark voids — and dropping them would quietly delete real art from the pack. Measured
    /// against a real install: 145 flat terrain tiles that are all genuine, against 133 flat
    /// cutouts that are all padding.</summary>
    private static bool IsBlank(RgbaImage sheet, int x, int y, int width, int height, TileKind kind)
    {
        var first = sheet.Offset(x, y);
        var uniform = true;
        var invisible = true;
        for (var row = 0; row < height; row++)
        {
            var offset = sheet.Offset(x, y + row);
            for (var column = 0; column < width; column++, offset += 4)
            {
                if (sheet.Pixels[offset + 3] != 0)
                {
                    invisible = false;
                }
                if (uniform && (
                        sheet.Pixels[offset] != sheet.Pixels[first] ||
                        sheet.Pixels[offset + 1] != sheet.Pixels[first + 1] ||
                        sheet.Pixels[offset + 2] != sheet.Pixels[first + 2] ||
                        sheet.Pixels[offset + 3] != sheet.Pixels[first + 3]))
                {
                    uniform = false;
                }
                if (!invisible && !uniform)
                {
                    return false; // has content and varies: art, decided early
                }
            }
        }
        return invisible || (uniform && kind == TileKind.Cutout);
    }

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
        int Columns,
        int[]? Bands = null)
    {
        /// <summary>A cell's pixel rectangle — rows are uniform unless the sheet declares
        /// bands, in which case each row has its own height.</summary>
        public (int X, int Y, int W, int H) RectOf(int cell)
        {
            var row = cell / Columns;
            var y = Bands is null ? row * CellHeight : Bands.Take(row).Sum();
            var height = Bands is null ? CellHeight : Bands[row];
            return (cell % Columns * CellWidth, y, CellWidth, height);
        }

        public int Rows => Bands?.Length ?? Height / CellHeight;
    }
}

