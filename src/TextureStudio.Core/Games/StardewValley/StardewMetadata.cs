namespace TextureStudio.Core.Games.StardewValley;

/// <summary>Engine reference data for Stardew tiles, derived from the tile id rather than
/// fetched.
///
/// Blake Stone needs a shipped table because its ids are opaque indices whose meaning lives in
/// the engine's source. Stardew's ids already carry their sheet — <c>ch-abigail.0007</c> is the
/// eighth frame of Abigail's walk sheet — so everything this interface asks for can be computed,
/// and <see cref="AssetPath"/> is empty to say there is nothing to fetch.
///
/// The load-bearing member is <see cref="ActorFamily"/>. The item layer collects tiles sharing a
/// family into one item, so returning the sheet key is what makes all 56 of Abigail's frames
/// arrive as "Abigail" with 56 frames instead of 56 separate one-frame items.</summary>
public sealed class StardewMetadata(StardewReference? reference = null) : IGameMetadata
{
    /// <summary>The game's own frame descriptions, filled in as an archive meets them. Null
    /// when there is no archive — every label then falls back to its positional form.</summary>
    private readonly StardewReference? _reference = reference;

    /// <summary>What each portrait index conventionally depicts.
    ///
    /// This is the modding community's documented order, not a table the game ships — the
    /// <c>$h</c>/<c>$s</c>/<c>$a</c> tokens in dialogue name an emotion but the index they
    /// resolve to lives in the game's C#, so nothing in Content states this. It holds for
    /// vanilla portraits and is worth having, but it is a convention and the labels say so
    /// where it matters: past the first six the sheet is whatever that villager needed.</summary>
    private static readonly string[] PortraitExpressions =
    [
        "neutral", "happy", "sad", "unique", "love", "angry",
        "blushing", "surprised", "delighted", "knowing", "tired", "fuming",
    ];

    /// <summary>Nothing to fetch — everything here is computed from the id.</summary>
    public string AssetPath => "";

    public bool IsLoaded { get; private set; }

    public void Load(byte[] json) => IsLoaded = true;

    /// <summary>The subject a tile belongs to.
    ///
    /// For a villager that is the person, not the sheet: <c>ch-abigail</c>,
    /// <c>ch-abigail-beach</c> and <c>po-abigail</c> are all Abigail, so her walk frames, her
    /// beach outfit and her portraits arrive as one item rather than six. Everything else groups
    /// by its sheet, which is already one subject.</summary>
    public string? ActorFamily(GameEdition edition, string tileId)
    {
        var family = StardewSheets.FamilyOfTile(tileId);
        if (family is null)
        {
            return null;
        }
        var (subject, _) = SplitSubject(tileId, family);
        // Prefixed so a villager cannot collide with a building of the same name, and so the
        // key still says what kind of thing it is.
        return IsCharacter(family) ? $"npc-{subject}" : StardewSheets.SheetKeyOf(tileId);
    }

    public Model.TileHints Hints(GameEdition edition, string tileId)
    {
        var family = StardewSheets.FamilyOfTile(tileId);
        if (family is null)
        {
            return Model.TileHints.None;
        }
        var (_, set) = SplitSubject(tileId, family);
        return new Model.TileHints(
            ActorFamily(edition, tileId), CategoryFor(family), IsCharacter(family) ? set : null);
    }

    /// <summary>Where a tile is filed on import, so a few hundred items arrive sorted instead of
    /// as one list nobody can find anything in.</summary>
    private static string CategoryFor(StardewSheets.Family family) => family.Prefix switch
    {
        "bl" => "Buildings",
        "ch" or "po" => "Characters",
        _ => "World",
    };

    /// <summary>Portraits and walk sheets are the same person, so they share a category and an
    /// item.</summary>
    private static bool IsCharacter(StardewSheets.Family family) =>
        family.Prefix is "ch" or "po";

    /// <summary>Split a tile's sheet slug into the subject and the variant.
    ///
    /// The slug is everything after the family prefix: <c>abigail</c>, <c>abigail-beach</c>,
    /// <c>maps-spring-outdoorstilesheet</c>. The first segment names the subject and whatever
    /// follows names the variant — so Abigail's beach sheet becomes a "beach" set on Abigail
    /// rather than a separate item called "Abigail Beach".</summary>
    private static (string Subject, string? Set) SplitSubject(
        string tileId, StardewSheets.Family family)
    {
        var slug = SlugOf(StardewSheets.SheetKeyOf(tileId), family);
        var dash = slug.IndexOf('-');
        return dash < 0 ? (slug, null) : (slug[..dash], slug[(dash + 1)..]);
    }

