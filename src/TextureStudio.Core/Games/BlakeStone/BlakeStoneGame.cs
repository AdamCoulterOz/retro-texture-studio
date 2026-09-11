using TextureStudio.Core.Formats;
using TextureStudio.Core.Model;

namespace TextureStudio.Core.Games.BlakeStone;

/// <summary>Blake Stone: Aliens of Gold / Planet Strike, packed for the BStone source port.
/// The engine probes <c>&lt;search path&gt;/&lt;edition dir&gt;/{wall|sprite}_&lt;id:08&gt;.png</c>
/// with its hardware renderer and "External Textures" on, so a mod directory of
/// correctly-named PNGs is the whole pack format — no engine changes.</summary>
public sealed class BlakeStoneGame : IGame
{
    /// <summary>Persisted in project.json. Must match <see cref="Project.GameId"/>'s default,
    /// which is what pre-plugin workspaces deserialize to (asserted by a test).</summary>
    public const string GameId = "blake-stone";

    /// <summary>Aliens of Gold's shareware release stops well short of the full game's sprite
    /// set, which is how the two are told apart — they share a file name.</summary>
    private const int SharewareSpriteCeiling = 560;

    public static readonly GameEdition AliensOfGold = new("aog_full", "Aliens of Gold", "aog", "VSWAP.BS6");

    public static readonly GameEdition AliensOfGoldShareware =
        new("aog_sw", "Aliens of Gold (shareware)", "aog", "VSWAP.BS1");

    public static readonly GameEdition PlanetStrike = new("ps", "Planet Strike", "ps", "VSWAP.VSI");

    public string Id => GameId;

    public string Name => "Blake Stone";

    public string Description =>
        "Aliens of Gold and Planet Strike, wall and sprite art from VSWAP, packed as " +
        "external textures for the BStone source port.";

    public IReadOnlyList<GameEdition> Editions { get; } =
        [AliensOfGold, AliensOfGoldShareware, PlanetStrike];

    /// <summary>Every VSWAP chunk is a 64x64 square, so the unit is the tile and every tile is
    /// 1x1. The default upscale factor of 8 is what makes that a 512px cell — the size this
    /// project generated at before the factor existed.</summary>
    public int UnitPixels => TileDecoders.Dimension;

    public string ImportAccept => ".BS6,.BS1,.VSI,.bs6,.bs1,.vsi";

    /// <summary>Every edition's file, for when the edition is not yet known. Written out rather
    /// than composed from Editions: generating it produced "VSWAP.BS1 (Aliens of Gold
    /// (shareware))", and a sentence a reader has to parse twice is worse than one that has to
    /// be kept in step by hand.</summary>
    public string ImportHint =>
        "VSWAP.BS6 (Aliens of Gold), VSWAP.BS1 (shareware) or VSWAP.VSI (Planet Strike)";

    /// <summary>Steam takes its app id in a store URL, so 358190 and 358310 — bstone's own ids,
    /// the ones its launcher looks for — serve for both finding an install and linking to the
    /// shop.
    ///
    /// GOG does not. Its product ids (1207658728 and 1207658729) identify an installation, which
    /// is what bstone reads them for and all this file should ever use them for; the store is
    /// addressed by slug, and /game/&lt;id&gt; is simply a dead URL. The two look alike enough
    /// that reaching for the id here is the obvious mistake, which is why this says so.</summary>
    public IReadOnlyList<GamePurchaseLink> PurchaseLinks { get; } =
    [
        new(GameStore.Steam, "aog_full", "https://store.steampowered.com/app/358190/"),
        new(GameStore.Gog, "aog_full", "https://www.gog.com/en/game/blake_stone_aliens_of_gold"),
        new(GameStore.Steam, "ps", "https://store.steampowered.com/app/358310/"),
        new(GameStore.Gog, "ps", "https://www.gog.com/en/game/blake_stone_planet_strike"),
    ];

