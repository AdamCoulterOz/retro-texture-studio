using TextureStudio.Core.Formats;

namespace TextureStudio.Core.Games.StardewValley;

/// <summary>Frame labels read out of the game's own reference tables, rather than guessed from
/// the grid.
///
/// The studio's ids say where a frame sits; they say nothing about what it depicts, and "row 5 ·
/// step 1/4" is a poor thing to hand an image model. Stardew ships a table that does say, and it
/// is one of the few in a shape worth reading — see
/// <see cref="XnbFile.ReadStringDictionary"/> on why the richer ones are not.
///
/// Populated by <see cref="StardewArchive"/> as it walks the granted folder, because that is the
/// only place the game's files are in reach. Empty until then, and lookups return null, so
/// everything downstream degrades to the positional labels it used before.</summary>
public sealed class StardewReference
{
    /// <summary>Content asset holding the villager activity animations.</summary>
    public const string AnimationsAsset = "Data/animationDescriptions";

    /// <summary>Content assets this reads. Kept small on purpose: each one is a file the import
    /// has to fetch and parse before any art appears.</summary>
    public static readonly IReadOnlyList<string> Assets = [AnimationsAsset];

    /// <summary>(sheet key, cell) → what the frame depicts, e.g. ("ch-abigail", 16) → "flute".</summary>
    private readonly Dictionary<(string Sheet, int Cell), string> _frameLabels = new();

    public int FrameLabelCount => _frameLabels.Count;

    /// <summary>Whether an asset is one this wants, so the archive can route it here instead of
    /// trying to slice it.</summary>
    public static bool IsReferenceAsset(string assetPath) =>
        Assets.Contains(assetPath, StringComparer.OrdinalIgnoreCase);

    /// <summary>A frame's own name, or null when the tables say nothing about it — which is
    /// most frames, since only staged activities are described.</summary>
    public string? FrameLabel(string sheetKey, int cell) =>
        _frameLabels.GetValueOrDefault((sheetKey, cell));

    public void Load(string assetPath, byte[] bytes)
    {
        if (!AnimationsAsset.Equals(assetPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        try
        {
            LoadAnimations(XnbFile.ReadStringDictionary(bytes, assetPath));
        }
        catch (InvalidDataException ex)
        {
            // Reference data is a bonus, never a requirement: a table this cannot read leaves
            // the positional labels in place rather than failing an import over a nicety. The
            // reason is kept rather than dropped, because a silent catch here is exactly what
            // hid a broken type check during development — labels simply never appeared.
            Failures.Add($"{assetPath}: {ex.Message}");
        }
    }

    /// <summary>Why a reference table did not load, if one did not.</summary>
    public List<string> Failures { get; } = [];

    /// <summary>Turn <c>abigail_flute = 0/16 16 17 17 18 18 19 19/0</c> into a label on frames
    /// 16..19 of Abigail's sheet.
    ///
    /// The key is <c>&lt;npc&gt;_&lt;activity&gt;</c> and the value is slash-separated frame
    /// lists: the animation's start, its loop, then its end and any flags. Every index is a cell
    /// of that villager's own character sheet, which is exactly the mapping the studio wants and
    /// cannot derive.
    ///
    /// Only the <b>loop</b> is labelled. The start and end are the transition in and out, which
    /// for most activities is the villager's plain standing frame — flute's are both frame 0 —
    /// and calling frame 0 "flute" would tell an image model to draw an instrument into a
    /// neutral pose. Under-labelling costs a frame its name; over-labelling redraws it
    /// wrong.</summary>
    private void LoadAnimations(IReadOnlyDictionary<string, string> table)
    {
        foreach (var (key, value) in table)
        {
            var underscore = key.IndexOf('_');
            if (underscore <= 0 || underscore == key.Length - 1)
            {
                continue;
            }
            var sheetKey = $"{StardewSheets.Characters.Prefix}-{key[..underscore].ToLowerInvariant()}";
            var activity = key[(underscore + 1)..].Replace('_', ' ');

            foreach (var frame in LoopFramesIn(value))
            {
                // First description wins. A frame in two activities' loops is rare, and the
                // alternative — joining them — produces labels nobody would write by hand.
                _frameLabels.TryAdd((sheetKey, frame), activity);
            }
        }
    }

    /// <summary>The frames of an animation's loop — the second slash-separated list, or the only
    /// one when a description has just the one.</summary>
    private static IEnumerable<int> LoopFramesIn(string description)
    {
        var segments = description.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            yield break;
        }
        foreach (var part in segments[segments.Length > 1 ? 1 : 0]
                     .Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            // Descriptions carry trailing flags like "silent" alongside the numbers.
            if (int.TryParse(part, out var frame) && frame >= 0)
            {
                yield return frame;
            }
        }
    }
}
