using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games.StardewValley;

/// <summary>Stardew Valley, packed for the HD Sprites SMAPI mod.
///
/// The shape of this plugin differs from Blake Stone's in one way that matters. BStone probes for
/// one PNG per texture, so a pack is a pile of independent files. Stardew loads sprite
/// <i>sheets</i> and indexes them by rectangle, so a pack is a pile of whole sheets and a sheet
/// is all-or-nothing: replace <c>Characters/Abigail.png</c> and every frame in it is now yours,
/// including the ones nobody redrew. That is why <see cref="PlanPack"/> plans a placement for
/// every cell of every sheet it touches and falls back to the upscaled original for the gaps —
/// a sheet with holes in it is not a partial pack, it is a broken one.</summary>
public sealed class StardewGame : IGame
{
    /// <summary>Persisted in project.json. Never change it.</summary>
    public const string GameId = "stardew-valley";

    /// <summary>HD Sprites assumes every texture it loads is exactly this many times the
    /// original's size, and reads nothing that says otherwise — so the number is a contract with
    /// the mod, not a preference.</summary>
    public const int PackScale = 2;

    public static readonly GameEdition Standard = new("sv", "Stardew Valley", "assets");

    public string Id => GameId;

    public string Name => "Stardew Valley";

    public string Description =>
        "Villager sprites, portraits, buildings and world tilesheets from the Content folder, " +
        "packed as 2x sheets for the HD Sprites mod.";

    public IReadOnlyList<GameEdition> Editions { get; } = [Standard];

    /// <summary>Stardew's world tile. Everything the game draws is laid out against it: a
    /// villager frame is one tile wide and two tall, a portrait four by four, a barn seven by
    /// eight. Expressing sprites as units of this is what lets a whole building and a single
    /// terrain tile share one generation setting.</summary>
    public int UnitPixels => WorldTilePixels;

    /// <summary>The 16px tile Stardew's world is built from — the same number
    /// <see cref="StardewSheets"/> uses as its terrain cell.</summary>
    public const int WorldTilePixels = 16;

    /// <summary>Nothing useful to accept: a single XNB is not importable on its own, and the
    /// folder route is the only one that works. Kept non-empty so the manual picker still opens
    /// and produces the explanatory failure rather than nothing at all.</summary>
    public string ImportAccept => ".xnb";

    public string ImportHint =>
        "the game's Content folder (Stardew Valley/Content, or Contents/Resources/Content " +
        "inside the macOS app)";

    /// <summary>Same storefronts as any Steam/GOG game, with the macOS bundle caveat that costs
    /// people the most time: the art is inside the .app, where a file picker cannot go.</summary>
    public StoreGuidance? GuidanceFor(GameStore store, HostOs os) => (store, os) switch
    {
        (GameStore.Steam, HostOs.Windows) => new(
            @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley",
            "Some browsers refuse anything under Program Files. A Steam library on another drive " +
            "is worth trying instead."),
        (GameStore.Steam, HostOs.MacOs) => new(
            "~/Library/Application Support/Steam/steamapps/common/Stardew Valley",
            "The Content folder is inside the app bundle, at Contents/Resources/Content. Grant " +
            "the Stardew Valley folder itself — the search descends into the bundle, and a " +
            "picker cannot."),
        (GameStore.Steam, HostOs.Linux) => new(
            "~/.local/share/Steam/steamapps/common/Stardew Valley",
            "Flatpak installs live under ~/.var/app instead."),
        (GameStore.Gog, HostOs.Windows) => new(
            @"C:\GOG Games\Stardew Valley",
            "Or wherever Galaxy was told to install."),
        (GameStore.Gog, HostOs.MacOs) => new(
            "/Applications",
            "GOG ships the game as an application bundle; grant Applications and let the search " +
            "look inside it."),
        (GameStore.Gog, HostOs.Linux) => new(
            "~/GOG Games/Stardew Valley",
            "The default for GOG's Linux installers."),
        (GameStore.Manual, _) => new(
            "The folder you installed the game into",
            "Anything above it works too, though a broad folder makes for a long search."),
        _ => null,
    };

    public IReadOnlyList<GamePurchaseLink> PurchaseLinks { get; } =
    [
        new(GameStore.Steam, "sv", "https://store.steampowered.com/app/413150/"),
        new(GameStore.Gog, "sv", "https://www.gog.com/en/game/stardew_valley"),
    ];

    /// <summary>Empty on purpose. Blake Stone can name its art by SHA-1 because one VSWAP is the
    /// whole game; Stardew's art is several hundred files that change independently across point
    /// releases, so any table here would be a claim this plugin cannot back. Nothing is
    /// verified, so nothing is claimed.</summary>
    public IReadOnlyList<GameAssetVersion> KnownAssetVersions { get; } = [];

    /// <summary>Every sliceable XNB in the granted copy. The listing is the whole point: the
    /// catalogue decides membership by asset path, and only the caller can enumerate a
    /// folder.</summary>
    public IReadOnlyList<ImportGroup> ImportGroups => StardewSheets.ImportGroups;

