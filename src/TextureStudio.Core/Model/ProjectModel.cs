using TextureStudio.Core.Imaging;

namespace TextureStudio.Core.Model;

/// <summary>How a tile must be treated by the generation and slicing pipelines — the only
/// tile distinction those pipelines are allowed to make.
///
/// Tile *identity* is deliberately not part of this: an id is an opaque short string minted
/// by the game (<c>w22</c>, <c>s53</c>), and only the game knows what it means. Kinds exist
/// because the pipeline genuinely has to behave differently, so add one only when some stage
/// would otherwise have to ask which game it is.</summary>
public enum TileKind
{
    /// <summary>Art fills its cell edge to edge and is fully opaque — a wall, floor or
    /// ceiling texture. Composed flush, resampled to the target square exactly, never alpha
    /// keyed and never hand-placed.</summary>
    Full,

    /// <summary>An object standing in an otherwise empty cell, carrying transparency — a
    /// sprite, pickup or decoration. Composed inset over matte, content-box detected and
    /// alpha keyed on the way back, then placed against its original's footprint.</summary>
    Cutout,
}

public sealed class TileMeta
{
    public string Name { get; set; } = "";
    /// <summary>What this frame is, in one phrase — "contact", "wind-up", "mossy". Shown as
    /// the frame's label wherever it appears, and sent to the model as its description.
    /// Was "Purpose" before frames could be grouped into sets, when it read as a justification
    /// for the tile rather than a name for it.</summary>
    public string Label { get; set; } = "";

    /// <summary>Legacy name for <see cref="Label"/>. Set-only, so it is read from an older
    /// project.json and never written back — one load migrates the workspace.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonPropertyName("Purpose")]
    public string LegacyPurpose
    {
        set
        {
            if (Label.Length == 0 && value is { Length: > 0 })
            {
                Label = value;
            }
        }
    }
    public string Category { get; set; } = Categories.Uncategorized;

    /// <summary>The frame this one is a variant of, or null when it stands on its own.
    ///
    /// A variant is the same subject in another form — a Wolf3D-family wall ships light and
    /// dark art for the same surface. It is not a frame in its own right: it appears in no
    /// ordered list, it is never dragged or assigned to a set by itself, and it travels with
    /// its base everywhere the base goes. Which forms exist is the game's to say
    /// (<c>IGame.Variants</c>); a game with no such convention has no variants at all.</summary>
    public string? VariantOf { get; set; }

    /// <summary>Which value of the game's variant axis this frame is
    /// (<c>VariantValue.Id</c>). Null exactly when <see cref="VariantOf"/> is null.</summary>
    public string? VariantId { get; set; }

