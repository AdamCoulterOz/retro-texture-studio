using TextureStudio.Core.Games;
using TextureStudio.Core.Model;

namespace TextureStudio.Core.Imaging;

public enum ReservedCorner { None, BottomLeft, BottomRight, TopLeft, TopRight }

/// <summary>One planned cell. <paramref name="Kind"/> travels with it so the slicer can
/// treat cutouts differently without knowing which game minted the id, and
/// <paramref name="Units"/> so a reader of the manifest alone can tell a 1x2 sprite from a
/// square one.</summary>
/// <summary>A joined block for layout: member keys in reading order, butted left-to-right
/// or stacked top-to-bottom.</summary>
public sealed record JoinRun(IReadOnlyList<string> Keys, bool Vertical = false, int Columns = 0);

public sealed record SheetCell(
    int CellIndex, string TileKey, int X, int Y, int W, int H, bool Seamless = false,
    TileKind Kind = TileKind.Full, TileUnits Units = default, bool SeamlessVertical = false,
    string? RunLead = null)
{
    public TileUnits Units { get; init; } = Units == default ? TileUnits.Single : Units;
}

/// <summary>A planned sheet plus the empty grid slots left over — the app renders the
/// platter directly from this so the preview always matches the composed sheet.</summary>
public sealed record PlannedLayout(SheetManifest Manifest, IReadOnlyList<(int X, int Y)> Ghosts, int Side);

/// <param name="UnitPx">Pixel size of one grid unit on this sheet. A 1x1 tile is this square;
/// a 1x2 tile is this wide and two of these (plus the gutter between) tall.</param>
public sealed record SheetManifest(
    int CanvasWidth,
    int CanvasHeight,
    int Columns,
    int Rows,
    int UnitPx,
    int GutterPx,
    ReservedCorner Reserved,
    IReadOnlyList<SheetCell> Cells);

/// <summary>Lays tiles out on the game's own grid.
///
/// Every position here is in <i>units</i> — a tile is 1x1, 1x2, 4x4 or 7x8 — and a unit is
/// <c>unitPx</c> pixels on the composed sheet. That is what lets one generation setting mean the
/// same thing to a 16px terrain tile and a 112px barn: they differ in how many units they cover,
/// not in how big a unit is.
///
/// A game whose art is all one size gives every tile 1x1, and the packer below then does exactly
/// what the plain square-grid version did before units existed — a test pins that, because
/// Blake Stone's layout must not move.</summary>
public static class SheetComposer
{
    public const byte BgLevel = 32;

    /// <summary>The matte a cutout cell is filled with before its art goes in.
    ///
    /// It has to reach the cell's own edges rather than just the art's. The slicer finds a cell
    /// by detecting its content box and keys it by flooding in from the border, and both of
    /// those read the cell edge — so a cell letterboxed with sheet background makes detection
    /// miss by the height of the bands and hands the keyer a dark border with no matte in it,
    /// which is a sprite that arrives still sitting on magenta.</summary>
    public const byte MatteR = 255;
    public const byte MatteG = 0;
    public const byte MatteB = 255;

    /// <summary>Every tile is 1x1 — the lookup a uniform game wants.</summary>
    public static TileUnits Uniform(string tileKey) => TileUnits.Single;

    /// <summary>Smallest square cell grid that fits <paramref name="count"/> tiles.</summary>
    public static int SquareSide(int count) => (int)Math.Ceiling(Math.Sqrt(Math.Max(1, count)));

    /// <summary>Edge of the sheet a grid of <paramref name="sideUnits"/> units composes to.
    /// Public because choosing a generation factor means asking this before planning.</summary>
    public static int CanvasFor(int sideUnits, int unitPx, int gutterPx) =>
        gutterPx + sideUnits * (unitPx + gutterPx);

    /// <summary>Where grid column/row <paramref name="index"/> starts, in sheet pixels.</summary>
    private static int GridPos(int index, int unitPx, int gutterPx) =>
        gutterPx + index * (unitPx + gutterPx);

    /// <summary>Pixel span of <paramref name="units"/> grid cells, gutters between them
    /// included — so a 2-unit tile reaches exactly as far as two 1-unit tiles side by
    /// side.</summary>
    private static int Span(int units, int unitPx, int gutterPx) =>
        units * unitPx + (units - 1) * gutterPx;

