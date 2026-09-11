using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games;

/// <summary>A source game the studio can redraw textures for. Everything the pipeline needs
/// that is <i>not</i> shared across games lives behind this interface: how to open the game's
/// asset container, which editions exist, the engine's light/dark convention, where a packed
/// texture belongs inside a mod directory, and how to install the result.
///
/// To add a game: implement this plus <see cref="IGameArchive"/> (and optionally
/// <see cref="IGameMetadata"/>), then add it to <see cref="GameCatalog"/>'s built-in list.
/// Everything downstream — sheets, prompts, slicing, keying, placement, packing — is already
/// game-agnostic and needs no changes.</summary>
public interface IGame
{
    /// <summary>Stable identifier persisted as <see cref="Project.GameId"/>. Never change it
    /// for a shipped game, or existing workspaces stop resolving to it.</summary>
    string Id { get; }

    /// <summary>Display name, e.g. "Blake Stone".</summary>
    string Name { get; }

    /// <summary>One line for the game chooser: what this plugin covers.</summary>
    string Description { get; }

    /// <summary>Releases that share this game's formats. The pack directory and the engine
    /// reference table are both chosen per edition.</summary>
    IReadOnlyList<GameEdition> Editions { get; }

    /// <summary>Side of one grid unit in the game's own pixels — the size a
    /// <see cref="TileUnits"/> of 1x1 stands for.
    ///
    /// For a game whose art is all one size this is simply that size, and every tile is 1x1.
    /// For a game of mixed sizes it is the grid they are built on (Stardew's 16px world tile),
    /// so a 16x32 villager frame is 1x2 rather than two tiles.
    ///
    /// It is also what makes generation resolution a <i>factor</i> rather than a pixel count:
    /// a cell goes out at <c>UnitPixels × units × UpscaleFactor</c>, so one setting means the
    /// same thing to a 16px sprite and a 112px building.</summary>
    int UnitPixels { get; }

    /// <summary>File-picker accept list for the import control, e.g. ".BS6,.VSI".</summary>
    string ImportAccept { get; }

    /// <summary>What the user has to supply, e.g. "VSWAP.BS6 (Aliens of Gold) or VSWAP.VSI
    /// (Planet Strike)" — shown on the import control and in the empty-workspace prompt.</summary>
    string ImportHint { get; }

    /// <summary>Where to point the folder picker for a copy from this store on this OS, or null
    /// when there is nothing useful to say and the user is better off browsing.</summary>
    StoreGuidance? GuidanceFor(GameStore store, HostOs os);

    /// <summary>Where this game can be bought, for someone who does not own it yet.</summary>
    IReadOnlyList<GamePurchaseLink> PurchaseLinks { get; }

    /// <summary>Art files this game is known to ship, by SHA-1. Empty when a game has no such
    /// table, in which case nothing can be verified and nothing should be claimed.</summary>
    IReadOnlyList<GameAssetVersion> KnownAssetVersions { get; }

    /// <summary>Files this game reads art out of, relative to a located copy's directory.
    ///
    /// Single-file games return one path and are done. A game whose art is spread over a content
    /// tree returns every file it wants, and the caller — which is the only thing that can
    /// actually read a filesystem — fetches them. Returning paths rather than doing the reading
    /// is what keeps Core off the File System Access API.</summary>
    /// <param name="listing">Every file under the copy's directory, root-relative and
    /// forward-slashed, so a game can filter a content tree it does not have memorised.</param>
    /// <param name="groups">Ids from <see cref="ImportGroups"/> the user kept. Empty means
    /// "everything", which is also what a game with no groups always gets.</param>
    IReadOnlyList<string> AssetPathsFor(
        GameEdition edition, IReadOnlyList<string> listing, IReadOnlyCollection<string> groups);

    /// <summary>Kinds of art the user can include or leave out at import.
    ///
    /// Empty for a game whose art is small enough to take whole — Blake Stone's ~1,000 tiles
    /// arrive in one piece and there is nothing to choose between. A game with tens of thousands
    /// offers them, because importing everything decodes and mirrors every tile whether the user
    /// wanted terrain or not.</summary>
    IReadOnlyList<ImportGroup> ImportGroups { get; }

    /// <summary>Open the game's asset container. Throws <see cref="InvalidDataException"/> when
    /// the files are not this game's format — which includes being handed one file by the manual
    /// "pick it yourself" route when the game needs a folder. That failure is load-bearing: it
    /// is how the UI learns to offer the folder route instead.</summary>
    IGameArchive OpenArchive(IReadOnlyList<GameAssetFile> files);

    /// <summary>Which edition an opened archive is, for workspaces that have not pinned
    /// one explicitly.</summary>
    GameEdition DetectEdition(IGameArchive archive);

    /// <summary>How the pipelines must treat a tile. Derived from the id alone, so it still
    /// answers with no archive open — the CLIs only ever have <c>project.json</c>.</summary>
    TileKind KindOf(string tileId);

    /// <summary>File name for a tile's art inside the workspace (<c>originals/</c>,
    /// <c>redraws/</c>). Stable forever: changing it orphans every file already written.</summary>
    string WorkspaceFileName(string tileId);

    /// <summary>The game's variant axis, or null when its art has no second form. Null hides
    /// the pairing affordance entirely rather than showing one with nothing to choose.</summary>
    VariantAxis? Variants { get; }

    /// <summary>The pairing the engine's own convention implies for a tile: which tile it is a
    /// variant of, and which form it takes. Null when the engine pairs nothing with it.
    ///
    /// This is the default Auto-pair applies, not a constraint — a pairing the user makes by
    /// hand overrides it and is never recomputed.</summary>
    (string BaseTileId, string VariantId)? DefaultVariant(string tileId);

    /// <summary>Category Auto-pair moves newly paired tiles into.</summary>
    string AutoPairCategory { get; }

    /// <summary>What Auto-pair does, in a few words — used in its tooltip and status line
    /// (e.g. "even/odd light-dark defaults").</summary>
    string AutoPairDescription { get; }

    /// <summary>Plan an installable pack: every file it contains, where that file goes, and
    /// which tile's redraw supplies its pixels. Pure — the caller reads the art, applies the
    /// transform and writes the bytes.</summary>
    /// <param name="project">Supplies per-tile roles and light/dark pairing.</param>
    /// <param name="edition">Decides the layout inside the mod directory.</param>
    /// <param name="redrawKeys">Tiles that have redraw art available to pack.</param>
    PackPlan PlanPack(Project project, GameEdition edition, IReadOnlyCollection<string> redrawKeys);

    /// <summary>Where to get the source port and how to point it at a finished pack.</summary>
    InstallGuide InstallGuide { get; }

    /// <summary>Engine reference data (sprite constants, in-game names, actor families), or
    /// null when the game ships none.</summary>
    IGameMetadata? Metadata { get; }

    /// <summary>Finds installed copies under a directory the user granted, so they do not
    /// have to know where a storefront buried the files. Null when the game cannot be
    /// located by scanning and the user must pick the file themselves.</summary>
    IGameLocator? Locator { get; }
}