    /// <summary>Legacy light/dark role, written as an int by every project.json before
    /// variants existed: 0 unclassified, 1 light, 2 derived dark, 3 alternate dark, 4 unique.
    /// Only 2 and 3 carried information — the rest say "not paired", which is now simply the
    /// absence of a variant. Set-only, so one load converts the workspace and the key never
    /// goes back to disk. StudioState.MigrateVariants does the conversion, because resolving
    /// the default partner needs the game plugin and this layer cannot reach it.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonPropertyName("Role")]
    public int LegacyRole { set => MigratedRole = value; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int? MigratedRole { get; private set; }

    /// <summary>Legacy partner pointer, read alongside <see cref="LegacyRole"/>.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonPropertyName("LightSourceKey")]
    public string? LegacyLightSourceKey { set => MigratedLightSource = value; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? MigratedLightSource { get; private set; }
    /// <summary>Optional stand-in for Label in generation prompts only — reword content
    /// that trips image-safety filters (gore, bodily fluids) without touching the curated
    /// metadata. Empty/null means the real Label (or its placeholder) is sent.</summary>
    public string? GenerationAlias { get; set; }
    /// <summary>Id of this tile's active redraw version (see Project.TileVersions).</summary>
    public string? ActiveVersionId { get; set; }
}

/// <summary>One persisted redraw version of a single tile — every applied slice records
/// one per included tile, so frames can be flipped between runs independently.</summary>
public sealed class TileVersionInfo
{
    public required string Id { get; set; }
    /// <summary>generate | import | revise</summary>
    public string Kind { get; set; } = "generate";
    public string GroupName { get; set; } = "";
    public DateTime Created { get; set; }
    /// <summary>Workspace-relative PNG path.</summary>
    public required string File { get; set; }
    /// <summary>Placement baked into this version (for re-use and "match applied").</summary>
    public double Scale { get; set; } = 1;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Rotation { get; set; }
}

public static class Categories
{
    public const string Uncategorized = "Uncategorized";
}

/// <summary>One accepted slice result for a group: its tiles live in the workspace under
/// revisions/&lt;group&gt;/&lt;id&gt;/ and can be re-activated at any time.</summary>
public sealed class GroupRevisionInfo
{
    public string Id { get; set; } = "";
    /// <summary>generate | import | revise</summary>
    public string Kind { get; set; } = "";
    public DateTime Created { get; set; }
    public List<string> TileKeys { get; set; } = [];
}

/// <summary>What a frame set means. The kind is semantic — it says what the frames *are*
/// to each other, which is what later prompt assembly needs to know. It says nothing about
/// how they are laid out for generation.</summary>
public enum FrameSetKind
{
    /// <summary>A motion or state sequence: Walk, Attack, Die.</summary>
    Action,
    /// <summary>Alternative art for the item rather than a moment in a sequence. Says nothing
    /// about how many frames a set holds: a "Crate" item may carry a Plain, a Mossy and a
    /// Broken set of one frame each, or one set holding all three. Both are the same
    /// statement — these frames are alternatives, not steps.</summary>
    Variant,
    /// <summary>Panels that butt together into one continuous image — a three-panel mural,
    /// a banner split across tiles.</summary>
    Join,
}

/// <summary>A named set of an item's frames, plus what that set means
/// (<see cref="FrameSetKind"/>). Frames belong to at most one set; anything unassigned shows
/// in the item's spare row.
///
/// Not to be confused with <see cref="TileGroup"/>, which is a *sheet* group: a batch of
/// tiles arranged onto one generated image. This is a statement about the art itself and
/// survives however — or whether — its frames are ever batched for generation. In particular
/// <see cref="FrameSetKind.Join"/> is independent of
/// <see cref="TileGroup.SeamlessRuns"/>.</summary>
/// <summary>Frames that form ONE image together — the bear's left and right halves, a tall
/// sprite's stacked cells, a banner's panels. Authored on the frame set (joins are a fact
/// about the frames, not about any one sheet) and butted edge-to-edge everywhere: the
/// platter, the composed sheet, the slice.</summary>
public sealed class FrameJoin
{
    /// <summary>Member tile keys in reading order (row-major for a grid). Must be
    /// contiguous in the set's own frame order — the layout places them as one block.</summary>
    public List<string> Keys { get; set; } = [];
    /// <summary>False: members sit left→right. True: stacked top→bottom.</summary>
    public bool Vertical { get; set; }
    /// <summary>Column count for a GRID join — the double join: horizontal runs stacked
    /// vertically. 0 (the default, and every join saved before grids existed) derives the
    /// shape from <see cref="Vertical"/> instead.</summary>
    public int Columns { get; set; }

    /// <summary>Effective column count: every join is a grid — one row, one column, or
    /// many of each.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int Cols => Columns > 1 ? Columns : Vertical ? 1 : Math.Max(1, Keys.Count);

    [System.Text.Json.Serialization.JsonIgnore]
    public int Rows => (Keys.Count + Cols - 1) / Cols;
}

public sealed class FrameSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public FrameSetKind Kind { get; set; } = FrameSetKind.Action;
    /// <summary>Author's description of what the set depicts — the motion it performs, what
    /// distinguishes its variants, or what the joined panels show. For prompt assembly.</summary>
    public string Description { get; set; } = "";
    /// <summary>Joined blocks within this set's frames — see <see cref="FrameJoin"/>.</summary>
    public List<FrameJoin> Joins { get; set; } = [];
    /// <summary>The set's frames, in author order — tile keys, like every other frame list
    /// in the model. A tile belongs to at most one set, so membership needs no object of its
    /// own: the key IS the placement, and everything else about the tile lives in
    /// <see cref="TileMeta"/> keyed by the same string.</summary>
    public List<string> TileKeys { get; set; } = [];
}

/// <summary>One reference image on an item: the file, and what the author calls it. The label
/// earns the type here — a reference has no tile behind it, so unlike a frame there is nowhere
/// else for its name to live.
///
/// <see cref="File"/> is always workspace-relative (<c>refs/item-&lt;id&gt;-&lt;n&gt;.png</c>).
/// A picked image is copied into the workspace on attach and never referenced where the user
/// found it: the workspace is the unit that moves between machines, and a path into someone's
/// Downloads folder is a broken image on the next one.</summary>
public sealed class ItemReference
{
    public required string File { get; set; }
    public string Label { get; set; } = "";
}

/// <summary>The middle layer of the Category → Item → Frame model: a named thing whose
/// tiles are its frames (animation frames, rotations, or state variants). Name, Category and
/// Description live here; per-frame Label/Role stay in TileMeta.</summary>
public sealed class TileItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>Empty means "show the engine name as a grey placeholder".</summary>
    public string Name { get; set; } = "";
    public string Category { get; set; } = Categories.Uncategorized;
    /// <summary>Author's description of the item as a whole.</summary>
    public string Description { get; set; } = "";
    /// <summary>Frames form an animation — the item's grid tile cycles through them.</summary>
    public bool IsAnimation { get; set; }
    /// <summary>The frame that best shows what this item looks like — its portrait. It fronts
    /// the item card and is attached to generations as the subject's definitive appearance,
    /// alongside <see cref="References"/>. Null means no frame has been chosen.</summary>
    public string? PrimaryKey { get; set; }
    /// <summary>Optional stand-in for Name in generation prompts only — reword content that
    /// trips image-safety filters without touching the curated metadata.</summary>
    public string? GenerationAlias { get; set; }
    /// <summary>Ordered frame tile keys — every frame of the item, action or not. Actions
    /// index into this rather than owning it, so an item's frame set stays one list.</summary>
    public List<string> TileKeys { get; set; } = [];
    /// <summary>What the item's own frames are to each other — the grouping that needs no
    /// name, because the item already supplies one.
    ///
    /// A crate with three finishes is one item with three frames, not three sets of one frame
    /// and not a set whose name and description repeat the item's. Naming is what promotes a
    /// grouping to a <see cref="FrameSet"/>; everything an item holds until then is this.</summary>
    public FrameSetKind FramesKind { get; set; } = FrameSetKind.Action;