    public IReadOnlyList<string> AssetPathsFor(
        GameEdition edition, IReadOnlyList<string> listing, IReadOnlyCollection<string> groups)
    {
        var contentFiles = listing
            .Select(path => path.Replace('\\', '/'))
            .Where(path => path.Contains("Content/", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var wanted = StardewSheets.AssetsIn(
            [.. contentFiles.Select(StripToContentRelative)], groups);
        var byAsset = wanted.ToHashSet(StringComparer.Ordinal);
        return
        [
            .. contentFiles.Where(path =>
            {
                var asset = StripToContentRelative(path)[..^4];
                // Reference tables come along whatever art was chosen: they are four files and
                // they are what turns "row 5 · step 1/4" into "flute".
                return byAsset.Contains(asset) || StardewReference.IsReferenceAsset(asset);
            }),
        ];
    }

    private static string StripToContentRelative(string path)
    {
        var marker = path.LastIndexOf("Content/", StringComparison.OrdinalIgnoreCase);
        return marker < 0 ? path : path[(marker + "Content/".Length)..];
    }

    public IGameArchive OpenArchive(IReadOnlyList<GameAssetFile> files)
    {
        if (files.Count == 0)
        {
            throw new InvalidDataException("No files to open.");
        }
        if (files.Count == 1)
        {
            throw new InvalidDataException(
                "Stardew Valley's art is spread over hundreds of files, so a single one cannot be " +
                "imported. Grant the folder holding the game instead and let the search find its " +
                "Content directory.");
        }
        return new StardewArchive(files, "Content", _reference);
    }

    /// <summary>One edition — the game has no releases that differ in asset layout.</summary>
    public GameEdition DetectEdition(IGameArchive archive) => Standard;

    /// <summary>Read off the id's family prefix, so it answers with no archive open.</summary>
    public TileKind KindOf(string tileId) =>
        StardewSheets.FamilyOfTile(tileId)?.Kind ?? TileKind.Cutout;

    public string WorkspaceFileName(string tileId) => $"{tileId}.png";

    /// <summary>Stardew's engine has no light/dark texture convention — it tints sprites at draw
    /// time — so its art has no second form: no axis, and nothing the engine pairs by
    /// default. A null axis hides the pairing affordance entirely.</summary>
    public VariantAxis? Variants => null;

    public (string BaseTileId, string VariantId)? DefaultVariant(string tileId) => null;

    public string AutoPairCategory => "Sheets";

    public string AutoPairDescription => "nothing to pair — Stardew tints at draw time";

    /// <summary>Plan one file per sheet that has at least one redraw, each stitched from every
    /// cell of that sheet. See the class note on why the un-redrawn cells are included.</summary>
    public PackPlan PlanPack(
        Project project, GameEdition edition, IReadOnlyCollection<string> redrawKeys)
    {
        var redraws = new HashSet<string>(redrawKeys, StringComparer.Ordinal);
        var layouts = project.SheetLayouts;
        var entries = new List<PackEntry>();
        var skipped = new List<string>();

        // Only sheets someone has actually drawn into are worth writing; the mod falls back to
        // the game's own art for anything the pack does not contain.
        var touched = redraws
            .Select(StardewSheets.SheetKeyOf)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal);

        foreach (var sheetKey in touched)
        {
            if (!layouts.TryGetValue(sheetKey, out var layout))
            {
                // The workspace knows this sheet's redraws but not its grid, so it cannot be
                // stitched. Report every affected tile rather than the sheet, so the count means
                // the same thing it does for every other game.
                skipped.AddRange(redraws.Where(k => StardewSheets.SheetKeyOf(k) == sheetKey));
                continue;
            }

            var placements = new List<PackPlacement>(layout.CellCount);
            for (var cell = 0; cell < layout.CellCount; cell++)
            {
                var tileId = StardewSheets.TileId(sheetKey, cell);
                placements.Add(new PackPlacement(
                    tileId,
                    PackTransform.None,
                    layout.TargetOf(cell, PackScale),
                    redraws.Contains(tileId) ? PackSource.Redraw : PackSource.Original));
            }
            entries.Add(new PackEntry(
                $"{edition.AssetDirectory}/{layout.Asset}.png",
                placements,
                new PackSize(layout.Width * PackScale, layout.Height * PackScale)));
        }
        return new PackPlan(entries, skipped);
    }

    /// <summary>HD Sprites rather than Content Patcher, because Content Patcher cannot do this
    /// job: Stardew indexes sheets by base-resolution rectangles, so a 2x sheet handed to it
    /// draws the wrong quarter of every sprite. HD Sprites exists precisely to scale that
    /// indexing, which is what makes a hi-res pack meaningful at all.</summary>
    public InstallGuide InstallGuide { get; } = new(
        "HD Sprites",
        "https://www.nexusmods.com/stardewvalley/mods/49679",
        "https://github.com/ninthworld/HDSprites#readme",
        "copy the pack's 'assets' folder into the HD Sprites mod folder, replacing its own",
        "https://www.nexusmods.com/stardewvalley/mods/49679");

    /// <summary>Computed from tile ids rather than shipped as a table — see
    /// <see cref="StardewMetadata"/>. It is what collects a sheet's frames into one named
    /// item, and what reads the game's own frame descriptions once an archive has met
    /// them.</summary>
    public IGameMetadata? Metadata => _metadata;

    private readonly StardewReference _reference = new();

    private readonly StardewMetadata _metadata;

    public StardewGame() => _metadata = new StardewMetadata(_reference);

    public IGameLocator? Locator { get; } = new StardewLocator();
}
