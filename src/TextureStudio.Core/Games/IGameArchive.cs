using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games;

/// <summary>How much of the game's own grid one tile covers.
///
/// A sprite is never split across cells, so a tile that is taller or wider than the grid's unit
/// says so here instead — a Stardew villager frame is 1x2, a portrait 4x4, a barn 7x8. Every
/// Blake Stone tile is 1x1, which is what a game whose art is all one size looks like.
///
/// This is a <i>footprint</i>, not the art's exact size: a sprite whose pixels are not a whole
/// number of units rounds up, and the spare space is padding rather than a stretched image. The
/// exact pixels are the archive's business and stay exact.</summary>
public readonly record struct TileUnits(int X, int Y)
{
    /// <summary>One unit square — the whole of a game whose tiles are uniform.</summary>
    public static readonly TileUnits Single = new(1, 1);

    /// <summary>The footprint a sprite of this pixel size needs on a grid of
    /// <paramref name="unitPixels"/>-pixel units. Rounds up, and never to zero.</summary>
    public static TileUnits For(int width, int height, int unitPixels)
    {
        if (unitPixels <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(unitPixels), unitPixels, "Units are at least 1px.");
        }
        return new TileUnits(
            Math.Max(1, (width + unitPixels - 1) / unitPixels),
            Math.Max(1, (height + unitPixels - 1) / unitPixels));
    }

    public int Area => X * Y;

    public override string ToString() => $"{X}×{Y}";
}

/// <summary>One tile a game exposes: its id, how the pipeline must treat it, and how much of
/// the game's grid it covers.</summary>
/// <param name="Id">Short, opaque and stable — <c>w22</c>, <c>s53</c>. The app carries it
/// around and never parses it; only the game knows what the characters mean.</param>
/// <param name="Kind">Which pipeline treatment this tile needs.</param>
/// <param name="Units">Grid footprint; defaults to 1x1, which is right for any game whose art
/// is a single size.</param>
public sealed record GameTile(string Id, TileKind Kind, TileUnits Units = default)
{
    /// <summary>A default-constructed <see cref="TileUnits"/> is 0x0, which no tile is — so an
    /// unset one reads as the single unit that games with uniform art all want.</summary>
    public TileUnits Units { get; init; } = Units == default ? TileUnits.Single : Units;
}

/// <summary>One kind of art a user can choose to import or skip.</summary>
/// <param name="Id">Stable and persisted in <see cref="Model.Project.ImportGroups"/>.</param>
/// <param name="Label">Short name for the checkbox, e.g. "Characters".</param>
/// <param name="Description">What it covers and roughly how much of it there is — the size is
/// the point, since that is what the user is deciding about.</param>
public sealed record ImportGroup(string Id, string Label, string Description);

/// <summary>One file the studio reads a game's art out of.</summary>
/// <param name="Path">Relative to the copy of the game it came from, forward-slashed —
/// "VSWAP.BS6", or "Content/Characters/Abigail.xnb". Also the path it is mirrored to inside the
/// workspace's <c>source/</c> folder, so it has to be a legal relative path.</param>
/// <param name="Bytes">The file's contents.</param>
public sealed record GameAssetFile(string Path, byte[] Bytes);

/// <summary>An opened game asset container: the studio's read side of the source art.
///
/// <see cref="Tiles"/> is the game's own enumeration, already filtered to the slots that
/// actually hold art. Its order is canonical — the studio sorts frames by position in this
/// list, so "engine order" costs the game nothing to express beyond listing tiles in it.
///
/// "Container" is not always a file. Blake Stone's is one VSWAP; Stardew Valley's is a few
/// hundred XNBs under a Content folder, each holding a sprite sheet that the archive cuts into
/// individual tiles. Both look the same from here.</summary>
public interface IGameArchive
{
    /// <summary>What the archive was opened from — shown in status lines and used for edition
    /// detection. A file name for a single-file game, a folder name for a multi-file one.</summary>
    string SourceName { get; }

    /// <summary>Every tile the archive holds, in the game's own order.</summary>
    IReadOnlyList<GameTile> Tiles { get; }

    /// <summary>Decode one tile to RGBA. Cutouts carry alpha; full frames are opaque.</summary>
    RgbaImage Decode(string tileId);

    /// <summary>Grids of the sprite sheets these tiles were cut out of, keyed by sheet id.
    ///
    /// Empty for a game whose art is one texture per file — there is no sheet to record and
    /// nothing to put back together. A sheet-stitching game fills this, and the caller persists
    /// it into the workspace so packing works without the game's own files (see
    /// <see cref="Model.Project.SheetLayouts"/>).</summary>
    IReadOnlyDictionary<string, SheetLayout> SheetLayouts { get; }
}