    /// <summary>Named sets over this item's frames — actions, variants, joined panels.
    /// Empty is normal, and is the common case: an item with none shows all its frames in its
    /// own row, which carries <see cref="FramesKind"/> and per-frame labels.</summary>
    public List<FrameSet> FrameSets { get; set; } = [];
    /// <summary>Reference images for this item — anything showing what the subject looks like,
    /// attached to its generations. Replaces the group-level single character reference; the
    /// pipeline still reads the old field until that migration.
    ///
    /// Unlike a frame set's tile keys these carry their own label: a reference is a file, not
    /// a tile, so there is no TileMeta to hang a name on.</summary>
    public List<ItemReference> References { get; set; } = [];

    /// <summary>Legacy plain-path list, from before references could be labelled. Set-only,
    /// so one load migrates it and the next save drops it.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonPropertyName("ReferenceFiles")]
    public List<string> LegacyReferenceFiles
    {
        set
        {
            if (References.Count == 0 && value is { Count: > 0 })
            {
                References = value.Select(f => new ItemReference { File = f }).ToList();
            }
        }
    }
}

public sealed class TileGroup
{
    public string Name { get; set; } = "";
    /// <summary>Identity of the frame set or item this sheet belongs to, or null for a
    /// hand-built group. An owned sheet is its set's panel, not a peer of the named groups:
    /// it never appears in the group dropdown, its keys refresh from the owner every time it
    /// opens, and its name is display only.</summary>
    public string? OwnerKey { get; set; }
    /// <summary>Ordered tile keys; order is the platter arrangement (row-major).</summary>
    public List<string> TileKeys { get; set; } = [];
    public List<GroupRevisionInfo> Revisions { get; set; } = [];
    public string? ActiveRevisionId { get; set; }
    public int Columns { get; set; } = 4;
    public int TilePx { get; set; } = 256;
    public int GutterPx { get; set; } = 16;
    /// <summary>Joined blocks: each an ordered, contiguous slice of <see cref="TileKeys"/>
    /// whose cells butt edge-to-edge on the sheet, left→right or stacked top→bottom. An
    /// owned sheet mirrors its set's <see cref="FrameSet.Joins"/> on open.</summary>
    public List<FrameJoin> Joins { get; set; } = [];

