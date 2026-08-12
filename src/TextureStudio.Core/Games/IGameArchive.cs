using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games;

/// <summary>One tile a game exposes: its id, and how the pipeline must treat it.</summary>
/// <param name="Id">Short, opaque and stable — <c>w22</c>, <c>s53</c>. The app carries it
/// around and never parses it; only the game knows what the characters mean.</param>
/// <param name="Kind">Which pipeline treatment this tile needs.</param>
public sealed record GameTile(string Id, TileKind Kind);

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