    /// <summary>The folders bstone's launcher would have searched, turned into instructions.
    ///
    /// It finds an install by reading the Windows registry, Steam's library VDFs and GOG's
    /// Galaxy database. None of that is reachable from a page, so the same knowledge is spent
    /// telling the user which folder to grant instead. Grant the library or the Applications
    /// folder rather than the game itself: on macOS a picker cannot descend into a bundle at
    /// all, and the search walks down from wherever it is given.</summary>
    public StoreGuidance? GuidanceFor(GameStore store, HostOs os) => (store, os) switch
    {
        // UNVERIFIED: inferred from the same blocklist that refuses ~/Library, not observed.
        // Worded so it holds either way, and left un-blocked so the folder route is still
        // offered — being wrong about this should cost a sentence, not a working path.
        (GameStore.Steam, HostOs.Windows) => new(
            @"C:\Program Files (x86)\Steam\steamapps\common",
            "Some browsers refuse anything under Program Files. If yours does, use Pick the file " +
            "and paste the path into the dialog's name box. A Steam library on another drive is " +
            "worth trying as a folder."),
        // Chrome refuses this one; other browsers on the same machine do not. So it is a note
        // about what MAY happen rather than a claim about what will, and the folder route stays
        // offered — the runtime warning covers the refusal wherever it actually occurs.
        (GameStore.Steam, HostOs.MacOs) => new(
            "~/Library/Application Support/Steam/steamapps/common",
            "Some browsers refuse anything under ~/Library. If yours does, use Pick the file and " +
            "press Shift-Cmd-G in the dialog to type this path."),
        (GameStore.Steam, HostOs.Linux) => new(
            "~/.local/share/Steam/steamapps/common",
            "Older or packaged installs use ~/.steam/steam, or a path under ~/.var/app for " +
            "Flatpak and ~/snap/steam for Snap."),
        (GameStore.Gog, HostOs.Windows) => new(
            @"C:\GOG Games",
            "Or wherever Galaxy was told to install; the game's own folder works too."),
        (GameStore.Gog, HostOs.MacOs) => new(
            "/Applications",
            "GOG installs each game as an application bundle. Grant Applications itself: the " +
            "picker cannot open a bundle, and the search looks inside them."),
        (GameStore.Gog, HostOs.Linux) => new(
            "~/GOG Games",
            "The default for GOG's Linux installers; grant wherever you ran one."),
        (GameStore.Manual, HostOs.Windows) => new(
            "The folder you copied the game into",
            "Anything above it works too, though a broad folder makes for a long search."),
        (GameStore.Manual, HostOs.MacOs) => new(
            "The folder you copied the game into",
            "Application bundles are searched inside, so Applications works if it went there."),
        (GameStore.Manual, HostOs.Linux) => new(
            "The folder you copied the game into",
            "Anything above it works too, though a broad folder makes for a long search."),
        _ => null,
    };

    /// <summary>VSWAP digests from bstone's resource tables (<c>id_ca.cpp</c>). Nine of its
    /// versions collapse to five entries here because VSWAP does not change across most point
    /// releases — so each entry names the span it covers rather than pretending to pick one.</summary>
    public IReadOnlyList<GameAssetVersion> KnownAssetVersions { get; } =
    [
        new("37412ca9139562fc31330d72470822de4d9ceb4a",
            "Aliens of Gold shareware v1.0", "aog_sw", "v1.0"),
        // bstone keeps v2.0, v2.1 and v3.0 apart by their other files; all three ship this same
        // VSWAP, so all three are named rather than a range that quietly drops the middle one.
        new("dbde907ba1110bef445d6daae283c4520d6951b4",
            "Aliens of Gold shareware v2.0/v2.1/v3.0", "aog_sw", "v2.0/v2.1/v3.0"),
        new("0a700732ccbc72f95318a6226a7e1ad78ac713bb",
            "Aliens of Gold v1.0", "aog_full", "v1.0"),
        new("6fcc6e007b02b2e55892cfa7acfd42966ef9c9fb",
            "Aliens of Gold v2.0/v2.1/v3.0", "aog_full", "v2.0/v2.1/v3.0"),
        // Planet Strike shipped once, so its single VSWAP is v1.0 outright rather than an
        // edition with no release named against it.
        new("4113ce83c42e69dc5cb20de79f41971a100f876e",
            "Planet Strike v1.0", "ps", "v1.0"),
    ];

    /// <summary>One VSWAP is the whole game as far as art goes, so neither the listing nor the
    /// import groups are consulted — the locator already decided which file this copy's is, and
    /// ~1,000 tiles arrive in one piece.</summary>
    public IReadOnlyList<string> AssetPathsFor(
        GameEdition edition, IReadOnlyList<string> listing, IReadOnlyCollection<string> groups) =>
        [edition.ImportFile];

    /// <summary>Nothing to choose between.</summary>
    public IReadOnlyList<ImportGroup> ImportGroups { get; } = [];

    public IGameArchive OpenArchive(IReadOnlyList<GameAssetFile> files)
    {
        if (files.Count != 1)
        {
            throw new InvalidDataException(
                $"Blake Stone reads one VSWAP file; got {files.Count}.");
        }
        return new VswapArchive(files[0].Bytes, files[0].Path);
    }

    /// <summary>The file extension names the release outright (BS6 = six episodes, BS1 = the
    /// one-episode shareware, VSI = Planet Strike), so it decides whenever it is one we know.
    /// Sprite count only breaks the tie for a renamed file.</summary>
    public GameEdition DetectEdition(IGameArchive archive) =>
        Path.GetExtension(archive.SourceName).ToUpperInvariant() switch
        {
            ".VSI" => PlanetStrike,
            ".BS1" => AliensOfGoldShareware,
            ".BS6" => AliensOfGold,
            _ => archive is VswapArchive vswap && vswap.RawSpriteCount <= SharewareSpriteCeiling
                ? AliensOfGoldShareware
                : AliensOfGold,
        };

