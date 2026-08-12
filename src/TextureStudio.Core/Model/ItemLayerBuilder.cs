namespace TextureStudio.Core.Model;

/// <summary>What the game suggests for a tile before anyone curates it: which item it belongs
/// to, where that item is filed, and which of the item's sets the frame sits in.
///
/// All three are hints, not decisions — the user's own <see cref="TileMeta"/> wins wherever it
/// says anything. A game that knows nothing returns nulls and gets exactly the flat,
/// uncategorised layer this produced before hints existed.</summary>
/// <param name="Family">Grouping key that collects one subject's frames into a single item;
/// null means the tile stands alone.</param>
/// <param name="Category">Where to file the item. Null leaves it uncategorised.</param>
/// <param name="SetName">Named set within the item — a season, a location, an action — or null
/// for the item's spare row.</param>
public sealed record TileHints(string? Family, string? Category = null, string? SetName = null)
{
    /// <summary>The game has nothing to say about this tile.</summary>
    public static readonly TileHints None = new(Family: null);
}

/// <summary>Builds the item layer from the tiles themselves: tiles sharing a non-empty
/// (Category, Name) become one item; unnamed tiles group by the game's family hint so effect
/// and actor families arrive as single items with placeholder names.
///
/// The hints matter more than they look. An import that lands as one flat list of a few hundred
/// items with no categories is one the user has to file by hand before they can find anything,
/// and a panel that renders all of it at once is the difference between a usable studio and a
/// wedged tab.</summary>
public static class ItemLayerBuilder
{
    public static List<TileItem> Build(
        IReadOnlyList<string> allTileKeys,
        IReadOnlyDictionary<string, TileMeta> meta,
        Func<string, TileHints> hintsOf)
    {
        var items = new List<TileItem>();
        var byIdentity = new Dictionary<string, TileItem>();
        // Set membership is decided per item, so it is collected alongside and applied after —
        // an item does not exist until its first frame arrives.
        var setsByItem = new Dictionary<TileItem, Dictionary<string, List<string>>>();

        foreach (var key in allTileKeys)
        {
            var m = meta.GetValueOrDefault(key);
            var hints = hintsOf(key) ?? TileHints.None;
            var name = m?.Name ?? "";
            // The user's filing wins; the game's hint only fills a blank.
            var category = m?.Category is { Length: > 0 } filed && filed != Categories.Uncategorized
                ? filed
                : hints.Category ?? Categories.Uncategorized;

            string identity;
            if (name.Length > 0)
            {
                identity = $"n|{category}|{name}";
            }
            else if (hints.Family is { Length: > 0 } family)
            {
                identity = $"f|{category}|{family}";
            }
            else
            {
                identity = $"s|{key}";
            }

            if (!byIdentity.TryGetValue(identity, out var item))
            {
                item = new TileItem { Name = name, Category = category };
                byIdentity[identity] = item;
                items.Add(item);
            }
            item.TileKeys.Add(key);

            if (hints.SetName is { Length: > 0 } setName)
            {
                var sets = setsByItem.TryGetValue(item, out var s) ? s : setsByItem[item] = [];
                (sets.TryGetValue(setName, out var members) ? members : sets[setName] = []).Add(key);
            }
        }

        foreach (var item in items)
        {
            item.IsAnimation = item.TileKeys.Count > 1;
            if (!setsByItem.TryGetValue(item, out var sets))
            {
                continue;
            }
            // Variant rather than Action: a hinted set is a season, a location or an alternate
            // outfit — alternative art for the same subject, not steps through one motion.
            item.FrameSets.AddRange(sets
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new FrameSet
                {
                    Name = pair.Key,
                    Kind = FrameSetKind.Variant,
                    TileKeys = pair.Value,
                }));
        }
        return items;
    }
}