    /// <summary>Legacy horizontal-only runs from before joins had an orientation. Set-only:
    /// one load migrates them into <see cref="Joins"/> and the next save drops the field.</summary>
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonPropertyName("SeamlessRuns")]
    public List<List<string>> LegacySeamlessRuns
    {
        set
        {
            if (Joins.Count == 0 && value is { Count: > 0 })
            {
                Joins = value.Select(run => new FrameJoin { Keys = run }).ToList();
            }
        }
    }
    // API-generated images carry no visible watermark, so no corner is reserved by default;
    // set one on a group when using the copy-paste app workflow instead.
    public ReservedCorner Reserved { get; set; } = ReservedCorner.None;
    public string PromptTemplate { get; set; } = "";
    /// <summary>Manifest of the last exported sheet — imports are sliced against this.</summary>
    public SheetManifest? LastExport { get; set; }
    /// <summary>Workspace-relative path of this group's character reference image — any
    /// image showing what the subject looks like (e.g. a portrait), attached to
    /// generations with a match-this-identity clause.</summary>
    public string? CharacterRefFile { get; set; }
    /// <summary>Attach the approved-frames identity reference on this group's generations
    /// (AND-ed with the global setting).</summary>
    public bool UseApprovedRef { get; set; } = true;
    /// <summary>Frames INCLUDED in this group's approved-frames reference grid. Opt-in and
    /// empty by default — attaching every approved frame unless each was clicked off meant
    /// a big library dragged twenty-five stale references into every generation.</summary>
    public List<string> ApprovedRefIncluded { get; set; } = [];
}

/// <summary>One style reference image: a workspace-relative file plus the author's
/// description of how the model should use it.</summary>
public sealed class StyleRefInfo
{
    public required string File { get; set; }
    public string Context { get; set; } = "";
}

public sealed class GenerationSettings
{
    public string ModelId { get; set; } = "gemini-3-pro-image";
    public string ImageSize { get; set; } = "4K";
    /// <summary>Ordered style reference images attached to generation and revision calls,
    /// each with author-supplied context describing how it should be used.</summary>
    public List<StyleRefInfo> StyleRefs { get; set; } = [];
    /// <summary>Attach a grid of the sheet's items' already-approved redrawn frames as an
    /// identity reference, so new generations align with accepted art.</summary>
    /// <summary>Generate this many candidate sheets per click (1–4). Above 1, each call
    /// uses a different top-p so the takes genuinely diverge.</summary>
    public int VersionCount { get; set; } = 1;
    /// <summary>How many jobs may call the API at once; queued jobs wait for a slot.
    /// 1 = strictly serial (rate-limit friendly).</summary>
    public int MaxConcurrentJobs { get; set; } = 1;
    /// <summary>How many times the game's own resolution a redraw is generated at.
    ///
    /// A factor rather than a pixel size, because one sheet can hold a 16px terrain tile and a
    /// 112px barn: "8×" means the same thing to both, where "512px cells" would blow one up
    /// eight times and the other four and a half. A cell goes out at
    /// <c>game.UnitPixels × tile units × this</c>.
    ///
    /// 8 with Blake Stone's 64px tiles is the 512px cell this project generated at before the
    /// factor existed, which is why that is the default.</summary>
    public int UpscaleFactor { get; set; } = DefaultUpscaleFactor;

    public const int DefaultUpscaleFactor = 8;