    /// <summary>Pure layout math — cell placement without touching pixels, on a plain
    /// square grid with a gutter around every cell. Seamless runs are
    /// <see cref="PlanLayoutRuns"/>'s job; this is the simple case the app never needs
    /// (it plans with runs and composes browser-side) but the slicer tests build on.</summary>
    public static SheetManifest PlanLayout(
        IReadOnlyList<string> keys,
        int unitPx,
        int gutterPx,
        Func<string, TileUnits>? unitsOf = null)
    {
        if (keys.Count == 0)
        {
            throw new ArgumentException("Need at least one tile.");
        }
        return PlanLayoutRuns(keys, unitPx, gutterPx, null, unitsOf).Manifest;
    }

    /// <summary>The manifest's cells regrouped for composing: each seamless run of butted
    /// cells (same row, edges touching) is one group, every other cell a group of its own.
    /// A cutout run must be composed as ONE image — stitched, then matted once — because
    /// matting each member separately puts a band of matte through the middle of what the
    /// join promised was a single continuous sprite.</summary>
    public static List<List<SheetCell>> ComposeGroups(IReadOnlyList<SheetCell> cells)
    {
        // LIST order, never CellIndex order: the packer emits a run's members consecutively,
        // but a VERTICAL run's indexes are a whole row apart — sorting by index interleaves
        // other cells between the members and silently breaks the group, which is exactly
        // how joined halves ended up composed as separate cells.
        //
        // New manifests name each member's run by its lead key (RunLead), which is the only
        // thing that survives a GRID: geometry walking cannot tell a grid's second row from
        // an unrelated cell that happens to sit flush below. Manifests stored before
        // RunLead existed fall back to the old geometric walk.
        var ordered = cells.ToList();
        var groups = new List<List<SheetCell>>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var group = new List<SheetCell> { ordered[i] };
            if (ordered[i].RunLead is { } lead)
            {
                while (i + 1 < ordered.Count && ordered[i + 1].RunLead == lead)
                {
                    group.Add(ordered[++i]);
                }
            }
            else
            {
                while (ordered[i].Seamless && i + 1 < ordered.Count &&
                       ordered[i + 1].Seamless && ordered[i + 1].RunLead is null &&
                       (group[^1].SeamlessVertical
                           ? ordered[i + 1].X == group[^1].X &&
                             ordered[i + 1].Y == group[^1].Y + group[^1].H
                           : ordered[i + 1].Y == group[^1].Y &&
                             ordered[i + 1].X == group[^1].X + group[^1].W))
                {
                    group.Add(ordered[++i]);
                }
            }
            groups.Add(group);
        }
        return groups;
    }

    /// <summary>Butt a run's member images into one — left to right on a shared baseline,
    /// or top to bottom on a shared left edge for a vertical run. Mixed footprints sit on
    /// the bottom/left edge, matching how the layout places cells.</summary>
    public static RgbaImage StitchRun(IReadOnlyList<RgbaImage> members, bool vertical = false)
    {
        if (vertical)
        {
            var width = members.Max(m => m.Width);
            var stacked = new RgbaImage(width, members.Sum(m => m.Height));
            var stackY = 0;
            foreach (var member in members)
            {
                stacked.Paste(member, 0, stackY);
                stackY += member.Height;
            }
            return stacked;
        }
        var height = members.Max(m => m.Height);
        var stitched = new RgbaImage(members.Sum(m => m.Width), height);
        var x = 0;
        foreach (var member in members)
        {
            stitched.Paste(member, x, height - member.Height);
            x += member.Width;
        }
        return stitched;
    }

    /// <summary>Grid stitch — the double join: members row-major, each band butted
    /// left-to-right, bands stacked top-to-bottom. One column is a vertical run and a
    /// single row a horizontal one, so every join is this with a different column count.</summary>
    public static RgbaImage StitchGrid(IReadOnlyList<RgbaImage> members, int columns)
    {
        if (columns >= members.Count)
        {
            return StitchRun(members, vertical: false);
        }
        if (columns <= 1)
        {
            return StitchRun(members, vertical: true);
        }
        var bands = members.Chunk(columns)
            .Select(band => StitchRun(band, vertical: false))
            .ToList();
        return StitchRun(bands, vertical: true);
    }

    /// <summary>Run-aware layout: seamless runs (contiguous slices of <paramref name="keys"/>)
    /// are butted edge-to-edge and never wrap across rows; everything else gets normal gutters.
    /// After a run the cursor resumes at the next nominal grid column, so the saved gutters
    /// accumulate as a visible gap at the run's end. The grid stays square and at least as
    /// wide as the widest single tile or run.</summary>
    /// <param name="unitsOf">A tile's grid footprint; null means every tile is 1x1.</param>
    public static PlannedLayout PlanLayoutRuns(
        IReadOnlyList<string> keys,
        int unitPx,
        int gutterPx,
        IReadOnlyList<JoinRun>? joins = null,
        Func<string, TileUnits>? unitsOf = null,
        Func<string, TileKind>? kindOf = null)
    {
        var units = unitsOf ?? Uniform;
        var runStart = new Dictionary<string, (int Count, bool Vertical, int Columns)>();
        var maxRun = 1;
        foreach (var join in joins ?? [])
        {
            if (join.Keys.Count < 2)
            {
                continue;
            }
            runStart[join.Keys[0]] = (join.Keys.Count, join.Vertical, join.Columns);
            // A horizontal run is as wide as its members together; a vertical one only as
            // wide as its widest member (its length grows the sheet's rows instead); a
            // grid as wide as its widest column of each rank summed.
            maxRun = Math.Max(maxRun, join.Columns > 1 && join.Columns < join.Keys.Count
                ? Enumerable.Range(0, join.Columns).Sum(c =>
                    join.Keys.Where((_, m) => m % join.Columns == c).Max(key => units(key).X))
                : join.Vertical
                    ? join.Keys.Max(key => units(key).X)
                    : join.Keys.Sum(key => units(key).X));
        }

        // The sheet must be at least as wide as the widest thing going on it, and roomy enough
        // for the total area. Area rather than count: sixteen 1x1 tiles and one 4x4 need the
        // same square.
        var totalArea = keys.Sum(key => units(key).Area);
        var widest = keys.Count == 0 ? 1 : keys.Max(key => Math.Max(units(key).X, units(key).Y));
        var side = Math.Max(Math.Max(SquareSide(totalArea), maxRun), widest);

        while (true)
        {
            var (cells, ghosts, rowsUsed) =
                PackRuns(keys, side, unitPx, gutterPx, runStart, units, kindOf);
            if (rowsUsed <= side)
            {
                var size = CanvasFor(side, unitPx, gutterPx);
                var manifest = new SheetManifest(size, size, side, side, unitPx, gutterPx,
                    ReservedCorner.None, cells);
                return new PlannedLayout(manifest, ghosts, side);
            }
            side++;
        }
    }

    /// <summary>First-fit packing over a unit grid.
    ///
    /// Scanning row-major for the first free box keeps a uniform sheet in exactly the order the
    /// old column cursor produced, while giving a 1x2 or 4x4 tile somewhere it actually fits.
    /// Occupancy is tracked per unit cell because a tall tile leaves the row below it partly
    /// used, which a cursor cannot express.</summary>
    private static (List<SheetCell> Cells, List<(int X, int Y)> Ghosts, int RowsUsed) PackRuns(
        IReadOnlyList<string> keys, int side, int unitPx, int gutterPx,
        IReadOnlyDictionary<string, (int Count, bool Vertical, int Columns)> runStart,
        Func<string, TileUnits> unitsOf, Func<string, TileKind>? kindOf)
    {
        var occupied = new List<bool[]>();
        var cells = new List<SheetCell>();

        bool Fits(int row, int col, int w, int h)
        {
            if (col + w > side)
            {
                return false;
            }
            for (var r = row; r < row + h; r++)
            {
                if (r >= occupied.Count)
                {
                    continue; // rows beyond the end are free by definition
                }
                for (var c = col; c < col + w; c++)
                {
                    if (occupied[r][c])
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        void Occupy(int row, int col, int w, int h)
        {
            while (occupied.Count < row + h)
            {
                occupied.Add(new bool[side]);
            }
            for (var r = row; r < row + h; r++)
            {
                for (var c = col; c < col + w; c++)
                {
                    occupied[r][c] = true;
                }
            }
        }

        // Placement never moves backwards. Reading order is load-bearing: the prompt lists cells
        // in this order and the model is asked to keep every one where it is, so a small tile
        // backfilling a gap left earlier would renumber the sheet against its own instructions.
        // Searching forward from the last placement keeps order while still letting a 1x1 sit
        // beside a 1x2 in the same band.
        (int Row, int Col) FirstFitFrom(int fromRow, int fromCol, int w, int h)
        {
            for (var row = fromRow; ; row++)
            {
                for (var col = row == fromRow ? fromCol : 0; col + w <= side; col++)
                {
                    if (Fits(row, col, w, h))
                    {
                        return (row, col);
                    }
                }
            }
        }

        var i = 0;
        int cursorRow = 0, cursorCol = 0;
        while (i < keys.Count)
        {
            var (runLength, runVertical, runColumns) =
                runStart.TryGetValue(keys[i], out var join) && i + join.Count <= keys.Count
                    ? join
                    : (1, false, 0);
            var members = keys.Skip(i).Take(runLength).ToList();
            // A GRID run (the double join) sizes by per-column widths and per-row heights,
            // members row-major; flat runs keep the original sum/max arithmetic untouched.
            var gridCols = runColumns > 1 && runColumns < runLength ? runColumns : 0;
            int[] colWidths = [], rowHeights = [];
            int widthUnits, heightUnits;
            if (gridCols > 0)
            {
                colWidths = new int[gridCols];
                rowHeights = new int[(members.Count + gridCols - 1) / gridCols];
                for (var m = 0; m < members.Count; m++)
                {
                    var u = unitsOf(members[m]);
                    colWidths[m % gridCols] = Math.Max(colWidths[m % gridCols], u.X);
                    rowHeights[m / gridCols] = Math.Max(rowHeights[m / gridCols], u.Y);
                }
                widthUnits = colWidths.Sum();
                heightUnits = rowHeights.Sum();
            }
            else
            {
                widthUnits = runVertical
                    ? members.Max(key => unitsOf(key).X)
                    : members.Sum(key => unitsOf(key).X);
                heightUnits = runVertical
                    ? members.Sum(key => unitsOf(key).Y)
                    : members.Max(key => unitsOf(key).Y);
            }
            if (widthUnits > side)
            {
                // A run wider than the sheet cannot butt; fall back to placing its members
                // individually rather than dropping them.
                runLength = 1;
                runVertical = false;
                gridCols = 0;
                members = [keys[i]];
                widthUnits = unitsOf(keys[i]).X;
                heightUnits = unitsOf(keys[i]).Y;
            }

            var (row, col) = FirstFitFrom(cursorRow, cursorCol, widthUnits, heightUnits);
            Occupy(row, col, widthUnits, heightUnits);
            (cursorRow, cursorCol) = (row, col);

            var seamless = members.Count > 1;
            if (gridCols > 0)
            {
                // Grid members butt on BOTH axes: each sits at the prefix sum of the column
                // widths and row heights before it, no gutters inside the block.
                for (var m = 0; m < members.Count; m++)
                {
                    var key = members[m];
                    var tileUnits = unitsOf(key);
                    var colOffset = colWidths.Take(m % gridCols).Sum();
                    var rowOffset = rowHeights.Take(m / gridCols).Sum();
                    cells.Add(new SheetCell(
                        (row + rowOffset) * side + col + colOffset,
                        key,
                        GridPos(col, unitPx, gutterPx) + colOffset * unitPx,
                        GridPos(row, unitPx, gutterPx) + rowOffset * unitPx,
                        tileUnits.X * unitPx, tileUnits.Y * unitPx,
                        Seamless: true, kindOf?.Invoke(key) ?? TileKind.Full, tileUnits,
                        SeamlessVertical: false, RunLead: members[0]));
                }
                i += runLength;
                continue;
            }
            var offsetUnits = 0;
            foreach (var key in members)
            {
                var tileUnits = unitsOf(key);
                // Run members butt: each starts a whole number of units along with no gutter
                // between them, which is what makes a mural flow across the join. A vertical
                // run advances down instead of across.
                var x = !seamless
                    ? GridPos(col + offsetUnits, unitPx, gutterPx)
                    : runVertical
                        ? GridPos(col, unitPx, gutterPx)
                        : GridPos(col, unitPx, gutterPx) + offsetUnits * unitPx;
                var y = seamless && runVertical
                    ? GridPos(row, unitPx, gutterPx) + offsetUnits * unitPx
                    : GridPos(row, unitPx, gutterPx);
                var w = seamless && !runVertical
                    ? tileUnits.X * unitPx
                    : Span(tileUnits.X, unitPx, gutterPx);
                var h = seamless && runVertical
                    ? tileUnits.Y * unitPx
                    : Span(tileUnits.Y, unitPx, gutterPx);
                cells.Add(new SheetCell(
                    runVertical ? (row + offsetUnits) * side + col : row * side + col + offsetUnits,
                    key, x, y, w, h,
                    seamless, kindOf?.Invoke(key) ?? TileKind.Full, tileUnits,
                    SeamlessVertical: seamless && runVertical,
                    RunLead: seamless ? members[0] : null));
                offsetUnits += runVertical ? tileUnits.Y : tileUnits.X;
            }
            i += runLength;
        }

        var ghosts = new List<(int X, int Y)>();
        for (var row = 0; row < side; row++)
        {
            for (var col = 0; col < side; col++)
            {
                if (row >= occupied.Count || !occupied[row][col])
                {
                    ghosts.Add((GridPos(col, unitPx, gutterPx), GridPos(row, unitPx, gutterPx)));
                }
            }
        }
        return (cells, ghosts, occupied.Count);
    }

    public static (RgbaImage Sheet, SheetManifest Manifest) Compose(
        IReadOnlyList<(string Key, RgbaImage Image)> tiles,
        int unitPx,
        int gutterPx,
        Func<string, TileUnits>? unitsOf = null)
    {
        var manifest = PlanLayout(tiles.Select(t => t.Key).ToList(), unitPx, gutterPx, unitsOf);
        var sheet = new RgbaImage(manifest.CanvasWidth, manifest.CanvasHeight);
        sheet.Fill(BgLevel, BgLevel, BgLevel);
        var byKey = manifest.Cells.ToDictionary(cell => cell.TileKey);
        foreach (var (key, image) in tiles)
        {
            var cell = byKey[key];
            var (scaled, dx, dy) = FitInto(image, cell.W, cell.H);
            if (cell.Kind == TileKind.Cutout && (scaled.Width != cell.W || scaled.Height != cell.H))
            {
                // See MatteFill: a cutout's cell has to be matte edge to edge, or the slicer
                // detects the art's box instead of the cell's and the keyer floods a background
                // that is not the matte.
                var matte = new RgbaImage(cell.W, cell.H);
                matte.Fill(MatteR, MatteG, MatteB);
                matte.Paste(scaled, dx, dy);
                scaled = matte;
                (dx, dy) = (0, 0);
            }
            sheet.Paste(scaled, cell.X + dx, cell.Y + dy);
        }
        return (sheet, manifest);
    }

    /// <summary>Scale art into a cell without distorting it, and say where to put it.
    ///
    /// A whole-number scale takes the nearest-neighbour path so pixel art stays pixel art. The
    /// aspect is preserved even when the cell's is different — a sprite whose pixels are not a
    /// whole number of units (Stardew's 16x24 Dwarf in a 1x2 box) is centred with the remainder
    /// left as background, because stretching it to fill would redraw the game wrong in a way
    /// nobody would notice until it was in-engine.</summary>
    public static (RgbaImage Image, int OffsetX, int OffsetY) FitInto(
        RgbaImage image, int cellWidth, int cellHeight)
    {
        if (image.Width == cellWidth && image.Height == cellHeight)
        {
            return (image, 0, 0);
        }
        var scale = Math.Min((double)cellWidth / image.Width, (double)cellHeight / image.Height);
        var whole = (int)Math.Floor(scale);
        var scaled = whole >= 1 && Math.Abs(scale - whole) < 1e-9
            ? image.ScaleNearest(whole)
            : image.Resample(
                Math.Max(1, (int)Math.Round(image.Width * scale)),
                Math.Max(1, (int)Math.Round(image.Height * scale)));
        return (scaled, (cellWidth - scaled.Width) / 2, (cellHeight - scaled.Height) / 2);
    }
}
