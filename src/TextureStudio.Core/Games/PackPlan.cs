namespace TextureStudio.Core.Games;

/// <summary>What an installable pack contains. Planning is pure: the game decides which files
/// exist, where they go and what has to happen to the art, while the caller does the reading,
/// transforming and writing. That is what lets the same plan drive the Pack CLI and the
/// browser, which have nothing else in common.</summary>
/// <param name="Entries">One per file the pack will contain.</param>
/// <param name="SkippedTileKeys">Tiles that could have produced a file but had no usable art
/// — reported rather than silently dropped, so a half-finished pack is obvious.</param>
public sealed record PackPlan(
    IReadOnlyList<PackEntry> Entries,
    IReadOnlyList<string> SkippedTileKeys)
{
    public static readonly PackPlan Empty = new([], []);

    /// <summary>How many placements are synthesized rather than copied — worth reporting,
    /// because they are art the user never drew.</summary>
    public int TransformedCount =>
        Entries.Sum(entry => entry.Placements.Count(p => p.Transform != PackTransform.None));
}

/// <summary>One file in a pack, made of one or more redraws.
///
/// Two shapes, because games come in two shapes. A game whose engine loads one texture per file
/// (Blake Stone probing <c>wall_00000013.png</c>) produces entries with a single placement and
/// no canvas: the file simply is that redraw. A game whose engine loads sprite sheets (Stardew
/// Valley, where one PNG holds every frame of a villager's walk cycle) produces entries with a
/// canvas and a placement per frame, and the file has to be stitched back together.</summary>
/// <param name="Path">Pack-relative and forward-slashed, e.g. "aog/wall_00000013.png" or
/// "assets/Characters/Abigail.png".</param>
/// <param name="Placements">The redraws that supply its pixels, in paint order.</param>
/// <param name="Canvas">Size of the file in pack pixels. Null means the single placement's own
/// art decides the size — the only form a one-texture-per-file game needs.</param>
public sealed record PackEntry(
    string Path,
    IReadOnlyList<PackPlacement> Placements,
    PackSize? Canvas = null)
{
    /// <summary>The one-redraw-per-file case, which is most of them.</summary>
    public PackEntry(string path, string sourceTileKey, PackTransform transform = PackTransform.None)
        : this(path, [new PackPlacement(sourceTileKey, transform)])
    {
    }
}

/// <summary>One tile's contribution to a packed file.</summary>
/// <param name="SourceTileKey">Whose art supplies the pixels. Not always the tile the file is
/// for: a derived dark variant has no art of its own and is made from its light source's.</param>
/// <param name="Transform">What happens to those pixels on the way out.</param>
/// <param name="Target">Where the art lands, in pack pixels, resampled to fit. Null when the
/// art is the whole file at its own size.</param>
/// <param name="Source">Which copy of the tile to read.</param>
public sealed record PackPlacement(
    string SourceTileKey,
    PackTransform Transform = PackTransform.None,
    PackRect? Target = null,
    PackSource Source = PackSource.Redraw);

/// <summary>Which copy of a tile's art a placement reads.</summary>
public enum PackSource
{
    /// <summary>The redraw. Every placement a one-texture-per-file game plans is one of
    /// these.</summary>
    Redraw,

    /// <summary>The tile's original art, scaled up to fill its target. Only sheet-stitching
    /// games need this, and they need it badly: a sheet is replaced whole, so a frame left out
    /// because nobody redrew it yet would be a transparent hole in game rather than the
    /// original sprite. Filling the gaps with upscaled originals is what makes a partly
    /// redrawn pack usable instead of broken.</summary>
    Original,
}

/// <summary>A size in pack pixels.</summary>
public sealed record PackSize(int Width, int Height);

/// <summary>The grid of one source sprite sheet, in the game's own pixels.
///
/// Recorded per workspace at import (see <see cref="Model.Project.SheetLayouts"/>) because a
/// sheet-stitching game has to put a sheet back together at pack time, when the game's own files
/// may be nowhere in reach.</summary>
/// <param name="Asset">The engine's name for the sheet, without extension, and the path the
/// packed file takes inside the pack — e.g. "Characters/Abigail".</param>
/// <param name="RowBands">Per-row cell heights for a sheet whose rows are NOT uniform —
/// the shadow-figure sheet stacks a 48px walk band over an 80px band, and slicing it on any
/// uniform grid puts two different sprites into one tile. Null means every row is
/// <paramref name="CellHeight"/> tall, which is every ordinary sheet.</param>
public sealed record SheetLayout(
    string Asset,
    int Width,
    int Height,
    int CellWidth,
    int CellHeight,
    int Columns,
    IReadOnlyList<int>? RowBands = null)
{
    public int Rows => RowBands?.Count ?? Height / CellHeight;

    public int CellCount => Columns * Rows;

    /// <summary>Where a cell lands in a packed sheet drawn at <paramref name="scale"/>.</summary>
    public PackRect TargetOf(int cell, int scale)
    {
        var row = cell / Columns;
        var y = RowBands is null ? row * CellHeight : RowBands.Take(row).Sum();
        var height = RowBands is null ? CellHeight : RowBands[row];
        return new(
            cell % Columns * CellWidth * scale,
            y * scale,
            CellWidth * scale,
            height * scale);
    }
}

/// <summary>A rectangle in pack pixels.</summary>
public sealed record PackRect(int X, int Y, int Width, int Height);

/// <summary>How a source redraw becomes a packed texture.</summary>
public enum PackTransform
{
    /// <summary>Write the redraw as it is.</summary>
    None,

    /// <summary>Darken it with the project's <see cref="Model.DarkParams"/>. All redraws are
    /// drawn light by pipeline convention, so every dark variant is synthesized here.</summary>
    Darken,
}

/// <summary>Where to get the source port and how to point it at a finished pack.
///
/// Links rather than spelled-out commands: the command line differs per platform and per
/// release and goes stale in this repo, whereas the port's own documentation does not.</summary>
/// <param name="PortName">The source port or loader mod that consumes the pack, e.g.
/// "BStone".</param>
/// <param name="PortUrl">Where to download it.</param>
/// <param name="PackInstructionsUrl">The port's own documentation for loading a pack.</param>
/// <param name="ExtraStep">A step the port's mod documentation does not cover but the pack
/// needs anyway, phrased as an instruction; null when there is none.</param>
/// <param name="ExtraStepUrl">Documentation for <paramref name="ExtraStep"/>, if any.</param>
public sealed record InstallGuide(
    string PortName,
    string PortUrl,
    string PackInstructionsUrl,
    string? ExtraStep = null,
    string? ExtraStepUrl = null);