    /// <summary>Largest sheet edge the chosen model will return. Asked of the model rather
    /// than stored, because it is a fact about the model and not a preference.</summary>
    public int MaxCanvasPx => Generation.ModelOutputSizes.MaxEdge(ModelId);

    /// <summary>What to actually generate at, given how big this sheet's grid is.
    ///
    /// The setting says what is <i>needed</i>; this says what is <i>available</i>. A group whose
    /// grid would compose past the model's ceiling is generated at the largest factor that fits
    /// and resampled up when sliced, rather than failing or being silently cropped. Equal
    /// factors — the normal case — resample not at all.</summary>
    public int GeneratedFactorFor(int sideUnits, int unitPixels, int gutterPx)
    {
        for (var factor = UpscaleFactor; factor > 1; factor--)
        {
            if (Imaging.SheetComposer.CanvasFor(sideUnits, unitPixels * factor, gutterPx) <= MaxCanvasPx)
            {
                return factor;
            }
        }
        return 1;
    }

    /// <summary>Superseded by <see cref="UpscaleFactor"/>; still read so a workspace saved
    /// before the change keeps its resolution (see <see cref="MigrateUpscaleFactor"/>).</summary>
    public int TilePx { get; set; }

    /// <summary>Superseded by <see cref="UpscaleFactor"/>. Preferred over
    /// <see cref="TilePx"/> when migrating: the old pair's <i>target</i> was what the workspace
    /// kept, which is what the factor now means.</summary>
    public int SliceTargetPx { get; set; }

    /// <summary>Turn a pre-factor project's absolute cell size into the equivalent factor.
    ///
    /// Only ever changes a factor still at its default, so re-running is harmless and an
    /// explicit choice is never overwritten. A size that is not a whole multiple of the game's
    /// unit rounds to the nearest factor rather than being ignored — the old values were square
    /// cells for square tiles, and any game where that was true divides exactly.</summary>
    public void MigrateUpscaleFactor(int unitPixels)
    {
        if (unitPixels <= 0 || UpscaleFactor != DefaultUpscaleFactor)
        {
            return;
        }
        var px = SliceTargetPx > 0 ? SliceTargetPx : TilePx;
        if (px > 0)
        {
            UpscaleFactor = Math.Max(1, (int)Math.Round((double)px / unitPixels));
        }
        TilePx = 0;
        SliceTargetPx = 0;
    }
    /// <summary>Model thinking level (minimal/low/medium/high); empty = API default.</summary>
    public string ThinkingLevel { get; set; } = "";
    public string StylePrompt { get; set; } =
        "Redraw this sprite sheet in a clean cel-shaded cartoon style with confident line work " +
        "and flat colors.";
}

public sealed class Project
{
    public int Version { get; set; } = 1;
    /// <summary>Which game plugin this workspace targets (see Games/GameCatalog). The default
    /// is Blake Stone's id, so pre-plugin projects — which have no such field — deserialize
    /// straight onto the game they were made with.</summary>
    public string GameId { get; set; } = "blake-stone";
    /// <summary>Pinned game edition id; empty means "detect from the imported archive".</summary>
    public string EditionId { get; set; } = "";
    public Dictionary<string, TileMeta> Meta { get; set; } = [];
    public List<TileItem> Items { get; set; } = [];
    public List<TileGroup> Groups { get; set; } = [];
    /// <summary>Per-tile redraw version history (tile key → versions, oldest first).</summary>
    public Dictionary<string, List<TileVersionInfo>> TileVersions { get; set; } = [];
    public DarkParams DarkParams { get; set; } = DarkParams.Default;
    /// <summary>Inverse transform: brightens Alternate Dark originals so they enter
    /// generation sheets as light art (the model then redraws them light, and the dark
    /// transform re-darkens the result for display/pack).</summary>
    public DarkParams LightenParams { get; set; } = new(1.55, 0.85, 1.00);
    /// <summary>Which of the game's <see cref="Games.ImportGroup"/>s to import. Empty means all
    /// of them, so a workspace made before the picker existed — or for a game that offers no
    /// choice — behaves exactly as it did.</summary>
    public List<string> ImportGroups { get; set; } = [];
    /// <summary>Sheet grids recorded at import, keyed by sheet id — how a sheet-stitching game
    /// rebuilds a full texture out of individual tiles at pack time.
    ///
    /// Persisted rather than recomputed because packing must work from <c>project.json</c>
    /// alone: the Pack CLI never opens the game's own files, and a workspace outlives the
    /// install it was imported from. Empty for games that pack one texture per file, which is
    /// why it costs those workspaces nothing.</summary>
    public Dictionary<string, Games.SheetLayout> SheetLayouts { get; set; } = [];
    public GenerationSettings Generation { get; set; } = new();
    /// <summary>Persisted jobs rail, newest first, capped at 50 — rebuilt from the live
    /// job list on every save so dismissed jobs drop out.</summary>
    public List<JobRecord> JobHistory { get; set; } = [];
    /// <summary>What was open when the app last saved — restored on load.</summary>
    public UiState Ui { get; set; } = new();
}

