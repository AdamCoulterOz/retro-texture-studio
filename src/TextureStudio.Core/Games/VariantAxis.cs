namespace TextureStudio.Core.Games;

/// <summary>The one way a game's art comes in more than one form for the same subject.
///
/// This exists because the light/dark wall pair is not a fact about tiles in general — it is a
/// fact about the Wolf3D renderer, which draws north/south faces from one texture and east/west
/// from a darker one, so the format ships wall art in pairs. Blake Stone runs on that engine and
/// inherits it; Doom fakes the same effect with sector light levels and has no pairs at all.
///
/// So the pipelines know only the mechanism — one frame's art can come from another's, and a
/// transform can run on the way out — while the game names the axis and its values. A game that
/// returns null here has no variants, and the pairing affordance never appears in its UI.</summary>
/// <param name="Id">Stable identifier, persisted on nothing — the values are what get stored.</param>
/// <param name="Label">What the axis is called where the user picks a value ("Lighting").</param>
/// <param name="Values">The forms other than the base. The base itself is not a value: it is
/// simply a frame that something else is a variant of.</param>
public sealed record VariantAxis(string Id, string Label, IReadOnlyList<VariantValue> Values)
{
    /// <summary>The value with this id, or null when a project names one this game does not
    /// have — which is what a workspace looks like after its game plugin changed.</summary>
    public VariantValue? Value(string? id) =>
        id is null ? null : Values.FirstOrDefault(v => v.Id == id);
}

/// <summary>One form on the axis, and the two facts the pipelines need from it.</summary>
/// <param name="Id">Persisted in <c>TileMeta.VariantId</c>. Stable forever: changing it orphans
/// every frame already paired.</param>
/// <param name="Label">Full phrasing, for the menu where a pairing is chosen.</param>
/// <param name="ShortLabel">What a paired frame is called in a frame cell, where there is room
/// for a word rather than a sentence.</param>
/// <param name="DerivesFromBase">True when this form has no art of its own and is computed from
/// the base's — it is neither generated nor sent to the model, and it appears in a pack only
/// because the base's art produces it.</param>
/// <param name="Transform">What runs on the way into the pack. A form with its own art can still
/// need one: Blake Stone's alternate dark is drawn light like everything else, because the model
/// returns noise for dark inputs, so it darkens itself on the way out.</param>
public sealed record VariantValue(
    string Id,
    string Label,
    string ShortLabel,
    bool DerivesFromBase,
    PackTransform Transform);