    public TileKind KindOf(string tileId) => BlakeStoneTiles.KindOf(tileId);

    public string WorkspaceFileName(string tileId) => BlakeStoneTiles.WorkspaceFileName(tileId);

    /// <summary>Wall chunks alternate light (even) / dark (odd), so an odd wall's art is
    /// derived from its even sibling unless the user points it somewhere else. Sprites carry
    /// no such convention.</summary>
    /// <summary>Wolf3D draws north/south wall faces from one texture and east/west from a
    /// darker one, so the format ships wall art in light/dark pairs and this engine inherits
    /// them. Two dark forms, because two things can be true of a dark wall: usually its art is
    /// just the light art darkened, but some walls ship genuinely different dark art, and that
    /// art still has to be drawn light and darkened on the way out — the model returns noise
    /// when it is given a dark image to work from.</summary>
    public VariantAxis? Variants { get; } = new("lighting", "Lighting", [
        new VariantValue("dark-derived", "Dark, darkened from the light art", "Dark",
                         DerivesFromBase: true, PackTransform.Darken),
        new VariantValue("dark-own", "Dark, with its own art", "Dark",
                         DerivesFromBase: false, PackTransform.Darken),
    ]);

    /// <summary>Odd wall chunks are the dark half of the pair immediately before them.</summary>
    public (string BaseTileId, string VariantId)? DefaultVariant(string tileId) =>
        BlakeStoneTiles.IsWall(tileId) && BlakeStoneTiles.IndexOf(tileId) % 2 == 1
            ? (BlakeStoneTiles.WallId(BlakeStoneTiles.IndexOf(tileId) - 1), "dark-derived")
            : null;

    public string AutoPairCategory => "Surfaces";

    public string AutoPairDescription => "even/odd light-dark defaults";

    /// <summary>The engine probes this path inside any of its search paths before falling
    /// back to the VSWAP art, so correctly-named PNGs are the whole pack format.</summary>
    private static string PackPath(GameEdition edition, string tileId) =>
        $"{edition.AssetDirectory}/{BlakeStoneTiles.PackFileName(tileId)}";

    public PackPlan PlanPack(
        Project project, GameEdition edition, IReadOnlyCollection<string> redrawKeys)
    {
        var available = new HashSet<string>(redrawKeys);
        // Every key that could produce a file: those with redraw art, plus variants that derive
        // from a base, which have none of their own and are synthesized from the base's.
        var candidates = new SortedSet<string>(available, StringComparer.Ordinal);
        foreach (var (key, meta) in project.Meta)
        {
            if (Variants?.Value(meta.VariantId) is { DerivesFromBase: true })
            {
                candidates.Add(key);
            }
        }

        var entries = new List<PackEntry>();
        var skipped = new List<string>();
        foreach (var key in candidates)
        {
            var meta = project.Meta.GetValueOrDefault(key);
            string? source = null;
            var transform = PackTransform.None;

            // The whole of the old five-role table reduces to this: a variant says where its
            // pixels come from and what runs on them, and everything else is its own source.
            if (Variants?.Value(meta?.VariantId) is { } variant)
            {
                if (variant.DerivesFromBase)
                {
                    var baseKey = meta!.VariantOf ?? DefaultVariant(key)?.BaseTileId;
                    if (baseKey is not null && available.Contains(baseKey))
                    {
                        source = baseKey;
                        transform = variant.Transform;
                    }
                    else if (available.Contains(key))
                    {
                        source = key; // a direct redraw of a derived frame: unusual, but valid
                    }
                }
                else if (available.Contains(key))
                {
                    source = key;
                    transform = variant.Transform;
                }
            }
            else if (available.Contains(key))
            {
                source = key;
            }

            if (source is null)
            {
                skipped.Add(key);
            }
            else
            {
                entries.Add(new PackEntry(PackPath(edition, key), source, transform));
            }
        }
        return new PackPlan(entries, skipped);
    }

    // Anchors are the published README's section slugs, checked against the rendered page.
    // They are numbered, so a new section upstream shifts them — a stale one lands the reader
    // at the top of the README rather than breaking, but it is worth re-checking on release.
    public InstallGuide InstallGuide { get; } = new(
        "BStone",
        "https://github.com/bibendovsky/bstone/releases/latest",
        "https://github.com/bibendovsky/bstone#43---addons",
        "enable Options → Video → Texturing → External Textures",
        "https://github.com/bibendovsky/bstone#8---external-textures");

    public IGameMetadata? Metadata { get; } = new BlakeStoneMetadata();

    public IGameLocator? Locator { get; } = new BlakeStoneLocator();
}