    private static string SlugOf(string sheetKey, StardewSheets.Family family) =>
        sheetKey.StartsWith(family.Prefix + "-", StringComparison.Ordinal)
            ? sheetKey[(family.Prefix.Length + 1)..]
            : sheetKey;

    public CanonicalTile? Lookup(GameEdition edition, string tileId)
    {
        var family = StardewSheets.FamilyOfTile(tileId);
        if (family is null)
        {
            return null;
        }
        var sheetKey = StardewSheets.SheetKeyOf(tileId);
        var cell = CellOf(tileId);
        return new CanonicalTile(
            Constant: cell < 0 ? sheetKey : $"{sheetKey} #{cell}",
            EngineName: DisplayName(sheetKey, family),
            InGameLabel: null,
            TypeLabel: TypeLabelFor(family),
            FrameLabel: cell < 0 ? null : FrameLabelFor(family, sheetKey, cell));
    }

    /// <summary>The name every tile of a sheet shows by default, so an unnamed item reads
    /// "Abigail" rather than "ch-abigail". Derived from the sheet key's slug: the asset's own
    /// file name is the best name anyone has for it, and it is the name the user would have
    /// typed.</summary>
    private static string DisplayName(string sheetKey, StardewSheets.Family family)
    {
        var slug = SlugOf(sheetKey, family);

        // A villager's item is the person, so the name is the subject alone — Abigail's beach
        // sheet reads "Abigail" and files its frames under a "beach" set, rather than becoming a
        // second item called "Abigail Beach".
        if (IsCharacter(family))
        {
            var subjectDash = slug.IndexOf('-');
            return Humanize(subjectDash < 0 ? slug : slug[..subjectDash]);
        }

        // Tilesheet keys keep their directory ("maps-spring-outdoorstilesheet") because that
        // family sweeps no single one. The directory is noise in a name, so the FIRST segment
        // goes — the slug flattens '/' and '_' to the same dash, so the last segment is just as
        // likely to be half the file name ("outdoorstilesheet").
        var firstDash = slug.IndexOf('-');
        if (family == StardewSheets.TileSheets && firstDash > 0)
        {
            slug = slug[(firstDash + 1)..];
        }
        return Humanize(slug);
    }

    private static string Humanize(string slug)
    {
        var words = slug.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]);
        return string.Join(' ', words);
    }

    private static string TypeLabelFor(StardewSheets.Family family) =>
        family.Prefix switch
        {
            "ch" => "character sprite sheet",
            "po" => "portrait set",
            "bl" => "building",
            "ts" => "world tile",
            _ => "sprite",
        };

    /// <summary>What a frame depicts, in as much detail as anything actually knows.
    ///
    /// Three sources, best first. The game's own animation table names staged activities and is
    /// real data. Portraits fall back to the community's documented expression order. Walk
    /// frames fall back to their direction and step, which is derived from the grid and always
    /// true. Anything else gets its index.</summary>
    private string? FrameLabelFor(StardewSheets.Family family, string sheetKey, int cell)
    {
        // The game's own word for it, where it has one — "flute", "videogames", "sit down".
        if (_reference?.FrameLabel(sheetKey, cell) is { Length: > 0 } described)
        {
            return described;
        }

        if (family == StardewSheets.Portraits)
        {
            return cell < PortraitExpressions.Length
                ? PortraitExpressions[cell]
                : $"expression {cell}";
        }

        if (family != StardewSheets.Characters)
        {
            return $"frame {cell}";
        }
        // Rows run down (facing) and across (step), which is the order every vanilla walk sheet
        // uses. Sheets long enough to hold event or festival poses run past the four directions,
        // and those rows are simply numbered rather than guessed at.
        string[] facings = ["down", "right", "up", "left"];
        var row = cell / 4;
        var step = cell % 4;
        return row < facings.Length
            ? $"{facings[row]} · step {step + 1}/4"
            : $"row {row + 1} · {step + 1}/4";
    }

    private static int CellOf(string tileId)
    {
        var dot = tileId.LastIndexOf('.');
        return dot >= 0 && int.TryParse(tileId[(dot + 1)..], out var cell) ? cell : -1;
    }
}