/// <summary>Snapshot of one background job for cross-session persistence. The sheet
/// itself lives in the generations/ archive; <see cref="SheetFile"/> points at it so a
/// restored job can be reopened for review.</summary>
public sealed class JobRecord
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string GroupName { get; set; } = "";
    public DateTime Created { get; set; }
    /// <summary>JobState name; in-flight states are mapped to "Interrupted" on restore.</summary>
    public string State { get; set; } = "";
    public string? Error { get; set; }
    public string? VariantLabel { get; set; }
    public string? SheetFile { get; set; }
    /// <summary>Archived composed input sheet, for the Review &amp; Revise flip.</summary>
    public string? InputFile { get; set; }
    public SheetManifest? Manifest { get; set; }
    public List<string> Prompts { get; set; } = [];
    /// <summary>Per-group ordinal so multiple jobs for one group are tellable apart.</summary>
    public int Number { get; set; }
    /// <summary>Placement-tuning snapshot (state == Placing): keyed art lives as PNGs under
    /// jobs/&lt;id&gt;/, transforms here — so Adjust &amp; Apply survives a refresh unsliced.</summary>
    public List<PlacementRecord> Placements { get; set; } = [];
}

/// <summary>One tile of a persisted placement-tuning session.</summary>
public sealed class PlacementRecord
{
    public string TileKey { get; set; } = "";
    public string File { get; set; } = "";
    public bool IsSprite { get; set; }
    public string KeyMode { get; set; } = "-";
    public bool UsedFallback { get; set; }
    public double WrapError { get; set; }
    public bool Included { get; set; } = true;
    public double Scale { get; set; } = 1;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Rotation { get; set; }
    /// <summary>Pixels erased from each edge of the keyed art at apply time.</summary>
    public int TrimPx { get; set; }
    /// <summary>Join member keys in stitch order, when this placement is a virtual joined
    /// sprite; null for an ordinary single tile.</summary>
    public List<string>? JoinKeys { get; set; }
    public bool JoinVertical { get; set; }
    /// <summary>Column count when the join is a grid; 0 for flat runs.</summary>
    public int JoinColumns { get; set; }
    public double AnchorX { get; set; } = 0.5;
    public double AnchorY { get; set; } = 0.5;
    public double BoundsX { get; set; }
    public double BoundsY { get; set; }
    public double BoundsW { get; set; } = 1;
    public double BoundsH { get; set; } = 1;
    public double AutoScale { get; set; } = 1;
    public double AutoOffsetX { get; set; }
    public double AutoOffsetY { get; set; }
    public double AutoRotation { get; set; }
}

/// <summary>Session UI state persisted with the project: what was open when the app
/// closed, so a reload puts the user back where they were.</summary>
public sealed class UiState
{
    public string? ActiveGroupName { get; set; }
    public List<string> OpenTabJobIds { get; set; } = [];
    public string? ActiveTabJobId { get; set; }
    public string ItemsCategory { get; set; } = "";
    public bool ShowRedraw { get; set; }
    /// <summary>Notification kinds the user has hidden from the banner surface.</summary>
    public List<string> HiddenNotifications { get; set; } = [];
}
