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
public sealed class StardewMetadata : IGameMetadata
{
    /// <summary>Nothing to fetch — everything here is computed from the id.</summary>
    public string AssetPath => "";

    public bool IsLoaded { get; private set; }

    public void Load(byte[] json) => IsLoaded = true;

    /// <summary>Every tile of a sheet shares one family, so a sheet becomes one item.</summary>
    public string? ActorFamily(GameEdition edition, string tileId) =>
        StardewSheets.FamilyOfTile(tileId) is null ? null : StardewSheets.SheetKeyOf(tileId);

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
            FrameLabel: cell < 0 ? null : FrameLabelFor(family, cell));
    }

    /// <summary>The name every tile of a sheet shows by default, so an unnamed item reads
    /// "Abigail" rather than "ch-abigail". Derived from the sheet key's slug: the asset's own
    /// file name is the best name anyone has for it, and it is the name the user would have
    /// typed.</summary>
    private static string DisplayName(string sheetKey, StardewSheets.Family family)
    {
        var slug = sheetKey.StartsWith(family.Prefix + "-", StringComparison.Ordinal)
            ? sheetKey[(family.Prefix.Length + 1)..]
            : sheetKey;

        // Tilesheet keys keep their directory ("maps-spring-outdoorstilesheet") because that
        // family sweeps no single one. The directory is noise in a name, so the FIRST segment
        // goes — the slug flattens '/' and '_' to the same dash, so the last segment is just as
        // likely to be half the file name ("outdoorstilesheet").
        var firstDash = slug.IndexOf('-');
        if (family == StardewSheets.TileSheets && firstDash > 0)
        {
            slug = slug[(firstDash + 1)..];
        }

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

    /// <summary>A humanized slot within the sheet. Walk sheets are four frames to a row in a
    /// fixed direction order, which is worth naming; a portrait set and a tilesheet have no such
    /// convention, so they get a plain index rather than an invented one.</summary>
    private static string? FrameLabelFor(StardewSheets.Family family, int cell)
    {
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
