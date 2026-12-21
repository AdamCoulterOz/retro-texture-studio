using System.Text.Json;
using TextureStudio.Core.Games;
using TextureStudio.Core.Generation;
using TextureStudio.Core.Imaging;
using TextureStudio.Core.Model;

namespace TextureStudio.App.Services;

/// <summary>Read-only engine-derived reference data for a tile — shown in Properties, never
/// written into the user's own metadata fields. The game plugin supplies everything except
/// <see cref="ArtBounds"/>, which is measured from the decoded original.</summary>
public sealed record CanonicalDisplay(
    string Constant, string? EngineName, string? InGameLabel, string? TypeLabel,
    string? FrameLabel, string? ArtBounds);

/// <summary>All app state and workflow operations. Panes subscribe to OnChange.</summary>
public sealed class StudioState(
    ImageCodec codec, GeminiImageClient gemini, OpenAiImageClient openai,
    WorkspaceService workspace, ContentSearchService content, GameCatalog catalog,
    HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly Dictionary<string, RgbaImage> _originals = [];
    private readonly Dictionary<string, RgbaImage> _redraws = [];
    private readonly Dictionary<string, RgbaImage> _derivedDarks = [];
    private readonly Dictionary<string, string> _urlCache = [];
    private readonly HashSet<string> _urlPending = [];
    private readonly Queue<(string Key, string CacheKey)> _urlQueue = new();
    private readonly List<string> _urlOrder = [];
    private bool _urlPumpRunning;
    private IReadOnlyList<GameAssetFile> _sourceFiles = [];
    private CancellationTokenSource? _autoSaveCts;
    private Task? _autoSaveTask;

    /// <summary>One project.json writer at a time: the snapshot (SyncJobHistory +
    /// serialisation) and the wsWrite both happen while holding it, so a later save always
    /// starts after every earlier one has finished, whether or not any task slot still
    /// references the earlier one.</summary>
    private readonly SemaphoreSlim _projectWriteGate = new(1, 1);

    /// <summary>Advanced (under the write gate) when a workspace closes. Every save captures
    /// it up front and drops itself if it changed by the time the gate is held, so a save
    /// armed for the closed session can never write the reset project.</summary>
    private int _sessionEpoch;

    /// <summary>True for the whole of a close; suppresses new debounced saves.</summary>
    private bool _closingWorkspace;

    /// <summary>The close in progress, so a second Close joins it instead of racing it.</summary>
    private Task? _closeTask;

    /// <summary>True from an open entry's synchronous guard until its pick + probe + load has
    /// finished (or failed). Another open, recent or reconnect is refused meanwhile.</summary>
    private bool _openingWorkspace;

    /// <summary>The open in progress. It never faults, so a Close that arrives mid-open can
    /// wait for it and then close what it loaded, rather than reset state under the load.</summary>
    private Task? _openTask;

    /// <summary>project.json may be written for this session. False from the moment an open
    /// attempt begins until its load has read and parsed project.json (or found it absent), and
    /// it stays false for the rest of the session when that read or parse failed — editing the
    /// blank model afterwards does not make it safe. While false, no auto-save is scheduled and
    /// every gated project.json write (debounce, explicit Save, Flush, close's final write)
    /// drops itself, so a project that failed to load is never overwritten. Cleared only by a
    /// successful project load; set again by the next open attempt.</summary>
    private bool _projectSafeToSave;

    /// <summary>What a gated project.json write did. Close needs to tell these apart: only
    /// <see cref="ProjectWriteOutcome.NotSaved"/> holds the workspace open.</summary>
    private enum ProjectWriteOutcome
    {
        /// <summary>project.json was written.</summary>
        Saved,

        /// <summary>Not written on purpose: the write was armed for a session that has ended,
        /// no workspace is open, or this session's project.json never loaded (see
        /// <see cref="_projectSafeToSave"/>), so writing would overwrite it.</summary>
        Skipped,

        /// <summary>A write was due and did not land: it failed, or the folder refuses writes.
        /// The in-memory project holds changes that are not on disk.</summary>
        NotSaved,
    }

    /// <summary>The project.json save warning this session last put in the banner, or null.
    /// Remembered only so a later successful write (or the end of the session) can take that
    /// warning down again instead of leaving a stale "not saved" on screen.</summary>
    private string? _projectSaveWarning;

    /// <summary>A close has been asked for and has not finished: from the moment
    /// <see cref="CloseWorkspaceAsync"/> publishes its task (including while it waits for an
    /// open to finish) until its reset is done.</summary>
    private bool ClosePending => _closingWorkspace || _closeTask is { IsCompleted: false };

    /// <summary>True once the session captured as <paramref name="epoch"/> has ended, or a
    /// close has begun. Work that awaits re-checks this before it publishes a job, touches
    /// Project or the redraw cache, or issues its next write. A write already issued is not
    /// undone.</summary>
    private bool SessionEnded(int epoch) => epoch != _sessionEpoch || ClosePending;

    /// <summary>Refuse NEW work while a close is pending, with a warning. True when refused.</summary>
    private bool RefuseWhileClosing(string what)
    {
        if (!ClosePending)
        {
            return false;
        }
        Fail($"{what} was not started: the workspace is closing.");
        return true;
    }

    /// <summary>Jobs whose revision has claimed them and not yet reached its finally. Each
    /// revision adds and removes only its own job; nothing else clears this.</summary>
    private readonly HashSet<GenerationJob> _revisionsInFlight = [];

    public WorkspaceService Workspace => workspace;

    public event Action? OnChange;

    /// <summary>The imported game data, or null before an import. Doubles as the "is there
    /// anything to work on" check throughout the app.</summary>
    public IGameArchive? Archive { get; private set; }

    /// <summary>How the loaded game data arrived, so the Game drawer can mark the route that
    /// was used and retire the other. A restore from the workspace reports Search: the file
    /// is already on disk, so offering the file picker again is the misleading option.</summary>
    public enum GameDataRoute { None, Search, File, Workspace }

    /// <summary>Which of the two import routes produced <see cref="Archive"/>.</summary>
    public GameDataRoute GameDataVia { get; private set; } = GameDataRoute.None;

    /// <summary>Every installed game plugin, in chooser order.</summary>
    public IReadOnlyList<IGame> Games => catalog.Games;

    /// <summary>The game this workspace targets. Falls back to the first plugin when the
    /// project names one that is no longer installed, so the workspace still opens.</summary>
    public IGame Game => catalog.Get(Project.GameId);

    /// <summary>The workspace's edition: pinned when the user chose one, otherwise detected
    /// from the imported archive.</summary>
    public GameEdition Edition => GameCatalog.ResolveEdition(Game, Project.EditionId, Archive);

    /// <summary>The file to ask the user for. Once an edition is chosen outright there is one
    /// answer, and listing the other two is noise the reader has to filter. On auto the edition
    /// is whatever the file turns out to be, so every option still applies.</summary>
    /// <summary>What the file picker offers. Pinned to an edition, that is the one file's
    /// extension: a picker that lets you choose a file the app will then refuse is a worse way
    /// of saying no than not offering it.</summary>
    public string ImportAccept =>
        !EditionIsAuto && Edition.ImportFile is { Length: > 0 } pinned &&
        Path.GetExtension(pinned) is { Length: > 0 } ext
            ? $"{ext.ToLowerInvariant()},{ext.ToUpperInvariant()}"
            : Game.ImportAccept;

    public string ImportHint =>
        !EditionIsAuto && Edition.ImportFile is { Length: > 0 } file
            ? file
            : Game.ImportHint;

    /// <summary>True while the edition is being inferred rather than pinned.</summary>
    public bool EditionIsAuto => Game.Editions.All(e => e.Id != Project.EditionId);

    /// <summary>Switching game reinterprets every tile index, so it is only offered on a
    /// workspace with nothing imported and nothing curated yet.</summary>
    public bool CanChangeGame => Archive is null && Project.Items.Count == 0;

    /// <summary>The edition is the key into the engine reference table and picks the pack's
    /// asset directory, so changing it re-labels every curated tile and re-targets the pack.
    /// Unlike the game it stays editable while the workspace is empty — detection can be
    /// wrong, and correcting it costs nothing until there are items indexed against it.</summary>
    public bool CanChangeEdition => Project.Items.Count == 0;

    public void SetGame(string gameId)
    {
        if (Project.GameId == gameId || !CanChangeGame)
        {
            return;
        }
        Project.GameId = gameId;
        Project.EditionId = "";
        ForgetSearchResults();
        SetStatus($"Game set to {Game.Name}. Import {Game.ImportHint} to begin.", "Workspace");
    }

    /// <summary>Pin an edition, or pass null/empty to go back to detecting it. Only the
    /// engine reference table and the pack directory are edition-dependent — the decoded
    /// art is not, so nothing has to be re-read.</summary>
    public void SetEdition(string? editionId)
    {
        var next = Game.Editions.Any(e => e.Id == editionId) ? editionId! : "";
        if (Project.EditionId == next)
        {
            return;
        }
        Project.EditionId = next;
        ForgetSearchResults();
        SetStatus($"Edition: {Edition.Name}{(EditionIsAuto ? " (detected)" : "")}.", "Workspace");
    }

    /// <summary>Hash each copy the search found, so the list can say which release each one is
    /// rather than only where it sits.
    ///
    /// It reads every candidate in full, which is the same read the import would do — so the
    /// cost is one import's worth per copy offered, paid once, to turn a list of paths into a
    /// list of answers. Capped: past a handful the reading outweighs the telling, and a search
    /// that returned thirty copies has a folder problem the list cannot fix.</summary>
    private async Task IdentifyFoundAsync()
    {
        _foundIdentities.Clear();
        if (FoundSources is not { Sources.Count: > 0 and <= 8 } found)
        {
            return;
        }
        foreach (var source in found.Sources)
        {
            try
            {
                var bytes = await content.ReadAsync(source.AssetPath);
                if (bytes is { Length: > 0 })
                {
                    _foundIdentities[source.AssetPath] = IdentifyAssets(bytes);
                }
            }
            catch
            {
                // Unreadable here is not fatal: the row simply says nothing about its version,
                // and picking it will fail with a real message from the import.
            }
        }
    }

    /// <summary>Drop what the last search turned up. The results were filtered for the game and
    /// edition in force when it ran, so once either moves they answer a question nobody asked —
    /// and a copy still listed from the old answer is one click from being imported into a
    /// workspace it does not belong to. The granted folder is kept: that is the user's choice of
    /// where to look, and it is still where they want to look.</summary>
    private void ForgetSearchResults()
    {
        FoundSources = null;
        OtherEditionsFound = 0;
        _foundIdentities.Clear();
    }

    // ---- Packing ----

    /// <summary>Packing needs somewhere to write and something to write — the workspace
    /// folder and at least one applied redraw.</summary>
    public bool CanPack => workspace.IsOpen && !workspace.WritesBlocked && _redraws.Count > 0;

    /// <summary>Where a pack is written, relative to the workspace.</summary>
    public const string PackFolderName = "pack";

    /// <summary>The step a workspace load is on, or null when one is not running. Opening a
    /// workspace is one operation the user waits through, not the four unrelated notices it
    /// used to post to the banner, so it owns an overlay and reports into that instead.</summary>
    public string? LoadingStep { get; private set; }

    private void SetLoading(string step)
    {
        LoadingStep = step;
        Notify();
    }

    /// <summary>Report a step that happens both inside a workspace load and on its own (an
    /// import, say). During a load it feeds the overlay; outside one it is a normal notice.</summary>
    private void SetLoadingOrStatus(string message, string? kind = null)
    {
        if (LoadingStep is not null)
        {
            SetLoading(message);
        }
        else
        {
            SetStatus(message, kind);
        }
    }

    /// <summary>Textures written so far and the total planned, while a pack is running; null
    /// when one is not. The Pack row swaps its button for this, so it is the same number the
    /// status line reports rather than a second source of truth.</summary>
    public (int Done, int Total)? PackProgress { get; private set; }

    /// <summary>Live while a pack runs, so it can be stopped between textures.</summary>
    private CancellationTokenSource? _packCts;

    /// <summary>Stop the running pack after the texture currently being written. Files
    /// already written stay on disk — a pack folder is rebuilt in place, not transactional,
    /// so the next run overwrites them.</summary>
    public void CancelPack() => _packCts?.Cancel();

    /// <summary>Build the game's pack into <c>&lt;workspace&gt;/pack</c>. The game decides what
    /// the pack contains and where each file goes; this only reads the art, applies the
    /// transform each entry asks for, and writes the bytes.
    ///
    /// Existing files are overwritten in place, but stale ones are not removed — the folder is
    /// additive, so deleting it first is the way to get a clean pack.</summary>
    public async Task PackAsync()
    {
        if (RefuseWhileClosing("Packing"))
        {
            return;
        }
        if (!CanPack)
        {
            Fail(workspace.IsOpen
                ? "Nothing to pack yet, apply some redraws first."
                : "Open a workspace first. The pack is written into it.");
            return;
        }
        var plan = Game.PlanPack(Project, Edition, _redraws.Keys.ToList());
        if (plan.Entries.Count == 0)
        {
            Fail($"Nothing to pack for {Game.Name}, apply some redraws first.");
            return;
        }
        Busy = true;
        var epoch = _sessionEpoch;
        // This pack owns its source; the finally clears the field only while it still holds
        // this one, so an older pack finishing late cannot drop a newer pack's cancel handle.
        var packCts = new CancellationTokenSource();
        _packCts = packCts;
        var cancel = packCts.Token;
        PackProgress = (0, plan.Entries.Count);
        SetStatus($"Packing {plan.Entries.Count} textures…", "Progress");
        var written = 0;
        try
        {
            foreach (var entry in plan.Entries)
            {
                if (cancel.IsCancellationRequested || SessionEnded(epoch))
                {
                    break;
                }
                // Originals load lazily (a restored session can pack before any have been
                // decoded), so decode known archive tiles on demand. Unknown keys, such as
                // blank sheet slots, and the no-archive case keep the cache-only lookup.
                var art = PackComposer.Compose(entry, (tileKey, source) =>
                    source == PackSource.Original
                        ? (Archive is not null && _tileOrder.ContainsKey(tileKey)
                            ? GetOriginal(tileKey)
                            : _originals.GetValueOrDefault(tileKey))
                        : _redraws.GetValueOrDefault(tileKey),
                    Project.DarkParams);
                if (art is null)
                {
                    continue; // planned from art that has since been dropped
                }
                // Each encode is a browser round trip, which yields on its own — so the UI
                // stays responsive without an explicit delay; only the status is throttled.
                var packed = await codec.EncodePngAsync(art);
                if (SessionEnded(epoch))
                {
                    break; // closed during the encode: no write into whatever folder is open now
                }
                await workspace.WriteAsync($"{PackFolderName}/{entry.Path}", packed);
                PackProgress = (++written, plan.Entries.Count);
                if (written % 25 == 0)
                {
                    SetStatus($"Packing… {written}/{plan.Entries.Count}", "Progress");
                }
                else if (written % 5 == 0 || written == plan.Entries.Count)
                {
                    // SetStatus already redraws on its own cadence; this only covers the gaps
                    // between those, so a short pack still animates.
                    Notify();
                }
            }
            if (SessionEnded(epoch))
            {
                return; // the workspace closed; its name and folder no longer describe anything
            }
            if (cancel.IsCancellationRequested)
            {
                SetStatus($"Packing stopped at {written} of {plan.Entries.Count} textures. " +
                          $"What was written stays in '{workspace.Name}/{PackFolderName}'; " +
                          "run Pack again to finish it.", "Workspace");
                return;
            }
            var skipped = plan.SkippedTileKeys.Count;
            SetStatus($"Packed {written} textures into '{workspace.Name}/{PackFolderName}' " +
                      $"({plan.TransformedCount} dark variants synthesized" +
                      $"{(skipped > 0 ? $", {skipped} tiles had no art" : "")}). " +
                      $"Point {Game.InstallGuide.PortName} at that folder.");
        }
        catch (Exception ex)
        {
            if (!SessionEnded(epoch))
            {
                await workspace.ProbeWriteAsync(); // never probe a later session's folder
            }
            SetStatus($"⚠ Packing stopped after {written} textures: {FirstLine(ex.Message)}");
        }
        finally
        {
            Busy = false;
            PackProgress = null;
            if (ReferenceEquals(_packCts, packCts))
            {
                _packCts = null;
            }
            packCts.Dispose();
            Notify();
        }
    }

    // ---- Locating installed game content ----

    /// <summary>The read-only folder granted for the locator to search.</summary>
    public ContentSearchService ContentSearch => content;

    /// <summary>Copies of the game found by the last search; null before one has run.</summary>
    /// <summary>What the imported art file turned out to be. Null until something is imported.
    /// Computed once on load rather than on demand: it is a hash of the whole file, and nothing
    /// about it changes while that file is the one loaded.</summary>
    public GameAssetIdentity? AssetIdentity { get; private set; }

    public GameSearchResult? FoundSources { get; private set; }

    /// <summary>Copies the last search found and set aside because they are a different edition
    /// from the pinned one. Zero on auto, where nothing is set aside.</summary>
    public int OtherEditionsFound { get; private set; }

    /// <summary>What each found copy turned out to be, by asset path. Two copies of one edition
    /// are otherwise distinguishable only by where they sit, and where they sit says nothing
    /// about which release they are — this is the thing worth knowing before choosing.</summary>
    public IReadOnlyDictionary<string, GameAssetIdentity> FoundIdentities => _foundIdentities;

    private readonly Dictionary<string, GameAssetIdentity> _foundIdentities = [];

    public bool Searching { get; private set; }

    /// <summary>Grant a folder to search, then scan it. Needs a user gesture for the picker.</summary>
    public async Task PickAndSearchAsync()
    {
        if (await content.PickAsync())
        {
            await SearchForGameDataAsync();
        }
    }

    /// <summary>Re-scan the granted folder — silently on load, or on the user's request.</summary>
    public async Task SearchForGameDataAsync()
    {
        if (Game.Locator is not { } locator || !content.IsOpen || Searching)
        {
            return;
        }
        Searching = true;
        SetStatus($"Searching '{content.Name}' for {Game.Name} game data…", "Progress");
        try
        {
            var all = await locator.FindAsync(content);
            // A pinned edition is an answer, not a preference: copies of the other editions are
            // not near-misses to choose between, they are the wrong game for this workspace.
            // Counted rather than dropped silently, so "nothing found" can say whether the
            // folder held nothing or held the wrong editions.
            OtherEditionsFound = EditionIsAuto
                ? 0
                : all.Sources.Count(source => source.Edition.Id != Project.EditionId);
            FoundSources = EditionIsAuto
                ? all
                : all with { Sources = [.. all.Sources.Where(s => s.Edition.Id == Project.EditionId)] };
            await IdentifyFoundAsync();
            var found = FoundSources.Sources.Count;
            SetStatus(found == 0
                ? $"No {Game.Name} game data under '{content.Name}'" +
                  (FoundSources.Exhausted
                      ? ". The search hit its limit, so try a folder closer to the game."
                      : $" ({FoundSources.DirectoriesVisited} folders searched).")
                : $"Found {found} cop{(found == 1 ? "y" : "ies")} of {Game.Name} under " +
                  $"'{content.Name}'.");
        }
        catch (Exception ex)
        {
            FoundSources = null;
            SetStatus($"⚠ Search of '{content.Name}' failed: {FirstLine(ex.Message)}");
        }
        finally
        {
            Searching = false;
            Notify();
        }
    }

    /// <summary>Stop searching that folder and forget the grant.</summary>
    public async Task ForgetContentRootAsync()
    {
        var name = content.Name;
        await content.ForgetAsync();
        FoundSources = null;
        SetStatus($"Stopped searching '{name}'.", "Workspace");
    }

    /// <summary>Import a located copy: read its art container and run the normal import.
    /// The edition is left to detection, which reads the same file name the locator did — a
    /// stale manual pin that disagrees with the file is dropped rather than mislabelling the
    /// import.</summary>
    public async Task ImportFoundSourceAsync(GameSource source)
    {
        if (RefuseWhileClosing("The import"))
        {
            return;
        }
        if (!workspace.IsOpen)
        {
            Fail("Open a workspace first. Everything you do is stored there.");
            return;
        }
        var epoch = _sessionEpoch;
        try
        {
            Busy = true;
            SetStatus($"Reading {source.AssetFileName} from {source.DisplayPath}…", "Progress");
            var files = await ReadAssetFilesAsync(source);
            if (SessionEnded(epoch))
            {
                return; // closed while reading: never load into the reset (or a later) project
            }
            if (files.Count == 0)
            {
                Fail($"Could not read {source.AssetPath}, re-grant the search folder.");
                return;
            }
            // Choosing a copy on auto answers the edition question outright: the user has just
            // pointed at one release, so record it rather than leaving the workspace to keep
            // re-deriving it from the file. Search no longer offers the other editions when one
            // is pinned, so the mismatch branch this replaces cannot arise from here.
            if (EditionIsAuto)
            {
                Project.EditionId = source.Edition.Id;
            }
            LoadGameData(files);
        }
        catch (Exception ex)
        {
            Fail($"{Game.Name} game data load failed: {FirstLine(ex.Message)}");
        }
        finally
        {
            Busy = false;
            Notify();
        }
    }

    public Project Project { get; private set; } = new();
    /// <summary>Every tile the archive holds, in the game's own order. One list: what a
    /// tile *is* belongs to the game, and the app only ever needs its kind.</summary>
    public List<string> TileKeys { get; } = [];

    /// <summary>Position of each tile in the game's enumeration — "engine order" for
    /// sorting an item's frames, without the app knowing what an id means.</summary>
    private readonly Dictionary<string, int> _tileOrder = [];

    /// <summary>Workspace file name → tile id, so redraws on disk can be matched back.</summary>
    private readonly Dictionary<string, string> _fileToTile = [];

    /// <summary>Sort key for a tile; unknown tiles sort last rather than throwing.</summary>
    public int TileOrder(string tileId) =>
        _tileOrder.TryGetValue(tileId, out var order) ? order : int.MaxValue;
    public List<string> Selection { get; } = [];
    public TileGroup? ActiveGroup { get; set; }
    public bool ShowRedraw { get; set; }
    public string CategoryFilter { get; set; } = "";
    /// <summary>How many times the game's own resolution generation runs at.</summary>
    public int UpscaleFactor
    {
        get => Project.Generation.UpscaleFactor;
        set => Project.Generation.UpscaleFactor = Math.Max(1, value);
    }

    /// <summary>Pixel size of one grid unit at the factor the user asked for. What a given group
    /// actually composes at can be lower — see <see cref="GeneratedFactorFor"/>.</summary>
    public int UnitPx => Game.UnitPixels * UpscaleFactor;

    /// <summary>The factor this group can actually be generated at.
    ///
    /// The setting is what the workspace should end up with; the model has its own ceiling, and
    /// a big grid reaches it first. Planning the grid costs nothing but arithmetic, so it is
    /// planned once at one pixel per unit purely to learn how many units across it is, and the
    /// factor is chosen from that.</summary>
    public int GeneratedFactorFor(TileGroup group)
    {
        var probe = SheetComposer.PlanLayoutRuns(
            group.TileKeys, 1, 0, JoinRunsOf(group), UnitsOf, Game.KindOf);
        return Project.Generation.GeneratedFactorFor(probe.Side, Game.UnitPixels, group.GutterPx);
    }

    /// <summary>A tile's grid footprint, from the opened archive. Falls back to 1x1 so layout
    /// still works for a workspace whose archive has not loaded yet — every game that has no
    /// units is 1x1 anyway.</summary>
    public TileUnits UnitsOf(string tileKey) =>
        _tileUnits.TryGetValue(tileKey, out var units) ? units : TileUnits.Single;

    /// <summary>A tile's native art size in source pixels, for aspect-correct rendering.
    /// Before the originals decode it falls back to the grid footprint — the same ratio for
    /// art that fills its box, close for art that rounds up into one — and a game whose tiles
    /// are uniform reads 1x1 either way.</summary>
    public (int Width, int Height) ArtSizeOf(string tileKey)
    {
        if (_originals.TryGetValue(tileKey, out var art))
        {
            return (art.Width, art.Height);
        }
        var units = UnitsOf(tileKey);
        return (units.X, units.Y);
    }

    /// <summary>Inline style pinning an element to a tile's own aspect. Every view that renders
    /// a frame uses this, so a 1x2 villager is a 1x2 box everywhere — rather than a square the
    /// art is stretched or letterboxed into.</summary>
    public string AspectStyle(string tileKey)
    {
        var (width, height) = ArtSizeOf(tileKey);
        return FormattableString.Invariant($"aspect-ratio:{width}/{height};");
    }

    private readonly Dictionary<string, TileUnits> _tileUnits = [];

    public const string ApiKeyFileName = "gemini-api-key.txt";

    private string _apiKey = "";

    /// <summary>Persisted to the workspace in its own file (never in project.json, so the
    /// project stays shareable).</summary>
    public string ApiKey
    {
        get => _apiKey;
        set
        {
            if (_apiKey == value)
            {
                return;
            }
            _apiKey = value;
            _ = PersistApiKeyAsync();
        }
    }

    private async Task PersistApiKeyAsync()
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            return;
        }
        try
        {
            await workspace.WriteAsync(ApiKeyFileName, System.Text.Encoding.UTF8.GetBytes(_apiKey));
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not persist API key: {FirstLine(ex.Message)}");
        }
    }

    public const string OpenAiKeyFileName = "openai-api-key.txt";

    private string _openAiApiKey = "";

    /// <summary>OpenAI key, persisted like the Gemini key: its own workspace file,
    /// never in project.json.</summary>
    public string OpenAiApiKey
    {
        get => _openAiApiKey;
        set
        {
            if (_openAiApiKey == value)
            {
                return;
            }
            _openAiApiKey = value;
            _ = PersistOpenAiKeyAsync();
        }
    }

    private async Task PersistOpenAiKeyAsync()
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            return;
        }
        try
        {
            await workspace.WriteAsync(OpenAiKeyFileName, System.Text.Encoding.UTF8.GetBytes(_openAiApiKey));
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not persist OpenAI API key: {FirstLine(ex.Message)}");
        }
    }

    /// <summary>True when the configured model runs on the OpenAI provider.</summary>
    public bool UsesOpenAi => OpenAiImageClient.IsOpenAiModel(Project.Generation.ModelId);

    /// <summary>Whether the configured provider has a credential: the Gemini key, or for
    /// OpenAI the key or a signed-in ChatGPT plan, whichever is selected.</summary>
    public bool HasProviderCredential =>
        UsesOpenAi
            ? (UseChatGptPlan ? ChatGptPlan is not null : !string.IsNullOrWhiteSpace(OpenAiApiKey))
            : !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>The refusal a missing credential gets, naming what to set.</summary>
    private string MissingCredentialMessage =>
        !UsesOpenAi ? "⚠ Set your Gemini API key first (Settings → Model API)."
        : UseChatGptPlan ? "⚠ Sign in with ChatGPT first (Settings → Model API)."
        : "⚠ Set your OpenAI API key first (Settings → Model API).";

    // ---- ChatGPT plan usage: an alternative to the OpenAI API key ----
    // Persisted in its own workspace file like the keys — never in project.json, so the
    // project stays shareable. Holds the rotating refresh token, so it is as sensitive as a key.

    public const string ChatGptPlanFileName = "chatgpt-plan.json";
    public const string ChatGptAgentName = "Retro Texture Studio";

    private sealed record ChatGptPlanFile(bool UseForOpenAi, ChatGptPlanAuth.Credentials? Credentials);

    /// <summary>The signed-in plan credential, or null.</summary>
    public ChatGptPlanAuth.Credentials? ChatGptPlan { get; private set; }

    /// <summary>OpenAI requests use the plan rather than the API key. Image generation is
    /// excluded from plan usage by OpenAI today, so with this on, OpenAI image jobs fail
    /// with the provider's refusal — the plan is for the text assists.</summary>
    public bool UseChatGptPlan
    {
        get => _useChatGptPlan;
        set
        {
            if (_useChatGptPlan != value)
            {
                _useChatGptPlan = value;
                _ = PersistChatGptPlanAsync();
                Notify();
            }
        }
    }

    private bool _useChatGptPlan;
    private ChatGptPlanAuth.PendingSignIn? _chatGptPending;
    private ChatGptPlanClient? _planClient;
    private ChatGptPlanClient PlanClient => _planClient ??= new ChatGptPlanClient(http);

    /// <summary>True while a sign-in tab is open and its callback has not come back.</summary>
    public bool ChatGptSignInPending => _chatGptPending is not null;

    /// <summary>Start a sign-in: a fresh PKCE attempt, reusing the issued client id after the
    /// first registration. Returns the authorize URL for the caller to open, or null with a
    /// warning when this studio is not on 127.0.0.1 (the only host that can receive it).</summary>
    public string? BeginChatGptSignIn(Uri baseUri, string hostId)
    {
        if (ChatGptPlanAuth.RedirectFor(baseUri) is not { } redirect)
        {
            SetStatus("⚠ Sign in with ChatGPT needs the studio opened at http://127.0.0.1.");
            return null;
        }
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            SetStatus("⚠ Open a writable workspace first: the sign-in is saved there.");
            return null;
        }
        _chatGptPending = ChatGptPlanAuth.NewPending(redirect, ChatGptPlan?.ClientId);
        Notify();
        return ChatGptPlanAuth.BuildAuthorizeUrl(_chatGptPending, hostId, ChatGptAgentName);
    }

    /// <summary>Finish a sign-in from the callback URL the callback tab handed over.</summary>
    public async Task CompleteChatGptSignInAsync(string callbackUrl)
    {
        if (_chatGptPending is not { } pending)
        {
            SetStatus("⚠ A ChatGPT sign-in callback arrived, but no sign-in was started here. " +
                      "Start it again from Settings → Model API.");
            return;
        }
        try
        {
            var callback = ChatGptPlanAuth.ParseCallback(callbackUrl, pending);
            var credentials = await ChatGptPlanAuth.ExchangeCodeAsync(http, callback, pending);
            ChatGptPlan = credentials;
            _useChatGptPlan = true;
            await PersistChatGptPlanAsync();
            SetStatus(credentials.CanUsePlan
                ? $"Signed in with ChatGPT as {credentials.Email ?? credentials.Name ?? credentials.AccountId}."
                : "⚠ Signed in with ChatGPT, but plan usage was not granted — sign in again " +
                  "and allow this app to use your plan.");
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ ChatGPT sign-in failed: {FirstLine(ex.Message)}");
        }
        finally
        {
            _chatGptPending = null;
            Notify();
        }
    }

    public void CancelChatGptSignIn()
    {
        _chatGptPending = null;
        Notify();
    }

    public async Task SignOutChatGptAsync()
    {
        ChatGptPlan = null;
        _useChatGptPlan = false;
        await PersistChatGptPlanAsync();
        SetStatus("Signed out of ChatGPT; OpenAI requests use the API key again.");
        Notify();
    }

    /// <summary>A current plan access token, refreshed (and the rotated pair persisted)
    /// when it is within two minutes of expiry.</summary>
    public async Task<string> ChatGptAccessTokenAsync(CancellationToken ct = default)
    {
        var plan = ChatGptPlan ?? throw new InvalidOperationException(
            "Not signed in with ChatGPT (Settings → Model API).");
        if (plan.ExpiresWithin(TimeSpan.FromMinutes(2), DateTimeOffset.UtcNow))
        {
            try
            {
                ChatGptPlan = plan = await ChatGptPlanAuth.RefreshAsync(http, plan, ct);
                await PersistChatGptPlanAsync();
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"The ChatGPT sign-in could not be renewed ({FirstLine(ex.Message)}). " +
                    "Sign in again from Settings → Model API.", ex);
            }
        }
        return plan.AccessToken;
    }

    /// <summary>The bearer for an OpenAI request: the plan's token or the API key.</summary>
    private Task<string> OpenAiBearerAsync(CancellationToken ct) =>
        UseChatGptPlan ? ChatGptAccessTokenAsync(ct) : Task.FromResult(OpenAiApiKey);

    /// <summary>Models the plan offers (for the text assists). Empty on failure, with a warning.</summary>
    public async Task<IReadOnlyList<ChatGptPlanClient.PlanModel>> ChatGptPlanModelsAsync()
    {
        try
        {
            return await PlanClient.ListModelsAsync(await ChatGptAccessTokenAsync());
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not list ChatGPT plan models: {FirstLine(ex.Message)}");
            return [];
        }
    }

    /// <summary>A text answer from the plan — the entry point the organising and naming
    /// assists build on. Throws with the provider's reason (including the weekly cap).</summary>
    public async Task<string> AskChatGptPlanAsync(
        string model, string instructions, string userText,
        IReadOnlyList<byte[]>? images = null, CancellationToken ct = default) =>
        await PlanClient.RespondAsync(
            await ChatGptAccessTokenAsync(ct), model, instructions, userText, images, ct);

    /// <summary>The last Test's outcome, shown on the ChatGPT plan card itself — a success
    /// is not a warning, so the banner would hide it. Null before any test.</summary>
    public (bool Ok, string Message)? ChatGptTestResult { get; private set; }

    /// <summary>A Test is in flight; the card shows its progress step.</summary>
    public string? ChatGptTestProgress { get; private set; }

    /// <summary>Prove the plan works end to end: list its models, then ask the first for a
    /// one-word reply. Progress and outcome are shown on the plan card.</summary>
    public async Task TestChatGptPlanAsync()
    {
        if (ChatGptTestProgress is not null)
        {
            return;
        }
        ChatGptTestResult = null;
        try
        {
            ChatGptTestProgress = "Listing your plan's models…";
            Notify();
            var models = await PlanClient.ListModelsAsync(await ChatGptAccessTokenAsync());
            if (models.Count == 0)
            {
                ChatGptTestResult = (false, "The plan lists no models for this app.");
                return;
            }
            ChatGptTestProgress = $"Asking {models[0].DisplayName} for a reply…";
            Notify();
            var reply = await AskChatGptPlanAsync(
                models[0].Slug, "Answer with exactly one word.", "Reply with the word: ready");
            ChatGptTestResult = (true,
                $"Works: {models[0].DisplayName} replied \"{reply.Trim()}\". " +
                $"{models.Count} model{(models.Count == 1 ? "" : "s")} available: " +
                string.Join(", ", models.Select(m => m.DisplayName)) + ".");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ChatGPT plan test failed: {ex}");
            ChatGptTestResult = (false, FirstLine(ex.Message));
        }
        finally
        {
            ChatGptTestProgress = null;
            Notify();
        }
    }

    private async Task PersistChatGptPlanAsync()
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            return;
        }
        try
        {
            if (ChatGptPlan is null && !_useChatGptPlan)
            {
                await workspace.WriteAsync(ChatGptPlanFileName, "{}"u8.ToArray());
                return;
            }
            await workspace.WriteAsync(ChatGptPlanFileName,
                JsonSerializer.SerializeToUtf8Bytes(new ChatGptPlanFile(_useChatGptPlan, ChatGptPlan)));
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not save the ChatGPT sign-in: {FirstLine(ex.Message)}");
        }
    }

    private async Task LoadChatGptPlanAsync()
    {
        ChatGptPlan = null;
        _useChatGptPlan = false;
        _chatGptPending = null;
        if (await workspace.ReadAsync(ChatGptPlanFileName) is not { Length: > 2 } bytes)
        {
            return;
        }
        try
        {
            var file = JsonSerializer.Deserialize<ChatGptPlanFile>(bytes);
            ChatGptPlan = file?.Credentials;
            _useChatGptPlan = file?.UseForOpenAi == true && ChatGptPlan is not null;
        }
        catch (JsonException ex)
        {
            SetStatus($"⚠ The saved ChatGPT sign-in could not be read ({FirstLine(ex.Message)}); " +
                      "sign in again.");
        }
    }
    public bool Busy { get; private set; }

    // Background generation/import jobs. Each opened job lives in its own main-area tab,
    // fully decoupled from the group grid (the always-present first tab); ActiveJob is the
    // job tab currently fronted, null = the grid tab.
    public List<GenerationJob> Jobs { get; } = [];
    public List<GenerationJob> OpenTabs { get; } = [];
    public GenerationJob? ActiveJob { get; set; }

    public void SelectGridTab()
    {
        ActiveJob = null;
        Notify();
    }

    /// <summary>The newest job holding a placement session for this frame — the door back
    /// into Adjust &amp; Apply for its baked position and size. Joined frames match through
    /// their run's member list.</summary>
    public GenerationJob? PlacementJobFor(string key) =>
        Jobs.Where(j =>
                (j.Placements?.Any(p => p.TileKey == key || p.JoinKeys?.Contains(key) == true) ?? false) ||
                (j.PendingPlacements?.Any(r => r.TileKey == key || r.JoinKeys?.Contains(key) == true) ?? false))
            .OrderByDescending(j => j.Created)
            .FirstOrDefault();

    // One-shot handoff to the placement workbench: the next time it seeds its focus it
    // lands on this frame instead of the first placement.
    private string? _placementFocusRequest;

    public void RequestPlacementFocus(string key) => _placementFocusRequest = key;

    public string? TakePlacementFocusRequest()
    {
        var key = _placementFocusRequest;
        _placementFocusRequest = null;
        return key;
    }

    /// <summary>The fourth column's Edit: reopen the job that baked this frame straight
    /// into Adjust &amp; Apply, landed on this frame.</summary>
    public async Task EditFramePlacementAsync(string key)
    {
        if (PlacementJobFor(key) is not { } job)
        {
            SetStatus("⚠ No redraw session holds this frame yet — generate and apply a sheet first.");
            return;
        }
        RequestPlacementFocus(key);
        await SelectJobAsync(job);
    }

    public void SelectJob(GenerationJob job) => _ = SelectJobAsync(job);

    public async Task SelectJobAsync(GenerationJob job)
    {
        if (!OpenTabs.Contains(job))
        {
            OpenTabs.Add(job);
        }
        ActiveJob = job;
        job.NotificationDismissed = true;
        Notify();
        // Jobs restored from history reload their archived sheet on first open.
        if (job.RawPng is null && job.SheetFile is not null &&
            job.State == JobState.Ready)
        {
            if (await workspace.ReadAsync(job.SheetFile) is { Length: > 0 } png)
            {
                await AttachSheetPngAsync(job, png);
                Notify();
            }
            else
            {
                SetStatus($"⚠ Archived sheet not found: {job.SheetFile}");
            }
        }
        // An applied job reopens straight back into Adjust & Apply: its keyed frames and
        // transforms were kept for exactly this, so small corrections stay possible at any
        // later time. Applying again mints a fresh revision, same as any apply.
        if (job.State == JobState.Done && job.Placements is null &&
            job.PendingPlacements is { Count: > 0 })
        {
            job.State = JobState.Placing;
        }
        if (job.State == JobState.Placing && job.Placements is null &&
            job.PendingPlacements is { Count: > 0 })
        {
            await HydratePlacementsAsync(job);
        }
    }

    /// <summary>Rebuild the Adjust &amp; Apply session from its persisted snapshot — keyed
    /// PNGs from jobs/&lt;id&gt;/ plus saved transforms; no re-slicing.</summary>
    private async Task HydratePlacementsAsync(GenerationJob job)
    {
        var records = job.PendingPlacements!;
        var restored = new List<SlicePlacement>();
        var done = 0;
        foreach (var record in records)
        {
            SetLoadingOrStatus($"Restoring placements… {++done}/{records.Count}", "Progress");
            Notify();
            var png = await workspace.ReadAsync(record.File);
            if (png is null)
            {
                continue;
            }
            var keyed = await codec.DecodePngAsync(png);
            var placement = new SlicePlacement
            {
                TileKey = record.TileKey,
                Keyed = keyed,
                IsSprite = record.IsSprite,
                KeyMode = record.KeyMode,
                UsedFallback = record.UsedFallback,
                WrapError = record.WrapError,
                Auto = new SpritePlacement(record.AutoScale, record.AutoOffsetX,
                    record.AutoOffsetY, record.AutoRotation),
                AnchorX = record.AnchorX,
                AnchorY = record.AnchorY,
                BoundsX = record.BoundsX,
                BoundsY = record.BoundsY,
                BoundsW = record.BoundsW,
                BoundsH = record.BoundsH,
                Included = record.Included,
                Scale = record.Scale,
                OffsetX = record.OffsetX,
                OffsetY = record.OffsetY,
                Rotation = record.Rotation,
                TrimPx = record.TrimPx,
                JoinKeys = record.JoinKeys,
                JoinVertical = record.JoinVertical,
                JoinColumns = record.JoinColumns,
            };
            placement.PreviewUrl = await TrimmedPreviewAsync(placement);
            restored.Add(placement);
            await Task.Delay(1);
        }
        job.Placements = restored;
        job.PendingPlacements = null;
        SetStatus($"Placement session restored, {restored.Count} tiles, no re-slice needed.");
        Notify();
    }

    /// <summary>Placement edits only need a debounced save (transforms snapshot into job
    /// history) — no global re-render.</summary>
    public void SchedulePlacementSave() => ScheduleAutoSave();

    /// <summary>Erase an N-pixel ring around the keyed art — for ghosted box edges the
    /// keyer left behind. Erased, never cropped: cropping would move the image's frame of
    /// reference and silently shift every transform built on it. Returns the input
    /// untouched for zero, so the common case allocates nothing.</summary>
    public static RgbaImage TrimEdges(RgbaImage keyed, int trimPx)
    {
        if (trimPx <= 0)
        {
            return keyed;
        }
        var trimmed = new RgbaImage(keyed.Width, keyed.Height, (byte[])keyed.Pixels.Clone());
        var t = Math.Min(trimPx, Math.Min(keyed.Width, keyed.Height) / 2);
        for (var y = 0; y < trimmed.Height; y++)
        {
            var edgeRow = y < t || y >= trimmed.Height - t;
            for (var x = 0; x < trimmed.Width; x++)
            {
                if (edgeRow || x < t || x >= trimmed.Width - t)
                {
                    trimmed.Pixels[trimmed.Offset(x, y) + 3] = 0;
                }
            }
        }
        return trimmed;
    }

    private bool _sheetSortAsc = true;

    /// <summary>Sort the open sheet into the game's own tile order; alternate presses flip
    /// the direction. The order writes through to the owning set.</summary>
    public void SortSheetCells(TileGroup group)
    {
        var sorted = group.TileKeys.OrderBy(TileOrder).ToList();
        if (!_sheetSortAsc)
        {
            sorted.Reverse();
        }
        _sheetSortAsc = !_sheetSortAsc;
        group.TileKeys.Clear();
        group.TileKeys.AddRange(sorted);
        SyncSheetOrderToOwner(group);
        ValidateRuns(group);
        Notify();
    }

    /// <summary>A joined bake cut back into its member tiles: sequential crops along the
    /// stitch axis at each member's native footprint x factor, matching StitchRun's own
    /// geometry (horizontal members bottom-aligned, vertical members left-aligned). A grid
    /// bake splits twice, exactly inverting StitchGrid: row bands off the top, then columns
    /// out of each band. A plain placement passes through untouched.</summary>
    private List<(string Key, RgbaImage Image)> SplitJoinedBake(SlicePlacement placement, RgbaImage baked)
    {
        if (placement.JoinKeys is not { Count: > 1 } members)
        {
            return [(placement.TileKey, baked)];
        }
        var parts = new List<(string, RgbaImage)>(members.Count);
        if (placement.JoinColumns > 1 && placement.JoinColumns < members.Count)
        {
            var bandY = 0;
            foreach (var band in members.Chunk(placement.JoinColumns))
            {
                var bandH = Math.Min(
                    band.Max(k => GetOriginal(k).Height) * UpscaleFactor, baked.Height);
                var y0 = Math.Min(bandY, baked.Height - bandH);
                var bandX = 0;
                foreach (var member in band)
                {
                    var native = GetOriginal(member);
                    var w = Math.Min(native.Width * UpscaleFactor, baked.Width);
                    var h = Math.Min(native.Height * UpscaleFactor, bandH);
                    parts.Add((member,
                        baked.Crop(Math.Min(bandX, baked.Width - w), y0 + bandH - h, w, h)));
                    bandX += w;
                }
                bandY += bandH;
            }
            return parts;
        }
        var offset = 0;
        foreach (var member in members)
        {
            var native = GetOriginal(member);
            var w = Math.Min(native.Width * UpscaleFactor, baked.Width);
            var h = Math.Min(native.Height * UpscaleFactor, baked.Height);
            parts.Add(placement.JoinVertical
                ? (member, baked.Crop(0, Math.Min(offset, baked.Height - h), w, h))
                : (member, baked.Crop(Math.Min(offset, baked.Width - w), baked.Height - h, w, h)));
            offset += placement.JoinVertical ? h : w;
        }
        return parts;
    }

    /// <summary>The editor preview of a placement with its trim applied — what the stage
    /// shows, so the trim's effect is visible before apply.</summary>
    public Task<string> TrimmedPreviewAsync(SlicePlacement placement) =>
        codec.ToDataUrlAsync(TrimEdges(placement.Keyed, placement.TrimPx));

    /// <summary>The serializable snapshot of a job's live placements — transforms plus the
    /// path each keyed PNG is archived at. One shape shared by the history sync and the
    /// apply path, so a job reopened years later rebuilds the same session.</summary>
    private List<PlacementRecord> PlacementRecordsOf(GenerationJob job) =>
        (job.Placements ?? []).Select(p => new PlacementRecord
        {
            TileKey = p.TileKey,
            File = PlacementFile(job, p.TileKey),
            IsSprite = p.IsSprite,
            KeyMode = p.KeyMode,
            UsedFallback = p.UsedFallback,
            WrapError = p.WrapError,
            Included = p.Included,
            Scale = p.Scale,
            OffsetX = p.OffsetX,
            OffsetY = p.OffsetY,
            Rotation = p.Rotation,
            TrimPx = p.TrimPx,
            JoinKeys = p.JoinKeys,
            JoinVertical = p.JoinVertical,
            JoinColumns = p.JoinColumns,
            AnchorX = p.AnchorX,
            AnchorY = p.AnchorY,
            BoundsX = p.BoundsX,
            BoundsY = p.BoundsY,
            BoundsW = p.BoundsW,
            BoundsH = p.BoundsH,
            AutoScale = p.Auto.Scale,
            AutoOffsetX = p.Auto.OffsetX,
            AutoOffsetY = p.Auto.OffsetY,
            AutoRotation = p.Auto.Rotation,
        }).ToList();

    /// <summary>Write each keyed tile PNG under jobs/&lt;id&gt;/ so the Adjust &amp; Apply
    /// session can be rebuilt after a refresh without re-slicing.</summary>
    private async Task PersistPlacementArtAsync(GenerationJob job)
    {
        if (!workspace.IsOpen || workspace.WritesBlocked || job.Placements is null || ClosePending)
        {
            return;
        }
        var epoch = _sessionEpoch;
        try
        {
            // Let the placement grid render and become interactive first — encoding N
            // full-size PNGs on the single WASM thread right away made the whole step
            // feel frozen. The art never changes during tuning, so late is fine.
            await Task.Delay(3000);
            foreach (var placement in job.Placements)
            {
                if (job.State != JobState.Placing || SessionEnded(epoch))
                {
                    return; // applied, discarded or closed while we waited
                }
                var keyedPng = await codec.EncodePngAsync(placement.Keyed);
                if (SessionEnded(epoch))
                {
                    return; // never write this session's art into a later workspace
                }
                await workspace.WriteAsync(PlacementFile(job, placement.TileKey), keyedPng);
                await Task.Delay(30);
            }
            ScheduleAutoSave(); // transform snapshot lands alongside the art
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not save placement session: {FirstLine(ex.Message)}");
        }
    }

    /// <summary>Next per-group job ordinal (max existing + 1, counting history too).</summary>
    private int NextJobNumber(TileGroup group) =>
        Jobs.Where(j => j.Group == group).Select(j => j.Number)
            .Concat(Project.JobHistory.Where(r => r.GroupName == group.Name).Select(r => r.Number))
            .DefaultIfEmpty(0).Max() + 1;

    /// <summary>Mirror the live jobs rail into the project (newest first, capped at 50) —
    /// runs on every save, so dismissed jobs drop out of history too.</summary>
    private void SyncJobHistory()
    {
        Project.JobHistory = Jobs.Take(50).Select(j => new JobRecord
        {
            Id = j.Id,
            Kind = j.Kind,
            GroupName = j.Group.Name,
            Created = j.Created,
            Error = j.Error,
            VariantLabel = j.VariantLabel,
            SheetFile = j.SheetFile,
            State = PersistedState(j).ToString(),
            Manifest = j.Manifest,
            Prompts = j.Prompts.ToList(),
            Number = j.Number,
            InputFile = j.InputFile,
            Placements = j.Placements is not null
                ? PlacementRecordsOf(j)
                : (j.PendingPlacements ?? []),
        }).ToList();
        // What's open right now, so a reload lands back here. User preferences that live
        // on Ui (like the notification filter) must carry over — this rebuild replaces
        // the whole object.
        Project.Ui = new UiState
        {
            ActiveGroupName = ActiveGroup?.Name,
            OpenTabJobIds = OpenTabs.Select(j => j.Id).ToList(),
            ActiveTabJobId = ActiveJob?.Id,
            ItemsCategory = CategoryFilter,
            ShowRedraw = ShowRedraw,
            HiddenNotifications = Project.Ui.HiddenNotifications,
        };
    }

    /// <summary>The state a job is saved as: its live state, with one narrow exception. When a
    /// close cancels a revision that is still in flight, the sheet being revised is untouched
    /// (a revision commits only at its very end) and already archived, so the job is saved as
    /// Ready and reopens reviewable. Nothing else is remapped: a new generation that is
    /// Running can have archived its raw reply before it attached it, and that must still
    /// restore as Interrupted.</summary>
    private JobState PersistedState(GenerationJob job) =>
        _closingWorkspace && job.CancelRequested && _revisionsInFlight.Contains(job) &&
        job.State is JobState.Queued or JobState.Running &&
        job.RawPng is not null && job.SheetFile is not null
            ? JobState.Ready
            : job.State;

    private static string PlacementFile(GenerationJob job, string tileKey) =>
        $"jobs/{job.Id}/{tileKey.Replace(':', '_')}.png";

    /// <summary>Rebuild the jobs rail from persisted history. In-flight states become
    /// Interrupted; a Placing job whose sheet is archived returns to review.</summary>
    private void RestoreJobHistory()
    {
        Jobs.Clear();
        OpenTabs.Clear();
        ActiveJob = null;
        foreach (var record in Project.JobHistory.Take(50))
        {
            var group = Project.Groups.FirstOrDefault(g => g.Name == record.GroupName);
            if (group is null)
            {
                continue; // the group was deleted since — nothing to reopen against
            }
            if (!Enum.TryParse<JobState>(record.State, out var state))
            {
                state = JobState.Interrupted;
            }
            state = state switch
            {
                JobState.Queued or JobState.Running => JobState.Interrupted,
                // A persisted placement snapshot resumes Adjust & Apply directly; without
                // one, fall back to review (sheet archived) or interrupted.
                JobState.Placing when record.Placements.Count > 0 => JobState.Placing,
                JobState.Placing => record.SheetFile is null
                    ? JobState.Interrupted
                    : JobState.Ready,
                // A Ready record with no archived sheet has nothing to review — restored
                // as Ready it rendered NO pane at all (the review bar needs pixels), a
                // ghost tab with no Dismiss anywhere. Interrupted gives it its card.
                JobState.Ready when record.SheetFile is null => JobState.Interrupted,
                _ => state,
            };
            var job = new GenerationJob
            {
                Id = record.Id,
                Kind = record.Kind,
                Group = group,
                Manifest = record.Manifest ?? group.LastExport ?? PlanGroup(group).Manifest,
                Created = record.Created,
                State = state,
                VariantLabel = record.VariantLabel,
                Error = record.Error,
                SheetFile = record.SheetFile,
                NotificationDismissed = true, // history never re-toasts
                Number = record.Number,
                InputFile = record.InputFile,
            };
            if (state == JobState.Placing && record.Placements.Count > 0)
            {
                job.PendingPlacements = record.Placements;
            }
            job.Prompts.AddRange(record.Prompts);
            Jobs.Add(job);
        }
        RestoreUiState();
    }

    /// <summary>Reopen what was open last session: group, job tabs, items filters.</summary>
    private void RestoreUiState()
    {
        var ui = Project.Ui;
        if (ui.ActiveGroupName is { Length: > 0 } groupName &&
            Project.Groups.FirstOrDefault(g => g.Name == groupName) is { } group)
        {
            ActiveGroup = group;
        }
        ShowRedraw = ui.ShowRedraw;
        CategoryFilter = ui.ItemsCategory ?? "";
        OpenTabs.Clear();
        foreach (var id in ui.OpenTabJobIds)
        {
            if (Jobs.FirstOrDefault(j => j.Id == id) is { } tabJob)
            {
                OpenTabs.Add(tabJob);
            }
        }
        ActiveJob = ui.ActiveTabJobId is { Length: > 0 } activeId
            ? OpenTabs.FirstOrDefault(j => j.Id == activeId)
            : null;
        if (ActiveJob is { } active)
        {
            _ = SelectJobAsync(active); // lazy-loads its sheet / placement snapshot
        }
    }

    /// <summary>Cancel a queued or running job. During the arming countdown this stops the
    /// run before the API call ever fires (no credits burned); mid-flight it aborts the
    /// HTTP call.</summary>
    public void CancelJob(GenerationJob job)
    {
        if (job.State is not (JobState.Queued or JobState.Running))
        {
            return;
        }
        job.CancelRequested = true;
        job.Cts.Cancel();
        Notify();
    }

    /// <summary>The 5s arming window: the toast counts down and cancel is free. Throws
    /// OperationCanceledException if cancelled before it elapses.</summary>
    private async Task ArmCountdownAsync(GenerationJob job)
    {
        for (var second = 5; second > 0; second--)
        {
            job.Countdown = second;
            Notify();
            await Task.Delay(1000, job.Cts.Token);
        }
        job.Countdown = 0;
        job.Cts.Token.ThrowIfCancellationRequested();
    }

    /// <summary>Cancelled toasts read "cancelled" for 2s, then close themselves.</summary>
    private async Task AutoCloseCancelToastAsync(GenerationJob job)
    {
        await Task.Delay(2000);
        job.NotificationDismissed = true;
        Notify();
    }

    public void CloseJobTab(GenerationJob job)
    {
        OpenTabs.Remove(job);
        // A closed tab keeps its history entry but not its pixels: the archived sheet on
        // disk is the source of truth, and re-opening reloads it (OpenJob). Every Ready job
        // used to pin its full-resolution PNG for the whole session, which is what starved
        // the growth-capped dev heap out from under the revise composite.
        if (job.SheetFile is not null && job.State == JobState.Ready)
        {
            job.Sheet = null;
            job.RawPng = null;
        }
        if (ActiveJob == job)
        {
            ActiveJob = null;
        }
        Notify();
    }

    public void DismissJob(GenerationJob job)
    {
        Jobs.Remove(job);
        OpenTabs.Remove(job);
        job.Sheet = null;
        job.RawPng = null;
        job.PreviewUrl = null;
        if (ActiveJob == job)
        {
            ActiveJob = null;
        }
        Notify();
    }

    public void Notify()
    {
        OnChange?.Invoke();
        ScheduleAutoSave();
    }

    /// <summary>Report a failure. Always shown: a failure the banner hid would be the silent
    /// kind this app has been removing, so the warning mark is added when missing.</summary>
    public void Fail(string message) =>
        SetStatus(message.StartsWith('⚠') ? message : "⚠ " + message, "Errors");

    /// <summary>Current notification banner (top of the main pane); persists until
    /// dismissed or replaced by the next message.</summary>
    public string? Banner { get; private set; }

    public void DismissBanner()
    {
        Banner = null;
        Notify();
    }

    /// <summary>Why this session's project.json could not be read or parsed, or null. Separate
    /// from <see cref="Banner"/> on purpose: the banner is dismissible and any later Fail
    /// replaces it, but this stays for as long as the failed folder is open, so the workspace
    /// wizard can keep showing a recovery state instead of new-project setup. Set only by a
    /// load that actually failed. An open still in progress is not a failure, and neither is a
    /// folder with no project.json. Cleared when an open attempt is admitted, when the session
    /// resets on close, and when a project.json read and parse succeeds.</summary>
    public string? ProjectLoadFailure { get; private set; }

    /// <summary>Drop the load failure, and the banner too while it still shows that same
    /// failure. Any other message in the banner is left alone.</summary>
    private void ClearProjectLoadFailure()
    {
        if (ProjectLoadFailure is null)
        {
            return;
        }
        if (Banner == ProjectLoadFailure)
        {
            Banner = null;
        }
        ProjectLoadFailure = null;
    }

    /// <summary>Notification kinds the banner filter can hide (Application drawer).</summary>
    /// <summary>The only banner category left. Kept as a list so the settings UI and the
    /// persisted <c>HiddenNotifications</c> set keep working unchanged.</summary>
    public static readonly string[] NotificationKinds = ["Errors"];

    public void ToggleNotificationKind(string kind)
    {
        if (!Project.Ui.HiddenNotifications.Remove(kind))
        {
            Project.Ui.HiddenNotifications.Add(kind);
        }
        Notify();
    }

    /// <summary>Errors are the only thing that earns an ad-hoc banner. Everything else is
    /// progress, and progress belongs where the user is waiting for it — the workspace
    /// overlay, the pack row, a job card — not as a notice that interrupts and then goes.
    /// Untagged callers are still caught by the wording they already use.</summary>
    private static bool IsError(string message, string? kind) =>
        kind == "Errors"
        || (kind is null
            && (message.StartsWith('⚠') || message.Contains("failed") ||
                message.Contains("Could not")));

    private void SetStatus(string message, string? kind = null)
    {
        if (IsError(message, kind) && !Project.Ui.HiddenNotifications.Contains("Errors"))
        {
            Banner = message;
        }
        Notify();
    }

    /// <summary>Import the workspace game's asset container: enumerate its non-empty tiles,
    /// then decode and mirror them into the workspace in the background.</summary>
    /// <summary>Hash the file and look it up. A match says the bytes are identical to a release
    /// we know, which is a stronger claim than counting what came out of them: the count is
    /// whatever that release holds, by definition. No match is not an error — a file can be fine
    /// and simply not be in the table — so it is reported as unrecognised rather than wrong.</summary>
    private GameAssetIdentity IdentifyAssets(byte[] bytes)
    {
        var sha1 = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(bytes));
        return new GameAssetIdentity(
            Game.KnownAssetVersions.FirstOrDefault(v => v.Sha1 == sha1), sha1);
    }

    /// <summary>Whether an import group is currently included. Empty means all of them, so an
    /// untouched project — and every project made before the picker existed — reads as
    /// everything ticked.</summary>
    public bool ImportsGroup(string id) =>
        Project.ImportGroups.Count == 0 || Project.ImportGroups.Contains(id);

    /// <summary>How many groups are included right now, so the UI can refuse to untick the
    /// last one.</summary>
    public int SelectedImportGroupCount =>
        Project.ImportGroups.Count == 0 ? Game.ImportGroups.Count : Project.ImportGroups.Count;

    /// <summary>Include or exclude one import group.
    ///
    /// "Empty means all" keeps the default free, but it also means an empty list cannot be used
    /// to say "none" — the two would be the same stored value. So unticking the last group is
    /// refused here as well as disabled in the UI, and a full selection is stored back as empty
    /// so "everything" has exactly one representation.</summary>
    public void SetImportGroup(string id, bool include)
    {
        var all = Game.ImportGroups.Select(group => group.Id).ToList();
        var selected = Project.ImportGroups.Count == 0 ? [.. all] : Project.ImportGroups.ToList();
        if (include)
        {
            if (!selected.Contains(id))
            {
                selected.Add(id);
            }
        }
        else
        {
            if (selected.Count <= 1)
            {
                return; // importing nothing is not a state worth being able to reach
            }
            selected.Remove(id);
        }
        // Keep the game's own order rather than click order, so the stored list reads sensibly.
        Project.ImportGroups = selected.Count == all.Count ? [] : [.. all.Where(selected.Contains)];
        Notify();
    }

    /// <summary>Read every file the game wants out of a located copy.
    ///
    /// The game names the files and the app fetches them, because only the app can read a
    /// directory. For a single-file game that is one named read; for Stardew Valley it is a walk
    /// of the copy's tree followed by a few hundred.</summary>
    private async Task<IReadOnlyList<GameAssetFile>> ReadAssetFilesAsync(GameSource source)
    {
        var listing = await ListContentFilesAsync(source.DirectoryPath);
        var wanted = Game.AssetPathsFor(source.Edition, listing, Project.ImportGroups);
        var files = new List<GameAssetFile>(wanted.Count);
        var read = 0;
        foreach (var relative in wanted)
        {
            var full = source.DirectoryPath.Length == 0 ? relative : $"{source.DirectoryPath}/{relative}";
            var bytes = await content.ReadAsync(full);
            if (bytes is { Length: > 0 })
            {
                files.Add(new GameAssetFile(relative, bytes));
            }
            if (++read % 50 == 0)
            {
                SetStatus($"Reading game data… {read}/{wanted.Count}", "Progress");
            }
        }
        return files;
    }

    /// <summary>Every file at or below a directory in the granted search root, root-relative.
    /// Bounded the same way the locators are, so a mis-aimed grant gives up instead of
    /// hanging.</summary>
    private async Task<IReadOnlyList<string>> ListContentFilesAsync(string root)
    {
        const int maxDirectories = 4096;
        var files = new List<string>();
        var queue = new Queue<string>([root]);
        var visited = 0;
        while (queue.Count > 0 && visited < maxDirectories)
        {
            var path = queue.Dequeue();
            visited++;
            var entries = await ((IDirectoryTree)content).ListAsync(path, CancellationToken.None);
            foreach (var file in entries.Files)
            {
                files.Add(path.Length == 0 ? file : $"{path}/{file}");
            }
            foreach (var directory in entries.Directories)
            {
                queue.Enqueue(path.Length == 0 ? directory : $"{path}/{directory}");
            }
        }
        // Paths come back relative to the granted root; the game wants them relative to the copy.
        return root.Length == 0
            ? files
            : [.. files.Select(path => path.StartsWith(root + "/", StringComparison.Ordinal)
                ? path[(root.Length + 1)..]
                : path)];
    }

    /// <summary>Workspace mirrors are one flat directory — <c>wsList</c> reads a single level —
    /// so a nested asset path is folded into the file name and unfolded on the way back. A
    /// single-file game's name contains no separator, so its mirror is untouched by this and old
    /// workspaces keep loading.</summary>
    private const string SourcePathSeparator = "__";

    private static string FlattenSourcePath(string path) =>
        path.Replace("/", SourcePathSeparator);

    private static string UnflattenSourcePath(string name) =>
        name.Replace(SourcePathSeparator, "/");

    /// <summary>Identity of a whole import. One file hashes to itself, so a single-file game's
    /// digest is unchanged and its <c>KnownAssetVersions</c> table keeps matching. Several files
    /// hash as a digest of their own path/digest pairs, which identifies the <i>set</i> — no
    /// published table names such a thing today, so it serves as a fingerprint the user can
    /// compare rather than a version claim.</summary>
    private GameAssetIdentity IdentifyAssets(IReadOnlyList<GameAssetFile> files)
    {
        if (files.Count == 1)
        {
            return IdentifyAssets(files[0].Bytes);
        }
        var lines = files
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .Select(file =>
                $"{file.Path} {Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(file.Bytes))}");
        return IdentifyAssets(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines)));
    }

    /// <summary>Whether a file is the edition this workspace is pinned to. Always true on auto,
    /// where the file decides. Opening the archive is the only way to ask — the extension is a
    /// strong hint and the detector uses it, but a renamed file has to be read.</summary>
    public bool MatchesPinnedEdition(IGameArchive archive) =>
        EditionIsAuto || Game.DetectEdition(archive).Id == Project.EditionId;

    public void LoadGameData(IReadOnlyList<GameAssetFile> files,
                             GameDataRoute via = GameDataRoute.Search)
    {
        Archive = Game.OpenArchive(files);
        GameDataVia = via;
        _sourceFiles = files;
        AssetIdentity = IdentifyAssets(files);
        // A sheet-stitching game can only rebuild its sheets at pack time from grids recorded
        // now, while the game's own files are in reach. Written into the project so the Pack CLI
        // — which never sees them — can plan the same pack.
        Project.SheetLayouts = Archive.SheetLayouts.Count == 0
            ? []
            : Archive.SheetLayouts.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        TileKeys.Clear();
        _originals.Clear();
        ResetUrlCache();
        _artBoxCache.Clear();
        _tileOrder.Clear();
        _fileToTile.Clear();
        _tileUnits.Clear();
        foreach (var tile in Archive.Tiles)
        {
            _tileOrder[tile.Id] = TileKeys.Count;
            _fileToTile[Game.WorkspaceFileName(tile.Id)] = tile.Id;
            _tileUnits[tile.Id] = tile.Units;
            TileKeys.Add(tile.Id);
        }
        var label = files.Count == 1 ? files[0].Path : $"{files.Count} files";
        SetLoadingOrStatus($"{Game.Name}, {Edition.Name} game data from {label}: " +
                  $"{TileKeys.Count} tiles.");
        _ = DecodeAllAndPersistAsync(label);
    }

    /// <summary>Where a tile's art lives inside the workspace — the game decides, so the
    /// names survive an id-scheme change.</summary>
    public string FileNameFor(string key) => Game.WorkspaceFileName(key);

    /// <summary>Decode every tile up front; when a workspace is open, persist the decoded
    /// originals (and the source archive itself) so the folder is a self-contained mirror.</summary>
    private async Task DecodeAllAndPersistAsync(string label)
    {
        var allKeys = TileKeys.ToList();
        var persist = workspace.IsOpen && !workspace.WritesBlocked;
        // On a restore the bytes were just read out of source/ itself — writing them back is
        // several seconds of File System Access ceremony to change nothing.
        var restored = GameDataVia == GameDataRoute.Workspace;
        if (persist)
        {
            try
            {
                if (!restored)
                {
                    // Batched: a write is ~100ms of File System Access ceremony, so per-file the
                    // source mirror alone took a minute and the originals took hours.
                    foreach (var chunk in _sourceFiles.Chunk(16))
                    {
                        await workspace.WriteFilesAsync("source",
                            [.. chunk.Select(f => new WorkspaceService.FileWrite(
                                FlattenSourcePath(f.Path), f.Bytes))]);
                        SetLoadingOrStatus($"Copying game data into the workspace…", "Progress");
                    }
                }
                // Skip re-writing originals when the workspace already holds every tile we
                // need. Containment, not an exact count: a slicing-rule change (the Bear
                // becoming whole) re-mints ids and leaves the old tiles' PNGs behind, and an
                // equality check would read that leftover as "incomplete" and re-write all
                // fifteen thousand files on every load forever.
                var existing = (await workspace.ListAsync("originals"))
                    .ToHashSet(StringComparer.Ordinal);
                persist = !allKeys.All(key => existing.Contains(FileNameFor(key)));
            }
            catch (Exception ex)
            {
                persist = false;
                await workspace.ProbeWriteAsync();
                SetStatus($"⚠ Workspace write failed ({FirstLine(ex.Message)}). Decoding " +
                          "in memory only. Write access must return before changes can be " +
                          "saved or safe Close can complete.");
            }
        }
        if (restored && !persist)
        {
            // A restore over a complete mirror has nothing to write, so there is no reason to
            // decode 15k tiles up front either: each decodes on first sight, which moves the
            // cost from a minutes-long boot grind to the moments that actually show the art.
            // An INCOMPLETE mirror (an interrupted import) still falls through and heals.
            SetLoadingOrStatus(kind: "Progress",
                message: $"{label}: {TileKeys.Count} tiles, workspace '{workspace.Name}' already up to date.");
            await EnsureItemLayerAsync();
            return;
        }
        var done = 0;
        var batch = new List<WorkspaceService.TilePngWrite>(64);

        async Task<bool> FlushAsync()
        {
            if (batch.Count == 0)
            {
                return true;
            }
            try
            {
                await workspace.WriteTilePngsAsync("originals", batch);
                batch.Clear();
                return true;
            }
            catch (Exception ex)
            {
                batch.Clear();
                await workspace.ProbeWriteAsync();
                SetStatus($"⚠ Workspace write failed ({FirstLine(ex.Message)}), " +
                          "continuing decode in memory only.");
                return false;
            }
        }

        foreach (var key in allKeys)
        {
            RgbaImage image;
            try
            {
                image = GetOriginal(key);
            }
            catch (Exception ex)
            {
                SetStatus($"Decode failed for {key}: {ex.Message}");
                continue;
            }
            if (persist)
            {
                batch.Add(new WorkspaceService.TilePngWrite(
                    FileNameFor(key), image.Width, image.Height, image.Pixels));
                if (batch.Count == 64)
                {
                    persist = await FlushAsync();
                    // The flush's own await yields between batches, keeping the UI live.
                    SetLoadingOrStatus($"Decoding tiles… {done}/{allKeys.Count} (writing workspace)",
                        "Progress");
                }
            }
            if (++done % 200 == 0)
            {
                SetLoadingOrStatus($"Decoding tiles… {done}/{allKeys.Count}"
                                   + (persist ? " (writing workspace)" : ""), "Progress");
                await Task.Delay(1);
            }
        }
        if (persist)
        {
            await FlushAsync();
        }
        SetLoadingOrStatus(kind: "Progress", message: $"{label}: {TileKeys.Count} tiles decoded" +
                  (workspace.IsOpen ? $", workspace '{workspace.Name}' up to date." : "."));
        await EnsureItemLayerAsync();
    }

    public RgbaImage GetOriginal(string key)
    {
        if (_originals.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var image = Archive!.Decode(key);
        _originals[key] = image;
        return image;
    }

    public bool HasRedraw(string key) => _redraws.ContainsKey(key);

    public RgbaImage? GetRedraw(string key) => _redraws.GetValueOrDefault(key);

    public void SetRedraw(string key, RgbaImage image, bool persist = true)
    {
        _redraws[key] = image;
        _derivedDarks.Clear();
        InvalidateUrl(key, redraw: true);
        // Dark tiles sourcing this art render a derived image; refresh them too.
        foreach (var (otherKey, meta) in Project.Meta)
        {
            if (meta.VariantId is not null && VariantBase(otherKey) == key)
            {
                InvalidateUrl(otherKey, redraw: true);
            }
        }
        if (persist && workspace.IsOpen)
        {
            _ = PersistRedrawAsync(key, image);
        }
    }

    private async Task PersistRedrawAsync(string key, RgbaImage image)
    {
        try
        {
            await workspace.WriteAsync($"redraws/{FileNameFor(key)}", await codec.EncodePngAsync(image));
        }
        catch (Exception ex)
        {
            SetStatus($"Workspace write failed for {key}: {ex.Message}");
        }
    }

    public TileMeta GetMeta(string key)
    {
        if (!Project.Meta.TryGetValue(key, out var meta))
        {
            meta = new TileMeta();
            Project.Meta[key] = meta;
        }
        return meta;
    }

    /// <summary>Display image honoring the A/B toggle.
    /// DerivedDark: darkened copy of its light source's redraw.
    /// AlternateDark: its own redraw (or the specified light source's) IS light-form art —
    /// the display is always the darkened version, never the raw redraw.</summary>
    public RgbaImage GetDisplay(string key) =>
        ShowRedraw ? RedrawnDisplay(key) : GetOriginal(key);

    /// <summary>The redrawn-form display image regardless of the toggle — what GetDisplay
    /// shows when Preview is on. The URL pump builds "|r"/"|da"/"join|" art from THIS,
    /// never from GetDisplay: the pump used to read the live toggle, so entries still
    /// queued when the user toggled Preview off drained as ORIGINALS cached under redraw
    /// keys — and the poisoned entries made the Preview button look dead from then on.</summary>
    private RgbaImage RedrawnDisplay(string key)
    {
        var meta = Project.Meta.GetValueOrDefault(key);
        if (VariantForm(key) is { DerivesFromBase: false })
        {
            // All redraws are drawn light; a variant with its own art is that art transformed.
            return _redraws.TryGetValue(key, out var ownArt)
                ? CachedDark(key, ownArt)
                : GetOriginal(key);
        }
        if (_redraws.TryGetValue(key, out var redraw))
        {
            return redraw;
        }
        if (VariantForm(key) is { DerivesFromBase: true })
        {
            var sourceKey = VariantBase(key);
            if (sourceKey is not null && _redraws.TryGetValue(sourceKey, out var lightRedraw))
            {
                return CachedDark(key, lightRedraw);
            }
        }
        return GetOriginal(key);
    }

    /// <summary>Whether this frame has redrawn art to show: the same question
    /// <see cref="GetDisplay"/> answers, minus the <see cref="ShowRedraw"/> toggle itself —
    /// the toggle decides what is drawn right now, this decides what exists.
    ///
    /// Deliberately NOT <see cref="HasRedraw"/>, which only asks whether a redraw is stored
    /// against this key. A variant that derives from its base holds none of its own: its art is
    /// computed from the base, so it is redrawn exactly when the base is, and falls back to the
    /// original when it is not. A variant with its own art is the opposite case — that art is
    /// drawn light and transformed, so a stored redraw is the whole test.
    ///
    /// Keep this in step with GetDisplay above; they are the same branch written twice, once for
    /// the image and once for the count, and a count that disagreed with what Preview draws would
    /// be worse than no count at all.</summary>
    public bool HasRedrawnArt(string key)
    {
        if (VariantForm(key) is { DerivesFromBase: false })
        {
            return _redraws.ContainsKey(key);
        }
        if (_redraws.ContainsKey(key))
        {
            return true;
        }
        if (VariantForm(key) is { DerivesFromBase: true })
        {
            var sourceKey = VariantBase(key);
            return sourceKey is not null && _redraws.ContainsKey(sourceKey);
        }
        return false;
    }

    private RgbaImage CachedDark(string key, RgbaImage lightArt)
    {
        if (!_derivedDarks.TryGetValue(key, out var dark))
        {
            dark = DarkGenerator.Apply(lightArt, Project.DarkParams);
            _derivedDarks[key] = dark;
        }
        return dark;
    }

    // ---- Engine reference metadata (read-only; the game plugin owns it) ----

    private Task? _metadataTask;

    /// <summary>Fetch the active game's reference table once. The table is a static asset so
    /// Core stays HTTP-free — see <see cref="IGameMetadata"/>.</summary>
    private Task EnsureMetadataAsync() => _metadataTask ??= LoadMetadataAsync();

    private async Task LoadMetadataAsync()
    {
        // Games are singletons, so a table already fetched for this game stays good across
        // workspace switches; only a switch to a different game needs a fetch.
        if (Game.Metadata is not { IsLoaded: false } metadata)
        {
            return;
        }
        if (metadata.AssetPath.Length == 0)
        {
            // A provider that computes its answers from tile ids has no table to fetch. Load it
            // with nothing so it flips to loaded, rather than fetching "" and reporting a
            // failure for reference data that is working fine.
            metadata.Load([]);
            return;
        }
        try
        {
            metadata.Load(await http.GetByteArrayAsync(metadata.AssetPath));
        }
        catch (Exception ex)
        {
            metadata.Load([]); // degrade to no reference data rather than retry on every tile
            SetStatus($"⚠ {Game.Name} reference data unavailable ({FirstLine(ex.Message)}), " +
                      "engine names and frame labels will be blank.", "Errors");
        }
        Notify();
    }

    /// <summary>Engine reference data for a tile; null when the game ships none, the tile is
    /// unknown, or the table is still loading (a load is kicked off on first call).</summary>
    public CanonicalDisplay? GetCanonical(string key)
    {
        if (Archive is null || Game.Metadata is not { } metadata)
        {
            return null;
        }
        if (!metadata.IsLoaded)
        {
            _ = EnsureMetadataAsync();
            return null;
        }
        return metadata.Lookup(Edition, key) is { } tile
            ? new CanonicalDisplay(tile.Constant, tile.EngineName, tile.InGameLabel,
                tile.TypeLabel, tile.FrameLabel, ArtBounds(key))
            : null;
    }

    private readonly Dictionary<string, (int X, int Y, int W, int H)?> _artBoxCache = [];

    /// <summary>Opaque-art bounding box of the original tile, in its own pixel space.</summary>
    private (int X, int Y, int W, int H)? GetArtBox(string key)
    {
        if (_artBoxCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var box = SpriteFootprint.OpaqueBounds(GetOriginal(key), alphaThreshold: 0);
        _artBoxCache[key] = box;
        return box;
    }

    /// <summary>Opaque-art bounding box of the original sprite, e.g. "34×46 @ (15,18)".</summary>
    private string? ArtBounds(string key) =>
        GetArtBox(key) is { } box ? $"{box.W}×{box.H} @ ({box.X},{box.Y})" : "empty";

    // ---- Item layer (Category → Item → Frame) ----

    public List<TileItem> SelectedItems { get; } = [];

    public TileItem? SelectedItem => SelectedItems.Count == 1 ? SelectedItems[0] : null;

    /// <summary>Frame edit mode (toggled by [Edit] in the set column's header): shows the
    /// drag handle and × on frame rows. Resets whenever the selection changes.</summary>
    public bool FrameEditMode { get; set; }

    /// <summary>Set edit mode (toggled by [Edit] in the Item column's header): shows the drag
    /// handle and × on set *rows*. Deliberately a second flag rather than one shared edit
    /// mode — the two columns edit different things (sets here, frames there), and one flag
    /// would reveal handles in a column the user was not editing.</summary>
    public bool SetEditMode { get; set; }

    /// <summary>Plain click: select (or deselect when already the sole selection).
    /// Additive click (cmd/ctrl): toggle membership for multi-item operations.</summary>
    public void SelectItem(TileItem? item, bool additive = false)
    {
        if (item is null)
        {
            SelectedItems.Clear();
        }
        else if (additive)
        {
            if (!SelectedItems.Remove(item))
            {
                SelectedItems.Add(item);
            }
        }
        else if (SelectedItems.Count == 1 && SelectedItems[0] == item)
        {
            SelectedItems.Clear();
        }
        else
        {
            SelectedItems.Clear();
            SelectedItems.Add(item);
        }
        Selection.Clear();
        Selection.AddRange(SelectedItems.SelectMany(i => i.TileKeys));
        FrameEditMode = false;
        SetEditMode = false;
        Notify();
    }

    /// <summary>Add a run of items (shift-click range or select-all) to the selection,
    /// preserving order and skipping ones already selected.</summary>
    public void SelectItemRange(IEnumerable<TileItem> items)
    {
        foreach (var item in items)
        {
            if (!SelectedItems.Contains(item))
            {
                SelectedItems.Add(item);
            }
        }
        Selection.Clear();
        Selection.AddRange(SelectedItems.SelectMany(i => i.TileKeys));
        FrameEditMode = false;
        SetEditMode = false;
        Notify();
    }

    /// <summary>Rename all selected items; items ending up with the same name (and kind)
    /// combine into one item whose frames re-sort into engine order. Also merges a single
    /// renamed item into an existing same-category same-name item.</summary>
    public void RenameSelectedItems(string name)
    {
        name = name.Trim();
        if (SelectedItems.Count == 0)
        {
            return;
        }
        foreach (var item in SelectedItems)
        {
            item.Name = name;
        }
        TileItem? merged = null;
        if (name.Length > 0)
        {
            // Any other item with this name joins the merge — neither category nor frame
            // kind is a barrier (the merged item keeps the first/canonical item's category).
            var sameName = Project.Items
                .Where(i => i.Name == name)
                .ToList();
            if (sameName.Count > 1)
            {
                merged = MergeItems(sameName);
            }
        }
        if (merged is not null)
        {
            SelectedItems.Clear();
            SelectedItems.Add(merged);
            Selection.Clear();
            Selection.AddRange(merged.TileKeys);
            SetStatus($"Merged into '{merged.Name}', {merged.TileKeys.Count} frames " +
                      $"[{merged.Category}].");
            return; // SetStatus already notified
        }
        Notify();
    }

    public void SetSelectedItemsCategory(string category)
    {
        foreach (var item in SelectedItems)
        {
            item.Category = category;
        }
        Notify();
    }

    private TileItem MergeItems(List<TileItem> items)
    {
        var target = items[0];
        // Kind is per frame, never per item: an item is a thing, and a thing can be made of
        // a wall panel and a sprite. Every stage that cares asks Game.KindOf(tileKey) for the
        // frame in front of it, so nothing downstream needs the item to be uniform.
        foreach (var source in items.Skip(1))
        {
            target.TileKeys.AddRange(source.TileKeys);
            Project.Items.Remove(source);
        }
        target.TileKeys = target.TileKeys
            .Distinct()
            .OrderBy(TileOrder)
            .ToList();
        target.IsAnimation = target.IsAnimation || target.TileKeys.Count > 1;
        return target;
    }

    /// <summary>Detach a frame from an item; it becomes its own unnamed item (same category)
    /// right after, so no tile is ever orphaned. Removing the last frame removes the item.</summary>
    public void RemoveFrame(TileItem item, string key)
    {
        if (!item.TileKeys.Remove(key))
        {
            return;
        }
        var standalone = new TileItem
        {
            Name = "",
            Category = item.Category,
            TileKeys = [key],
        };
        var index = Project.Items.IndexOf(item);
        Project.Items.Insert(index < 0 ? Project.Items.Count : index + 1, standalone);
        if (item.TileKeys.Count == 0)
        {
            Project.Items.Remove(item);
            SelectedItems.Remove(item);
        }
        Selection.Remove(key);
        Notify();
    }

    // ---- UI display-size preferences (persisted with the layout) ----

    /// <summary>Items-grid zoom expressed as COLUMN COUNT — cells stretch to fill the
    /// panel width, so zoom detents by columns at the current width.</summary>
    public int ItemColumns { get; set; } = 5;
    public int FrameThumbSize { get; set; } = 40;

    public void BumpItemTileSize(int direction) =>
        ItemColumns = Math.Clamp(ItemColumns - direction, 2, 12); // zoom in = fewer columns

    public void BumpFrameThumbSize(int direction) =>
        FrameThumbSize = Math.Clamp(FrameThumbSize + direction * 8, 24, 96);

    /// <summary>Build the item layer if this workspace has none yet — which is every fresh
    /// import, since items are derived from the tiles rather than authored. Then re-assert
    /// the invariants that a hand-edited or restored project could have broken.</summary>
    public async Task EnsureItemLayerAsync()
    {
        if (Archive is null)
        {
            return;
        }
        if (Project.Items.Count == 0)
        {
            await EnsureMetadataAsync();
            var allKeys = TileKeys.ToList();
            Project.Items = ItemLayerBuilder.Build(allKeys, Project.Meta, HintsFor);
            SetStatus($"Item layer built: {Project.Items.Count} items from {allKeys.Count} tiles.");
        }
        ReconcileDuplicateItems();
        foreach (var group in Project.Groups)
        {
            ValidateRuns(group);
        }
    }



    public List<TileVersionInfo> VersionsFor(string key) =>
        Project.TileVersions.GetValueOrDefault(key) ?? [];

    /// <summary>Make one of a tile's recorded versions its live redraw (persisted).</summary>
    public async Task SwitchTileVersionAsync(string key, TileVersionInfo version)
    {
        if (!workspace.IsOpen)
        {
            SetStatus("Version switching needs the workspace.");
            return;
        }
        var png = await workspace.ReadAsync(version.File);
        if (png is null)
        {
            SetStatus($"Version file missing: {version.File}");
            return;
        }
        SetRedraw(key, await codec.DecodePngAsync(png));
        GetMeta(key).ActiveVersionId = version.Id;
        SetStatus($"{key} → version {version.Id} ({version.Kind}, {version.GroupName}).");
        Notify();
    }

    /// <summary>Open a frame set's redraw sheet — a panel the set owns, not a named group.
    ///
    /// The sheet is still a <see cref="TileGroup"/> underneath, because the whole pipeline —
    /// compose, jobs, revisions, pack — runs on groups; but an owned group is that set's
    /// vehicle, invisible in the group dropdown, its keys refreshed from the set every time it
    /// opens. Generation stays an explicit press of the sheet's own Generate button, the same
    /// as any hand-built group.</summary>
    public void OpenFrameSheet(TileItem item, string setName, IReadOnlyList<string> keys, string ownerId)
    {
        // A variant travels with its base: one that derives from the base is computed, never
        // generated, so it stays off the sheet; one with its own art rides along beside its
        // base, since that art is what the model redraws (lightened, see Prepared).
        var frames = keys
            .Where(key => !IsDerivedDark(key))
            .SelectMany(key => new[] { key }.Concat(
                VariantsOf(key).Where(v => VariantForm(v) is { DerivesFromBase: false })))
            .Distinct()
            .ToList();
        if (frames.Count == 0)
        {
            SetStatus("Nothing to put on a sheet: the set has no frames with art of their own.");
            return;
        }
        var itemName = item.Name.Length > 0 ? item.Name : ItemNamePlaceholder(item);
        var displayName = setName.Length > 0 ? $"{itemName} \u00b7 {setName}" : itemName;
        var group = Project.Groups.FirstOrDefault(g => g.OwnerKey == ownerId)
            // Adopt a sheet made before ownership existed, so it does not linger as a twin.
            ?? Project.Groups.FirstOrDefault(g => g.OwnerKey is null && g.Name == displayName);
        if (group is null)
        {
            group = new TileGroup();
            Project.Groups.Add(group);
        }
        group.OwnerKey = ownerId;
        group.Name = displayName;
        group.TileKeys = frames;
        // The sheet mirrors its set: joins are authored at the frames level and ride in
        // here on every open, so both views always agree.
        if (OwnerSetOf(group) is { } ownerSet)
        {
            group.Joins = ownerSet.Joins;
        }
        ValidateRuns(group);
        ActiveGroup = group;
        Notify();
    }

    /// <summary>The frame set an owned sheet belongs to, resolved from its OwnerKey.</summary>
    public FrameSet? OwnerSetOf(TileGroup group)
    {
        if (group.OwnerKey is not { } owner || !owner.StartsWith("set:", StringComparison.Ordinal))
        {
            return null;
        }
        var parts = owner.Split(':');
        if (parts.Length != 3)
        {
            return null;
        }
        return Project.Items.FirstOrDefault(i => i.Id == parts[1])
            ?.FrameSets.FirstOrDefault(set => set.Id == parts[2]);
    }

    /// <summary>Sheet-grid reorders write through to the owning set, so the set's frame
    /// order IS the sheet order — the sheet refreshes from the set on every open, and a
    /// reorder that lived only on the sheet would silently revert.</summary>
    public void SyncSheetOrderToOwner(TileGroup group)
    {
        if (OwnerSetOf(group) is not { } ownerSet)
        {
            return;
        }
        var order = group.TileKeys.Where(ownerSet.TileKeys.Contains).ToList();
        var rest = ownerSet.TileKeys.Where(k => !order.Contains(k));
        ownerSet.TileKeys = [.. order, .. rest];
    }

    /// <summary>Whether the item's spare frames are open in the set column.</summary>
    public bool SpareSelected { get; private set; }

    public void SelectSpare()
    {
        SpareSelected = !SpareSelected;
        if (SpareSelected)
        {
            SelectedSet = null;
            ReferencesSelected = false;
        }
        SheetViewOpen = false;
        Notify();
    }

    /// <summary>Which face the set column shows for the open set: its frames grid, or its
    /// redraw sheet. The sheet moved INTO this column — the main window is only jobs now —
    /// and switching sets returns to Frames, so the segment always describes what's
    /// visible.</summary>
    public bool SheetViewOpen { get; set; }

    /// <summary>The frame the fourth column shows large — the last one clicked (or d-pad
    /// stepped to) in the frames grid. Esc or the column's × clears it.</summary>
    public string? FocusedFrameKey { get; private set; }

    public void FocusFrame(string? key)
    {
        if (FocusedFrameKey != key)
        {
            FocusedFrameKey = key;
            Notify();
        }
    }

    /// <summary>The focused frame only while the grid showing it is actually open — the
    /// fourth column keys off this, so a stale focus (different set opened, frame moved,
    /// Sheet view up) hides the preview instead of showing an orphan, and coming back
    /// restores it.</summary>
    public string? VisibleFocusedFrame
    {
        get
        {
            if (FocusedFrameKey is not { } key || SelectedItem is not { } item ||
                ReferencesSelected || SheetViewOpen)
            {
                return null;
            }
            var frames = SpareSelected
                ? UnassignedFrames(item)
                : SelectedSet is { } set && item.FrameSets.Contains(set) ? set.TileKeys : null;
            return frames is not null && frames.Contains(key) ? key : null;
        }
    }

    public void CloseSheetView()
    {
        SheetViewOpen = false;
        Notify();
    }

    /// <summary>Open (or adopt) the redraw sheet for whatever the set column is showing —
    /// the selected set, or the spare frames. The title-bar segment's Sheet half.</summary>
    public void OpenSheetViewForSelection()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }
        if (SelectedSet is { } set && item.FrameSets.Contains(set))
        {
            OpenFrameSheet(item, set.Name, set.TileKeys, $"set:{item.Id}:{set.Id}");
        }
        else if (SpareSelected)
        {
            OpenFrameSheet(item, item.FrameSets.Count == 0 ? "" : "unassigned",
                UnassignedFrames(item), $"item:{item.Id}");
        }
        else
        {
            return;
        }
        SheetViewOpen = true;
        Notify();
    }

    /// <summary>Set-card cell size in the item column — the − / + there resize only this.</summary>
    public int SetCardPx { get; set; } = 84;

    /// <summary>Frame-grid cell size in the set column — its − / + resize only this.</summary>
    public int FrameGridPx { get; set; } = 84;

    /// <summary>Merge any items of the same kind sharing one (trimmed) non-empty name —
    /// catches duplicates created before rename-merge existed or by hand-edited files.</summary>
    private void ReconcileDuplicateItems()
    {
        foreach (var item in Project.Items)
        {
            item.Name = item.Name.Trim();
            item.Category = item.Category.Trim();
        }
        var duplicateGroups = Project.Items
            .Where(i => i.Name.Length > 0)
            .GroupBy(i => i.Name)
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var group in duplicateGroups)
        {
            MergeItems(group.ToList());
        }
        if (duplicateGroups.Count > 0)
        {
            SetStatus($"Merged {duplicateGroups.Count} duplicate item name(s) " +
                      $"({string.Join(", ", duplicateGroups.Select(g => $"'{g.Key}'"))}).");
        }
    }

    /// <summary>The game's grouping key that collects one actor's frames into a single item;
    /// null means the tile stands alone.</summary>
    private string? ActorFamilyFor(string key) =>
        Archive is null ? null : Game.Metadata?.ActorFamily(Edition, key);

    /// <summary>Everything the game suggests for a tile — its item family, category and set.
    /// Nothing at all before an archive is open, since ids mean nothing without one.</summary>
    private TileHints HintsFor(string key) =>
        Archive is null ? TileHints.None : Game.Metadata?.Hints(Edition, key) ?? TileHints.None;

    /// <summary>Grey placeholder for an empty item name: the engine's own name for the first
    /// frame (statinfo name, in-game label, or humanized constant family).</summary>
    public string ItemNamePlaceholder(TileItem item)
    {
        foreach (var key in item.TileKeys)
        {
            var canonical = GetCanonical(key);
            if (canonical?.EngineName is { } engineName)
            {
                return engineName;
            }
            if (canonical?.InGameLabel is { } label)
            {
                return label;
            }
            if (ActorFamilyFor(key) is { } family)
            {
                return family.Replace('_', ' ').ToLowerInvariant();
            }
            if (canonical?.Constant is { } constant)
            {
                return constant;
            }
        }
        return item.TileKeys.FirstOrDefault() ?? "item";
    }

    /// <summary>Grey placeholder for an empty frame label — and the frame's description in
    /// every generation prompt, which is why it matters far beyond cosmetics.
    ///
    /// The engine's humanized frame description comes first: "flute", "happy",
    /// "down · step 1/4" tell an image model what a cell depicts, where the constant it used
    /// to fall back to — "ch-abigail-beach #7" — tells it nothing. The extraction work
    /// (animation tables, portrait expressions, walk directions) all lands in FrameLabel, and
    /// this was the one seam it never crossed: extracted, then dropped on the floor one field
    /// short of the prompt.</summary>
    public string FrameLabelPlaceholder(string key)
    {
        var canonical = GetCanonical(key);
        return canonical?.FrameLabel is { Length: > 0 } frame ? frame
            : canonical?.Constant is { Length: > 0 } constant ? constant
            : key;
    }

    /// <summary>One compact line of the engine's own facts about a frame, for the places a
    /// person is looking at exactly one — the kind of thing it is, the game's label for it,
    /// and the slot's identity.</summary>
    public string? CanonicalHint(string key)
    {
        if (GetCanonical(key) is not { } canonical)
        {
            return null;
        }
        var parts = new List<string>();
        if (canonical.TypeLabel is { Length: > 0 } type)
        {
            parts.Add(type);
        }
        if (canonical.InGameLabel is { Length: > 0 } label)
        {
            parts.Add($"\u201c{label}\u201d");
        }
        if (canonical.Constant is { Length: > 0 } constant)
        {
            parts.Add(constant);
        }
        return parts.Count == 0 ? null : string.Join(" \u00b7 ", parts);
    }

    public IEnumerable<string> UsedCategories() =>
        Project.Items.Select(i => i.Category)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .OrderBy(c => c);

    /// <summary>Categories in use by items of one tile kind — the Walls/Sprites tabs filter
    /// their dropdown to these.</summary>


    public void InvalidateDerivedDarks()
    {
        _derivedDarks.Clear();
        foreach (var key in Project.Meta
                     .Where(kv => kv.Value.VariantId is not null)
                     .Select(kv => kv.Key))
        {
            InvalidateUrl(key, redraw: true);
        }
        Notify();
    }

    // ---- Display URL cache (async fill; components re-render on completion). ----

    public string? GetUrl(string key)
    {
        var cacheKey = ShowRedraw && (HasRedraw(key) || IsDerivable(key)) ? key + "|r" : key + "|o";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(key, cacheKey);
        return null;
    }

    /// <summary>Items-grid preview: the display image cropped to its significant bounds
    /// so small sprites fill the cell (same zoom-to-art as the approved-frames strip).</summary>
    public string? GetItemArtUrl(string key)
    {
        var cacheKey = ShowRedraw && (HasRedraw(key) || IsDerivable(key)) ? key + "|da" : key + "|oa";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(key, cacheKey);
        return null;
    }

    /// <summary>Original-art URL regardless of the show-redraws toggle — used as the ghost
    /// reference layer in the slice placement step.</summary>
    public string? GetOriginalUrl(string key)
    {
        var cacheKey = key + "|o";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(key, cacheKey);
        return null;
    }

    /// <summary>RAW redraw URL — exactly the art that ships in the approved-reference grid
    /// (light-form, ignoring the show-redraws toggle and dark-variant display logic).</summary>
    public string? GetRedrawUrl(string key)
    {
        var cacheKey = key + "|rr";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(key, cacheKey);
        return null;
    }

    /// <summary>Raw redraw cropped to its visible pixels — small art fills reference-strip
    /// thumbnails instead of floating in transparent space.</summary>
    public string? GetRedrawArtUrl(string key)
    {
        var cacheKey = key + "|ra";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(key, cacheKey);
        return null;
    }

    private RgbaImage RedrawArtCrop(string key) => ArtCrop(GetRedraw(key) ?? GetOriginal(key));

    /// <summary>Crop to significant bounds + a little pad so small art fills its square
    /// (the zoom-to-art treatment used by the approved-frames strip and the items grid).</summary>
    private static RgbaImage ArtCrop(RgbaImage art)
    {
        if (SpriteFootprint.SignificantBounds(art) is not { } bounds)
        {
            return art;
        }
        var pad = Math.Max(2, Math.Min(art.Width, art.Height) / 64);
        var x = Math.Max(0, bounds.X - pad);
        var y = Math.Max(0, bounds.Y - pad);
        return art.Crop(x, y,
            Math.Min(art.Width - x, bounds.W + 2 * pad),
            Math.Min(art.Height - y, bounds.H + 2 * pad));
    }

    private bool IsDerivable(string key) => VariantForm(key) is { DerivesFromBase: true };

    /// <summary>Ask for a tile's URL to be built. Misses queue and a single pump drains them
    /// — never one interop call per rendered cell. The old shape fired an unbounded
    /// fire-and-forget per miss: a terrain platter renders 1,975 cells, every one of them
    /// launched a concurrent encode marshalling raw pixels across interop, and the WASM
    /// thread drowned in its own completions. That is what "the browser crashes on import"
    /// actually was.</summary>
    private void QueueUrl(string key, string cacheKey)
    {
        if (!_urlPending.Add(cacheKey))
        {
            return;
        }
        _urlQueue.Enqueue((key, cacheKey));
        if (!_urlPumpRunning)
        {
            _urlPumpRunning = true;
            _ = PumpUrlsAsync();
        }
    }

    private async Task PumpUrlsAsync()
    {
        // Chunked: decode a stride of tiles, then build ALL their URLs in one interop call.
        // The old shape paid a marshal-and-hop per tile — several hundred per screenful —
        // and that per-call overhead, not the encoding, was most of the pump's time.
        const int Stride = 24;
        try
        {
            var chunk = new List<(string CacheKey, RgbaImage Image)>(Stride);
            while (true)
            {
                chunk.Clear();
                while (chunk.Count < Stride && _urlQueue.TryDequeue(out var entry))
                {
                    if (!_urlPending.Contains(entry.CacheKey))
                    {
                        continue; // cancelled by a cache reset while queued
                    }
                    try
                    {
                        chunk.Add((entry.CacheKey, ImageForUrl(entry.Key, entry.CacheKey)));
                    }
                    catch
                    {
                        // A tile that cannot decode caches empty rather than re-queueing
                        // forever; same contract as before.
                        _urlCache[entry.CacheKey] = "";
                        _urlOrder.Add(entry.CacheKey);
                        _urlPending.Remove(entry.CacheKey);
                    }
                }
                if (chunk.Count == 0)
                {
                    break;
                }
                await EvictUrlsIfFullAsync();
                string[] urls;
                try
                {
                    urls = await codec.ToObjectUrlsAsync(chunk.Select(c => c.Image).ToList());
                }
                catch
                {
                    urls = new string[chunk.Count];
                }
                for (var i = 0; i < chunk.Count; i++)
                {
                    _urlCache[chunk[i].CacheKey] = urls[i] ?? "";
                    _urlOrder.Add(chunk[i].CacheKey);
                    _urlPending.Remove(chunk[i].CacheKey);
                }
                // Progress lands in strides and the single thread yields between them, so a
                // big grid fills visibly while the app stays interactive.
                Notify();
                await Task.Delay(1);
            }
        }
        finally
        {
            _urlPumpRunning = false;
            Notify();
        }
    }

    private RgbaImage ImageForUrl(string key, string cacheKey) =>
        cacheKey.StartsWith("join|", StringComparison.Ordinal) ||
        cacheKey.StartsWith("joino|", StringComparison.Ordinal) ||
        cacheKey.StartsWith("joinr|", StringComparison.Ordinal) ? JoinImageFor(cacheKey)
        : cacheKey.EndsWith("|rr") ? GetRedraw(key) ?? GetOriginal(key)
        : cacheKey.EndsWith("|ra") ? RedrawArtCrop(key)
        : cacheKey.EndsWith("|da") ? ArtCrop(RedrawnDisplay(key))
        : cacheKey.EndsWith("|oa") ? ArtCrop(GetOriginal(key))
        : cacheKey.EndsWith("|r") ? RedrawnDisplay(key)
        : GetOriginal(key);

    /// <summary>Rebuild a joined image from its cache key: "join|v|k1,k2" is redrawn-form
    /// display art, "joino|…" the originals, "joinr|…" the raw approved redraws — always
    /// the members stitched exactly as the compose would. Each prefix is a pure function
    /// of the key: the pump must never read the live Preview toggle (see RedrawnDisplay).</summary>
    private RgbaImage JoinImageFor(string cacheKey)
    {
        var parts = cacheKey.Split('|');
        var memberKeys = parts[2].Split(',');
        return SheetComposer.StitchGrid(
            memberKeys.Select(k => parts[0] switch
            {
                "joino" => GetOriginal(k),
                "joinr" => GetRedraw(k) ?? GetOriginal(k),
                _ => RedrawnDisplay(k),
            }).ToList(),
            columns: int.Parse(parts[1][1..]));
    }

    /// <summary>Column count a join's cache key carries: every join is a grid — one row,
    /// one column, or many of each — so the key needs exactly one number.</summary>
    private static int JoinCols(IReadOnlyList<string> keys, bool vertical, int columns) =>
        columns > 1 ? columns : vertical ? 1 : Math.Max(1, keys.Count);

    /// <summary>The stitched ORIGINALS of a join — the alignment ghost for a joined
    /// placement, so the parts are positioned together against the true combined art.</summary>
    public string? GetJoinOriginalUrl(IReadOnlyList<string> keys, bool vertical, int columns = 0)
    {
        var cacheKey = $"joino|g{JoinCols(keys, vertical, columns)}|{string.Join(',', keys)}";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(keys[0], cacheKey);
        return null;
    }

    /// <summary>Display URL for a whole join — the members stitched into the one virtual
    /// sprite they form. Built by the same pump as every other tile URL. The Preview toggle
    /// picks the key HERE, at request time, the same way GetUrl flips |r/|o — one shared
    /// "join|…" key used to ignore the toggle and froze joins at whatever state pumped
    /// first. Off (or nothing redrawn yet) reuses the stitched-originals entry the
    /// placement ghost already caches.</summary>
    public string? GetJoinUrl(FrameJoin join)
    {
        if (!(ShowRedraw && join.Keys.Any(HasRedrawnArt)))
        {
            return GetJoinOriginalUrl(join.Keys, join.Vertical, join.Columns);
        }
        var cacheKey = $"join|g{join.Cols}|{string.Join(',', join.Keys)}";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(join.Keys[0], cacheKey);
        return null;
    }

    /// <summary>RAW-redraw join URL — the stitched approved art, ignoring the Preview
    /// toggle and display darkening; the join twin of <see cref="GetRedrawUrl"/> for the
    /// approved-frames strip.</summary>
    public string? GetJoinRedrawUrl(IReadOnlyList<string> keys, bool vertical, int columns = 0)
    {
        var cacheKey = $"joinr|g{JoinCols(keys, vertical, columns)}|{string.Join(',', keys)}";
        if (_urlCache.TryGetValue(cacheKey, out var url))
        {
            return url;
        }
        QueueUrl(keys[0], cacheKey);
        return null;
    }

    /// <summary>The join containing <paramref name="key"/> in the set (or any set of the
    /// item) whose frames include it — for showing a joined frame as its whole virtual
    /// sprite wherever one frame stands for the art.</summary>
    public FrameJoin? JoinFor(TileItem item, string key) =>
        item.FrameSets.SelectMany(set => set.Joins).FirstOrDefault(j => j.Keys.Contains(key));

    /// <summary>A frame's display URL, joined-aware: a member of a join shows the whole
    /// stitched sprite.</summary>
    public string? FrameDisplayUrl(TileItem item, string key) =>
        JoinFor(item, key) is { } join ? GetJoinUrl(join) : GetUrl(key);

    /// <summary>Evict the oldest half when the cache fills, revoking their blobs.
    ///
    /// The predecessor cleared the WHOLE cache past 1,600 entries — and a single terrain
    /// platter renders more cells than that, so every fill pushed the count over, wiped
    /// everything including what was on screen, and the next render re-missed it all:
    /// permanent thrash. Evicting oldest-first leaves the current screen's URLs alone, and
    /// anything evicted while still visible simply re-queues on its next render.</summary>
    private async Task EvictUrlsIfFullAsync()
    {
        const int cap = 6000;
        if (_urlCache.Count < cap)
        {
            return;
        }
        var evicted = new List<string>();
        var keep = new List<string>();
        foreach (var cacheKey in _urlOrder)
        {
            if (evicted.Count < cap / 2 && _urlCache.Remove(cacheKey, out var url))
            {
                if (url.Length > 0)
                {
                    evicted.Add(url);
                }
            }
            else if (_urlCache.ContainsKey(cacheKey))
            {
                keep.Add(cacheKey);
            }
        }
        _urlOrder.Clear();
        _urlOrder.AddRange(keep);
        await codec.RevokeUrlsAsync(evicted);
    }

    /// <summary>Drop every display URL and let the visible ones rebuild. Blobs are revoked in
    /// the background — they live browser-side, so forgetting the string alone would leak
    /// the pixels.</summary>
    private void ResetUrlCache()
    {
        var urls = _urlCache.Values.Where(url => url.Length > 0).ToList();
        _urlCache.Clear();
        _urlOrder.Clear();
        _urlPending.Clear();
        _urlQueue.Clear();
        if (urls.Count > 0)
        {
            _ = codec.RevokeUrlsAsync(urls);
        }
    }

    private void InvalidateUrl(string key, bool redraw)
    {
        // The blob behind an invalidated URL is browser-side memory; dropping only the string
        // would leak it a redraw at a time.
        var dropped = new List<string>();
        void Drop(string cacheKey)
        {
            if (_urlCache.Remove(cacheKey, out var url) && url.Length > 0)
            {
                dropped.Add(url);
            }
        }
        Drop(key + (redraw ? "|r" : "|o"));
        Drop(key + (redraw ? "|da" : "|oa"));
        if (redraw)
        {
            Drop(key + "|rr");
            Drop(key + "|ra");
        }
        // Stitched joins bake this key's art in under composite keys of their own; new art
        // must reach them too, or a joined frame keeps showing its pre-apply stitch. All
        // three variants can embed either form (display and raw fall back to the original),
        // so membership is the whole test.
        foreach (var joinKey in _urlCache.Keys
                     .Where(k => (k.StartsWith("join|", StringComparison.Ordinal) ||
                                  k.StartsWith("joino|", StringComparison.Ordinal) ||
                                  k.StartsWith("joinr|", StringComparison.Ordinal)) &&
                                 k.Split('|')[2].Split(',').Contains(key))
                     .ToList())
        {
            Drop(joinKey);
        }
        if (dropped.Count > 0)
        {
            _ = codec.RevokeUrlsAsync(dropped);
        }
    }

    // ---- Selection ----

    public void ToggleSelect(string key, bool additive)
    {
        if (!additive)
        {
            Selection.Clear();
            Selection.Add(key);
        }
        else if (!Selection.Remove(key))
        {
            Selection.Add(key);
        }
        Notify();
    }

    /// <summary>Add a contiguous range (shift-click) to the selection, preserving order and
    /// skipping keys that are already selected.</summary>
    public void SelectRange(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (!Selection.Contains(key))
            {
                Selection.Add(key);
            }
        }
        Notify();
    }

    // ---- Groups ----


    /// <summary>A variant whose art derives from its base is computed, never generated, so it
    /// never belongs on a sheet.</summary>
    public bool IsDerivedDark(string key) => VariantForm(key) is { DerivesFromBase: true };

    public void AddSelectionToActiveGroup()
    {
        if (ActiveGroup is null)
        {
            return;
        }
        var skipped = 0;
        foreach (var key in Selection.Where(k => !ActiveGroup.TileKeys.Contains(k)))
        {
            if (IsDerivedDark(key))
            {
                skipped++;
                continue;
            }
            ActiveGroup.TileKeys.Add(key);
        }
        if (skipped > 0)
        {
            SetStatus($"Added selection ({skipped} derived-dark frame(s) excluded, " +
                      "they're generated from their lights).");
            return;
        }
        Notify();
    }

    // ---- Export / import / generation ----

    /// <summary>Plan the layout in C# (pure math) and compose the bitmap browser-side —
    /// only the tiny 64px source tiles cross the interop boundary, and the canvas scales
    /// them natively, so the UI thread never stalls on pixel loops.</summary>
    public async Task<(byte[] Png, SheetManifest Manifest)> ComposeActiveGroupPngAsync()
    {
        var group = ActiveGroup ?? throw new InvalidOperationException("No active group.");
        var manifest = PlanGroup(group).Manifest;
        // Alternate darks enter the sheet LIGHTENED: the model redraws them as light
        // art beside their light siblings, and display/pack re-darkens the result —
        // it can't reliably paint dark variants directly (they come back as noise).
        RgbaImage Prepared(string key)
        {
            var original = GetOriginal(key);
            // A variant with its own art enters the sheet LIGHTENED: the model redraws it
            // as light art beside its base, and display/pack re-darken the result — it
            // cannot reliably paint dark forms directly (they come back as noise).
            return VariantForm(key) is { DerivesFromBase: false }
                ? DarkGenerator.Apply(original, Project.LightenParams)
                : original;
        }
        var tiles = SheetComposer.ComposeGroups(manifest.Cells).Select(run =>
        {
            var lead = run[0];
            var isSprite = Game.KindOf(lead.TileKey) == TileKind.Cutout;
            // Geometry, not flags: the lead band's cell count IS the run's column count (a
            // horizontal run is all one band, a vertical run a single column, a grid its
            // first row), and the union rect below covers every shape the same way.
            var cols = run.Count(c => c.Y == lead.Y);
            var art = run.Count == 1
                ? Prepared(lead.TileKey)
                // A joined run is ONE image: stitch the members and (for sprites) matte the
                // whole thing once. Matting each half separately put a band of magenta
                // through the middle of every joined bear.
                : SheetComposer.StitchGrid(run.Select(c => Prepared(c.TileKey)).ToList(), cols);
            if (isSprite)
            {
                // Show the model what we want back: sprite art inset with matte clearly
                // visible on all four sides (returns kept touching the cell edges and
                // getting cut off top/bottom). The placement step re-fits art to the
                // original bounds anyway, so the inset costs nothing on the round-trip.
                art = InsetIntoMatte(art);
            }
            return (lead.X, lead.Y,
                    run.Max(c => c.X + c.W) - lead.X,
                    run.Max(c => c.Y + c.H) - lead.Y,
                    art.Width, art.Height, art.Pixels, isSprite);
        });
        var png = await codec.ComposeSheetAsync(
            manifest.CanvasWidth, manifest.CanvasHeight, "#202020", tiles);
        group.LastExport = manifest;
        return (png, manifest);
    }

    /// <summary>Pad sprite art into a slightly larger transparent canvas (~8% margin per
    /// side) so the composed magenta cell shows matte around all four edges.</summary>
    /// <summary>The placement that exactly undoes <see cref="InsetIntoMatte"/> — same
    /// arithmetic, inverted. Scale is (W + 2·pad) / W of the cell; the offsets cancel the
    /// pad on the left and the vertical centring, so the sprite lands back at native size on
    /// its own footprint.</summary>
    private static SpritePlacement InverseInsetPlacement(RgbaImage original)
    {
        var pad = Math.Max(4, original.Width / 10);
        var width = original.Width + 2 * pad;
        var height = Math.Max(
            (int)Math.Round(width * (double)original.Height / original.Width),
            original.Height + 2);
        var scale = width / (double)original.Width;
        var pasteY = (height - original.Height) / 2;
        return new SpritePlacement(
            scale,
            -pad / (double)original.Width,
            -scale * pasteY / height,
            0);
    }

    private static RgbaImage InsetIntoMatte(RgbaImage art)
    {
        // The padded canvas keeps the art's aspect. Padding both axes by the same number of
        // pixels does not: a 16x32 sprite became 24x40, which is a different shape from its own
        // cell, so composing it aspect-true left bands of sheet background inside the cell —
        // and those bands are what the slicer's detection and the keyer's border flood then
        // read instead of matte.
        var pad = Math.Max(4, art.Width / 10);
        var width = art.Width + 2 * pad;
        var height = (int)Math.Round(width * (double)art.Height / art.Width);
        var canvas = new RgbaImage(width, Math.Max(height, art.Height + 2));
        canvas.Paste(art, pad, (canvas.Height - art.Height) / 2);
        return canvas;
    }

    /// <summary>Plan a group's sheet with its seamless runs — the platter renders straight
    /// from this so the preview always matches what gets composed.</summary>
    public PlannedLayout PlanGroup(TileGroup group) =>
        SheetComposer.PlanLayoutRuns(
            group.TileKeys, Game.UnitPixels * GeneratedFactorFor(group), group.GutterPx,
            JoinRunsOf(group), UnitsOf, Game.KindOf);

    /// <summary>The group's joins in the composer's shape.</summary>
    private static List<JoinRun> JoinRunsOf(TileGroup group) =>
        group.Joins.Select(j => new JoinRun(j.Keys, j.Vertical, j.Columns)).ToList();

    /// <summary>Predicted square cell-grid side and API size preset for a group, without
    /// composing — shown on the Generate button.</summary>
    public (int Side, int CanvasPx, string ApiSize) PredictLayout(TileGroup group)
    {
        var planned = PlanGroup(group);
        return (planned.Side, planned.Manifest.CanvasWidth,
            OutputSizeFor(planned.Manifest).ApiSize);
    }

    /// <summary>What the model will actually return for this sheet, and how to ask for it —
    /// precise dimensions where the model takes them, its nearest tier where it does not.</summary>
    public ModelOutputSize OutputSizeFor(SheetManifest manifest) =>
        ModelOutputSizes.Resolve(
            Project.Generation.ModelId, manifest.CanvasWidth, manifest.CanvasHeight);

    /// <summary>Drop joins that are no longer an ordered contiguous slice of the group's
    /// tile keys — reorders and removals dissolve the joins they break.</summary>
    public static void ValidateRuns(TileGroup group)
    {
        group.Joins.RemoveAll(join =>
        {
            if (join.Keys.Count < 2)
            {
                return true;
            }
            var start = group.TileKeys.IndexOf(join.Keys[0]);
            if (start < 0 || start + join.Keys.Count > group.TileKeys.Count)
            {
                return true;
            }
            for (var i = 0; i < join.Keys.Count; i++)
            {
                if (group.TileKeys[start + i] != join.Keys[i])
                {
                    return true;
                }
            }
            return false;
        });
    }

    /// <summary>The join whose members include <paramref name="key"/>, if any.</summary>
    public static FrameJoin? JoinContaining(TileGroup group, string key) =>
        group.Joins.FirstOrDefault(join => join.Keys.Contains(key));

    /// <summary>The run containing <paramref name="key"/>, if any.</summary>
    public static List<string>? RunContaining(TileGroup group, string key) =>
        JoinContaining(group, key)?.Keys;

    /// <summary>Smallest Gemini size preset that keeps the requested per-tile resolution.</summary>


    /// <summary>The payoff for the item/frame metadata: the CELLS section — one line per
    /// VISUAL cell, in reading order. A joined run is one cell here, exactly as the composed
    /// sheet shows it: the join is deliberately invisible to the model, which only ever sees
    /// N pictures and N descriptions. No grid coordinates and no unit sizes — nothing to
    /// miscount; the layout obligation lives in SHEET RULES.</summary>
    public string BuildSheetMapPrompt(SheetManifest manifest)
    {
        var itemByKey = new Dictionary<string, TileItem>();
        foreach (var item in Project.Items)
        {
            foreach (var key in item.TileKeys)
            {
                itemByKey[key] = item;
            }
        }
        var units = SheetComposer.ComposeGroups(manifest.Cells)
            .OrderBy(run => run[0].Y).ThenBy(run => run[0].X)
            .ToList();
        var unitNumberOf = new Dictionary<string, int>();
        for (var i = 0; i < units.Count; i++)
        {
            foreach (var cell in units[i])
            {
                unitNumberOf[cell.TileKey] = i + 1;
            }
        }
        var multiItem = units
            .Select(unit => itemByKey.GetValueOrDefault(unit[0].TileKey))
            .Where(item => item is not null)
            .Distinct().Count() > 1;

        var sb = new System.Text.StringBuilder();
        sb.Append("\n\nCELLS (reading order: left\u2192right, then top\u2192bottom; one line per bright cell; unlisted areas are empty)\n");
        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            sb.Append($"{i + 1}. ");
            // Names prefix the lines only when the sheet genuinely mixes items.
            if (multiItem && itemByKey.GetValueOrDefault(unit[0].TileKey) is { } cellItem)
            {
                sb.Append($"{GenerationItemName(cellItem)}: ");
            }
            sb.Append(UnitLabel(unit));
            // A variant with its own art is composed LIGHTENED beside its base; this note
            // keeps the model matching the base instead of inventing a lighting.
            if (VariantForm(unit[0].TileKey) is { DerivesFromBase: false })
            {
                var referenceKey = VariantBase(unit[0].TileKey);
                if (referenceKey is not null &&
                    unitNumberOf.TryGetValue(referenceKey, out var referenceUnit))
                {
                    sb.Append($" (variant of cell {referenceUnit}: match its lighting exactly, keeping only this cell's own variation)");
                }
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>A visual cell's one-line description: the first member carrying an explicit
    /// alias or label wins, so a join named on either half reads right; the lead member's
    /// engine placeholder is the fallback.</summary>
    private string UnitLabel(IReadOnlyList<SheetCell> unit)
    {
        foreach (var cell in unit)
        {
            var meta = Project.Meta.GetValueOrDefault(cell.TileKey);
            if (meta?.GenerationAlias is { Length: > 0 } alias)
            {
                return alias;
            }
            if (meta?.Label is { Length: > 0 } label)
            {
                return label;
            }
        }
        return FrameLabelPlaceholder(unit[0].TileKey);
    }

    public async Task ExportActiveGroupAsync(bool toClipboard, bool download)
    {
        try
        {
            Busy = true;
            SetStatus("Composing sheet…");
            var (png, manifest) = await ComposeActiveGroupPngAsync();
            if (toClipboard)
            {
                await codec.CopyPngToClipboardAsync(png);
            }
            if (download)
            {
                await codec.DownloadAsync($"{SafeName(ActiveGroup!.Name)}-sheet.png", png, "image/png");
            }
            SetStatus($"Sheet exported ({manifest.CanvasWidth}x{manifest.CanvasHeight}). " +
                      "Manifest stored for import.");
        }
        catch (Exception ex)
        {
            SetStatus($"Export failed: {ex.Message}");
        }
        finally
        {
            Busy = false;
            Notify();
        }
    }

    public async Task CreateImportJobAsync(byte[] rawPng)
    {
        if (RefuseWhileClosing("The import"))
        {
            return;
        }
        var epoch = _sessionEpoch;
        var group = ActiveGroup;
        if (group?.LastExport is null)
        {
            SetStatus("Import ignored: active group has no exported manifest yet.");
            return;
        }
        var archived = await ArchiveRawSheetAsync("import", rawPng, group.Name);
        // Closed while archiving: the archive write (if any) already landed in the old
        // folder and stays there, but the job belongs to no live session, so it is not built.
        if (SessionEnded(epoch))
        {
            return;
        }
        var job = new GenerationJob
        {
            Kind = "import",
            Group = group,
            Manifest = group.LastExport,
            State = JobState.Ready,
            SheetFile = archived,
            Number = NextJobNumber(group),
        };
        await AttachSheetPngAsync(job, rawPng);
        if (SessionEnded(epoch))
        {
            return; // never publish into the reset (or a later) session's Jobs
        }
        Jobs.Insert(0, job);
        // No tab yet — the import's toast/jobs entry opens it on click.
        SetStatus($"Received {job.SheetWidth}x{job.SheetHeight} sheet for '{group.Name}'. " +
                  "Slice it, or mark regions and request a revision.");
    }

    /// <summary>Every raw sheet that enters the app (API generation, revision, paste, file)
    /// is archived verbatim under generations/, independent of slicing. Best-effort: null
    /// when there is no writable workspace or the write fails.</summary>
    private Task<string?> ArchiveRawSheetAsync(string kind, byte[] png, string? groupName = null) =>
        ArchiveSheetAsync(kind, png, groupName, uniqueSuffix: null, label: "raw sheet");

    /// <summary>Write one sheet to generations/{stamp}-{group}[-{uniqueSuffix}]-{kind}.png.
    /// The stamp has one-second resolution, so a caller that must never overwrite an earlier
    /// file passes a unique suffix; the kind always stays last. Returns the path, or null
    /// (never throws) when no workspace is open, writes are blocked or the write fails — the
    /// failure is reported in the status line under <paramref name="label"/>.</summary>
    private async Task<string?> ArchiveSheetAsync(
        string kind, byte[] png, string? groupName, string? uniqueSuffix, string label)
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            return null;
        }
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var safeGroup = SafeName(groupName ?? ActiveGroup?.Name ?? "sheet");
            var unique = uniqueSuffix is { Length: > 0 } ? $"-{SafeName(uniqueSuffix)}" : "";
            var path = $"generations/{stamp}-{safeGroup}{unique}-{kind}.png";
            await workspace.WriteAsync(path, png);
            return path;
        }
        catch (Exception ex)
        {
            SetStatus($"⚠ Could not archive {label}: {FirstLine(ex.Message)}");
            return null;
        }
    }

    /// <summary>Step 1 of accepting a sheet: slice and key every cell (chunked with yields —
    /// heavy C# on the single WASM thread), then enter the placement step where each keyed
    /// sprite can be scaled/moved over a ghost of its original before baking. Sprites start
    /// at what auto-normalize would do; wall-only sheets skip straight to apply.</summary>
    public async Task PrepareSliceAsync(GenerationJob job)
    {
        // Every way this can decline or fail says so: Next once did nothing visible when it
        // refused, reported progress through a status the banner hides, or threw mid-slice.
        if (job.SliceProgress is not null)
        {
            return; // already slicing — the button says so
        }
        if (job.State != JobState.Ready)
        {
            SetStatus($"⚠ Next needs a sheet in review; this job is {job.State}.");
            return;
        }
        if (job.RawPng is null)
        {
            SetStatus("⚠ This sheet's pixels are not loaded. Close the tab and reopen it from " +
                      "the jobs list to reload it from disk, then press Next again.");
            return;
        }
        job.SliceProgress = "Slicing…";
        Notify();
        try
        {
            await PrepareSliceCoreAsync(job);
        }
        catch (Exception ex)
        {
            job.Sheet = null; // release the decoded sheet; the job stays in review
            Console.Error.WriteLine($"Slice failed for job {job.Id}: {ex}");
            SetStatus($"⚠ Slicing failed: {FirstLine(ex.Message)}" +
                      (ex is OutOfMemoryException
                          ? " — the browser ran out of memory. Apply or close the other open " +
                            "Adjust & Apply job, then press Next again."
                          : ""));
        }
        finally
        {
            job.SliceProgress = null;
            Notify();
        }
    }

    private async Task PrepareSliceCoreAsync(GenerationJob job)
    {
        var sheet = await EnsureJobSheetAsync(job);
        var background = SheetSlicer.EstimateBackground(sheet);
        var composeGroups = SheetComposer.ComposeGroups(job.Manifest.Cells);
        var placements = new List<SlicePlacement>(composeGroups.Count);
        foreach (var run in composeGroups)
        {
            job.SliceProgress = $"Slicing {placements.Count + 1}/{composeGroups.Count}…";
            Notify();
            await Task.Delay(1);
            var lead = run[0];
            // A joined run stays ONE virtual sprite through alignment — its parts must be
            // positioned together — and only splits back into members at apply time. It is
            // sliced as one box spanning the run, against the stitched originals.
            var joined = run.Count > 1;
            // Same geometry read as the compose: lead-band count = columns, union = box.
            var runCols = run.Count(c => c.Y == lead.Y);
            var cell = joined
                ? lead with
                {
                    W = run.Max(c => c.X + c.W) - lead.X,
                    H = run.Max(c => c.Y + c.H) - lead.Y,
                    Seamless = false,
                    SeamlessVertical = false,
                }
                : lead;
            // Back at the tile's own resolution times the factor the user asked for. That is
            // not always what the sheet was generated at — a grid too big for the model's
            // ceiling composes lower — so this is where the slicer's resampling earns its keep,
            // and where the two agree it is a straight 1:1 round trip.
            var original = joined
                ? SheetComposer.StitchGrid(
                    run.Select(c => GetOriginal(c.TileKey)).ToList(), runCols)
                : GetOriginal(lead.TileKey);
            var result = SheetSlicer.SliceCell(
                sheet, background, job.Manifest, cell,
                original.Width * UpscaleFactor, original.Height * UpscaleFactor);
            var isSprite = Game.KindOf(result.TileKey) == TileKind.Cutout;
            var keyMode = "-";
            if (isSprite)
            {
                // Redrawn sprites come back with an opaque background fill; restore the
                // cutout, then start from the auto footprint fit — everything stays
                // hand-tunable in the placement step.
                keyMode = AlphaKeyer.KeyAuto(result.Image);
            }
            placements.Add(await BuildPlacementAsync(
                result.TileKey, result.Image, isSprite, keyMode,
                result.UsedFallback, result.WrapError,
                originalOverride: joined ? original : null,
                joinKeys: joined ? run.Select(c => c.TileKey).ToList() : null,
                joinVertical: joined && runCols == 1,
                joinColumns: joined ? runCols : 0));
        }
        job.Sheet = null;
        job.Placements = placements;
        job.State = JobState.Placing;
        var spriteCount = placements.Count(p => p.IsSprite);
        SetStatus(spriteCount > 0
            ? $"Position {spriteCount} sprites over their ghost originals, untick any tiles " +
              "to keep as-is, then Apply."
            : $"Review {placements.Count} wall tiles, untick any to keep as-is, then Apply.");
        Notify();
        _ = PersistPlacementArtAsync(job);
    }

    /// <summary>A placement from an already-keyed frame — the shared tail of the automatic
    /// and manual slicers: auto footprint fit (with the inverse-inset default when content
    /// matching declines on a full-cell sprite), significant-bounds anchor, preview.</summary>
    private async Task<SlicePlacement> BuildPlacementAsync(
        string tileKey, RgbaImage keyed, bool isSprite, string keyMode,
        bool usedFallback, double wrapError,
        RgbaImage? originalOverride = null, List<string>? joinKeys = null,
        bool joinVertical = false, int joinColumns = 0)
    {
        var auto = SpritePlacement.Identity;
        double anchorX = 0.5, anchorY = 0.5;
        (double X, double Y, double W, double H) boundsRect = (0, 0, 1, 1);
        if (isSprite)
        {
            var original = originalOverride ?? GetOriginal(tileKey);
            auto = SpriteFootprint.ComputePlacement(keyed, original);
            if (auto == SpritePlacement.Identity)
            {
                // Content matching declines when the original fills its cell — there is no
                // loose footprint to aim at — but the sheet WAS composed with the art inset
                // into matte, so identity leaves every full-cell sprite at the inset size
                // (a 16px-wide frame at two thirds). The inset is deterministic, so its
                // exact inverse is the right default instead.
                auto = InverseInsetPlacement(original);
            }
            if (SpriteFootprint.SignificantBounds(keyed) is { } bounds)
            {
                anchorX = (bounds.X + bounds.W / 2.0) / keyed.Width;
                anchorY = (bounds.Y + bounds.H / 2.0) / keyed.Height;
                boundsRect = (
                    bounds.X / (double)keyed.Width,
                    bounds.Y / (double)keyed.Height,
                    bounds.W / (double)keyed.Width,
                    bounds.H / (double)keyed.Height);
            }
        }
        var placement = new SlicePlacement
        {
            TileKey = tileKey,
            Keyed = keyed,
            IsSprite = isSprite,
            KeyMode = keyMode,
            UsedFallback = usedFallback,
            WrapError = wrapError,
            JoinKeys = joinKeys,
            JoinVertical = joinVertical,
            JoinColumns = joinColumns,
            Auto = auto,
            Scale = auto.Scale,
            OffsetX = auto.OffsetX,
            OffsetY = auto.OffsetY,
            AnchorX = anchorX,
            AnchorY = anchorY,
            BoundsX = boundsRect.X,
            BoundsY = boundsRect.Y,
            BoundsW = boundsRect.W,
            BoundsH = boundsRect.H,
        };
        placement.PreviewUrl = await codec.ToDataUrlAsync(keyed);
        return placement;
    }

    // ---- Manual slice mode ----
    // For the sheets the automatic slicer cannot read: the user places the cut lines, names
    // the background colors to key (magenta, plus e.g. a grey box the model drew around it),
    // and says which grid cell is which frame. The output is ordinary placements — from the
    // Adjust & Apply step onward nothing knows the cuts were hand-made.

    /// <summary>Open manual mode on a Ready sheet, seeded from the manifest: a line at every
    /// planned cell edge and the row-major cell→frame mapping those lines imply. The seeds
    /// are where the cells SHOULD be — dragging them to where the edges actually are is the
    /// entire point of the mode.</summary>
    public async Task StartManualSliceAsync(GenerationJob job)
    {
        if (job.RawPng is null || job.State != JobState.Ready)
        {
            return;
        }
        await EnsureJobSheetAsync(job);   // pixels stay resident for the eyedropper
        var manual = new ManualSliceSession();
        var canvasW = (double)job.Manifest.CanvasWidth;
        var canvasH = (double)job.Manifest.CanvasHeight;
        manual.Xs = job.Manifest.Cells
            .SelectMany(c => new[] { c.X / canvasW, (c.X + c.W) / canvasW })
            .Distinct().OrderBy(v => v).ToList();
        manual.Ys = job.Manifest.Cells
            .SelectMany(c => new[] { c.Y / canvasH, (c.Y + c.H) / canvasH })
            .Distinct().OrderBy(v => v).ToList();
        SeedManualMapping(job, manual);
        job.Manual = manual;
        Notify();
    }

    /// <summary>Default mapping: a grid cell gets the manifest cell whose center it
    /// contains. Gutter slivers between art columns match nothing and stay unmapped, which
    /// is what keeps a plain line grid honest about gutters.</summary>
    private static void SeedManualMapping(GenerationJob job, ManualSliceSession manual)
    {
        manual.Mapping.Clear();
        var canvasW = (double)job.Manifest.CanvasWidth;
        var canvasH = (double)job.Manifest.CanvasHeight;
        var columns = manual.Xs.Count - 1;
        for (var row = 0; row < manual.Ys.Count - 1; row++)
        {
            for (var col = 0; col < columns; col++)
            {
                var cx = (manual.Xs[col] + manual.Xs[col + 1]) / 2 * canvasW;
                var cy = (manual.Ys[row] + manual.Ys[row + 1]) / 2 * canvasH;
                var hit = job.Manifest.Cells.FirstOrDefault(c =>
                    cx >= c.X && cx < c.X + c.W && cy >= c.Y && cy < c.Y + c.H);
                if (hit is not null)
                {
                    manual.Mapping[row * columns + col] = hit.TileKey;
                }
            }
        }
    }

    public void CancelManualSlice(GenerationJob job)
    {
        job.Manual = null;
        job.Sheet = null;
        Notify();
    }

    /// <summary>Add a cut line in the middle of the widest gap — the likeliest place a
    /// missing boundary lives — and renumber the mapping around it.</summary>
    public void ManualAddLine(GenerationJob job, bool vertical)
    {
        if (job.Manual is not { } manual)
        {
            return;
        }
        var lines = vertical ? manual.Xs : manual.Ys;
        var at = 0.5;
        if (lines.Count >= 2)
        {
            var gap = 0.0;
            for (var i = 1; i < lines.Count; i++)
            {
                if (lines[i] - lines[i - 1] > gap)
                {
                    gap = lines[i] - lines[i - 1];
                    at = (lines[i] + lines[i - 1]) / 2;
                }
            }
        }
        lines.Add(at);
        lines.Sort();
        SeedManualMapping(job, manual);
        Notify();
    }

    public void ManualRemoveLine(GenerationJob job, bool vertical, int index)
    {
        if (job.Manual is not { } manual)
        {
            return;
        }
        var lines = vertical ? manual.Xs : manual.Ys;
        if (index >= 0 && index < lines.Count && lines.Count > 2)
        {
            lines.RemoveAt(index);
            SeedManualMapping(job, manual);
            Notify();
        }
    }

    /// <summary>Move a line, clamped a sliver short of its neighbours so cells can never
    /// invert. The mapping keys by grid position, so a drag does not disturb it.</summary>
    public void ManualDragLine(GenerationJob job, bool vertical, int index, double fraction)
    {
        if (job.Manual is not { } manual)
        {
            return;
        }
        var lines = vertical ? manual.Xs : manual.Ys;
        if (index < 0 || index >= lines.Count)
        {
            return;
        }
        var low = index > 0 ? lines[index - 1] + 0.002 : 0;
        var high = index < lines.Count - 1 ? lines[index + 1] - 0.002 : 1;
        lines[index] = Math.Clamp(fraction, low, high);
        Notify();
    }

    /// <summary>Eyedrop: sample the sheet pixel under the click into the key-color list.</summary>
    public async Task ManualSampleAsync(GenerationJob job, double fx, double fy)
    {
        if (job.Manual is not { } manual)
        {
            return;
        }
        var sheet = await EnsureJobSheetAsync(job);
        var x = Math.Clamp((int)(fx * sheet.Width), 0, sheet.Width - 1);
        var y = Math.Clamp((int)(fy * sheet.Height), 0, sheet.Height - 1);
        var o = sheet.Offset(x, y);
        var hex = $"#{sheet.Pixels[o]:X2}{sheet.Pixels[o + 1]:X2}{sheet.Pixels[o + 2]:X2}";
        if (!manual.KeyColors.Contains(hex))
        {
            manual.KeyColors.Add(hex);
        }
        manual.Sampling = false;
        Notify();
    }

    /// <summary>Any keyed colour can go, the seeded magenta included — zero colours is a
    /// valid session and means the cut frames keep their pixels untouched (a sheet with no
    /// matte to key). The eyedropper re-adds any colour, magenta included, by sampling it.</summary>
    public void ManualRemoveColor(GenerationJob job, string hex)
    {
        if (job.Manual is { } manual && manual.KeyColors.Remove(hex))
        {
            Notify();
        }
    }

    /// <summary>Cut along the user's lines, key the named colors, and hand the frames to
    /// the ordinary Adjust &amp; Apply step.</summary>
    public async Task ManualSliceAsync(GenerationJob job)
    {
        if (job.Manual is not { } manual || job.RawPng is null)
        {
            return;
        }
        var mapped = manual.Mapping.Where(kv => kv.Value.Length > 0).ToList();
        if (mapped.Count == 0)
        {
            SetStatus("⚠ Map at least one cell to a frame first.");
            return;
        }
        SetStatus("Slicing along your lines…");
        Notify();
        var sheet = await EnsureJobSheetAsync(job);
        var colors = manual.KeyColors.Select(hex => (
            R: Convert.ToByte(hex.Substring(1, 2), 16),
            G: Convert.ToByte(hex.Substring(3, 2), 16),
            B: Convert.ToByte(hex.Substring(5, 2), 16))).ToList();
        var columns = manual.Xs.Count - 1;
        var placements = new List<SlicePlacement>(mapped.Count);
        foreach (var (cellIndex, tileKey) in mapped.OrderBy(kv => kv.Key))
        {
            SetStatus($"Slicing… {placements.Count + 1}/{mapped.Count}");
            await Task.Delay(1);
            var col = cellIndex % columns;
            var row = cellIndex / columns;
            var x0 = (int)Math.Round(manual.Xs[col] * sheet.Width);
            var x1 = (int)Math.Round(manual.Xs[col + 1] * sheet.Width);
            var y0 = (int)Math.Round(manual.Ys[row] * sheet.Height);
            var y1 = (int)Math.Round(manual.Ys[row + 1] * sheet.Height);
            if (x1 - x0 < 2 || y1 - y0 < 2)
            {
                continue;
            }
            var crop = sheet.Crop(x0, y0, x1 - x0, y1 - y0);
            var isSprite = Game.KindOf(tileKey) == TileKind.Cutout;
            var native = GetOriginal(tileKey);
            var tile = SheetSlicer.FitToTarget(
                crop, Game.KindOf(tileKey),
                native.Width * UpscaleFactor, native.Height * UpscaleFactor);
            var keyMode = "-";
            if (isSprite)
            {
                keyMode = AlphaKeyer.KeyManual(tile, colors, manual.Tolerance);
            }
            placements.Add(await BuildPlacementAsync(
                tileKey, tile, isSprite, keyMode, usedFallback: false,
                SheetSlicer.WrapError(tile)));
        }
        // The session stays on the job: the workbench's Back drops straight back into this
        // editor with lines, colours, mapping and reach intact — that is the whole
        // iterate-on-the-fray loop. It only clears on the editor's own Back.
        job.Sheet = null;
        job.Placements = placements;
        job.State = JobState.Placing;
        SetStatus($"Position {placements.Count} hand-cut frames, then Apply.");
        Notify();
        _ = PersistPlacementArtAsync(job);
    }

    /// <summary>Step 2: bake each cell's (possibly hand-tuned) placement, apply the tiles,
    /// and record the result as a new group revision (persisted per-tile, switchable).</summary>
    public async Task ApplySliceAsync(GenerationJob job)
    {
        if (RefuseWhileClosing("Apply"))
        {
            return;
        }
        if (job.Placements is null ||
            job.State is not (JobState.Placing or JobState.Ready))
        {
            return;
        }
        if (!Jobs.Contains(job))
        {
            Fail("This job is no longer in the jobs list (its workspace was closed), so it " +
                 "cannot be applied.");
            return;
        }
        var epoch = _sessionEpoch;
        // Called after every await below. A close stops the apply where it is: tiles already
        // versioned stay versioned in the closing project, a redraw/revision write already
        // issued is not undone, and nothing further is written or recorded.
        bool Stopped()
        {
            if (!SessionEnded(epoch))
            {
                return false;
            }
            Fail("Apply stopped part way: the workspace closed. Tiles written before the close " +
                 "may have redraw files without a matching revision record.");
            return true;
        }
        // Partial slice: unticked tiles keep whatever redraw they already have.
        var placements = job.Placements.Where(p => p.Included).ToList();
        var skipped = job.Placements.Count - placements.Count;
        if (placements.Count == 0)
        {
            SetStatus("Nothing selected to apply, tick at least one sprite (or go Back).");
            Notify();
            return;
        }
        var revisionId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var revisionDir = $"revisions/{SafeName(job.Group.Name)}/{revisionId}";
        var persistRevision = workspace.IsOpen && !workspace.WritesBlocked;
        var baselines = new List<(string Key, double Fraction)>();
        var done = 0;
        string? persistWarning = null;
        foreach (var placement in placements)
        {
            SetStatus($"Applying… {++done}/{placements.Count}");
            Notify();
            await Task.Delay(1);
            if (Stopped())
            {
                return;
            }
            var image = placement.IsSprite
                ? SpriteFootprint.ApplyPlacement(
                    TrimEdges(placement.Keyed, placement.TrimPx), placement.Current)
                : placement.Keyed;
            // A joined placement was aligned as one virtual sprite; NOW it splits back into
            // its member tiles, each cropped at its own native footprint within the stitch.
            foreach (var (tileKey, tileImage) in SplitJoinedBake(placement, image))
            {
                if (placement.IsSprite &&
                    AlphaKeyer.BaselineFraction(tileImage) is { } fraction)
                {
                    baselines.Add((tileKey, fraction));
                }
                // Encode once and reuse the bytes for both the live redraw and the revision
                // copy (SetRedraw's own persistence would encode the same image again).
                SetRedraw(tileKey, tileImage, persist: false);
                if (workspace.IsOpen)
                {
                    try
                    {
                        var png = await codec.EncodePngAsync(tileImage);
                        if (Stopped())
                        {
                            return;
                        }
                        await workspace.WriteAsync($"redraws/{FileNameFor(tileKey)}", png);
                        if (persistRevision && !SessionEnded(epoch))
                        {
                            await workspace.WriteAsync($"{revisionDir}/{FileNameFor(tileKey)}", png);
                        }
                    }
                    catch (Exception ex)
                    {
                        persistWarning = FirstLine(ex.Message);
                    }
                }
                if (Stopped())
                {
                    return; // before any Project / Meta change for this tile
                }
                var tileVersions = Project.TileVersions.TryGetValue(tileKey, out var list)
                    ? list
                    : Project.TileVersions[tileKey] = [];
                tileVersions.Add(new TileVersionInfo
                {
                    Id = revisionId,
                    Kind = job.Kind,
                    GroupName = job.Group.Name,
                    Created = DateTime.Now,
                    File = $"{revisionDir}/{FileNameFor(tileKey)}",
                    Scale = placement.Scale,
                    OffsetX = placement.OffsetX,
                    OffsetY = placement.OffsetY,
                    Rotation = placement.Rotation,
                });
                GetMeta(tileKey).ActiveVersionId = revisionId;
            }
        }
        if (persistWarning is not null)
        {
            SetStatus($"⚠ Tile persist failed: {persistWarning}");
        }
        job.Group.Revisions.Add(new GroupRevisionInfo
        {
            Id = revisionId,
            Kind = job.Kind,
            Created = DateTime.Now,
            TileKeys = placements.SelectMany(p => p.JoinKeys ?? [p.TileKey]).ToList(),
        });
        job.Group.ActiveRevisionId = revisionId;
        job.State = JobState.Done;
        job.Sheet = null;
        job.RawPng = null;
        job.PreviewUrl = null;
        // The SESSION is over but the sliced frames are not: the keyed PNGs stay under
        // jobs/<id>/ and the transforms snapshot here, so re-opening this job from the
        // rail rebuilds Adjust & Apply for small corrections at any later time. Only the
        // decoded pixels leave memory.
        job.PendingPlacements = PlacementRecordsOf(job);
        job.Placements = null;
        OpenTabs.Remove(job); // finished — its tab closes itself
        if (ActiveJob == job)
        {
            ActiveJob = null;
        }
        var tuned = placements.Count(p => p.Edited);
        var fallbacks = placements.Count(p => p.UsedFallback);
        var keyModes = placements.Where(p => p.IsSprite).Select(p => p.KeyMode).Distinct().ToList();
        var worstWrap = placements.OrderByDescending(p => p.WrapError).First();
        var message = $"Sliced {placements.Count} tiles at {UpscaleFactor}× into revision {revisionId}" +
                      (tuned > 0 ? $" ({tuned} hand-placed)" : "") +
                      (skipped > 0 ? $" ({skipped} skipped)" : "") +
                      (fallbacks > 0 ? $" ({fallbacks} proportional fallbacks)" : "") +
                      (keyModes.Count > 0 ? $"; keyed via {string.Join("+", keyModes)}" : "");
        if (baselines.Count > 1)
        {
            var spread = baselines.Max(b => b.Fraction) - baselines.Min(b => b.Fraction);
            message += $"; sprite baselines {baselines.Min(b => b.Fraction):F3}–" +
                       $"{baselines.Max(b => b.Fraction):F3} (spread {spread * 100:F1}%" +
                       (spread > 0.03 ? " ⚠ ground-line drift" : "") + ")";
        }
        else if (baselines.Count == 0)
        {
            message += $"; worst wrap seam: {worstWrap.TileKey} ({worstWrap.WrapError:F1})";
        }
        SetStatus(message + ".");
    }

    /// <summary>Abandon the placement step: back to the sheet review (the sheet is still
    /// re-decodable from RawPng, so nothing is lost).</summary>
    public void CancelSlicePlacement(GenerationJob job)
    {
        if (job.State != JobState.Placing)
        {
            return;
        }
        job.Placements = null;
        job.State = JobState.Ready;
        SetStatus("Placement cancelled, sheet back in review.");
        Notify();
    }

    /// <summary>Re-activate a previously accepted revision: its tiles are loaded from the
    /// workspace and become the group's applied redraws.</summary>
    public async Task SwitchRevisionAsync(TileGroup group, string revisionId)
    {
        var info = group.Revisions.FirstOrDefault(r => r.Id == revisionId);
        if (info is null || !workspace.IsOpen)
        {
            SetStatus("Revision unavailable (needs the workspace).");
            return;
        }
        var dir = $"revisions/{SafeName(group.Name)}/{revisionId}";
        var loaded = 0;
        foreach (var key in info.TileKeys)
        {
            var png = await workspace.ReadAsync($"{dir}/{FileNameFor(key)}");
            if (png is null)
            {
                continue;
            }
            SetRedraw(key, await codec.DecodePngAsync(png));
            GetMeta(key).ActiveVersionId = revisionId;
            loaded++;
        }
        group.ActiveRevisionId = revisionId;
        SetStatus($"Switched '{group.Name}' to revision {revisionId} ({loaded} tiles).");
    }

    /// <summary>A fresh <c>style-refs/</c> path. The timestamp keeps the folder readable in a
    /// file browser; the GUID makes two picks in the same millisecond (a multi-file pick does
    /// exactly that) two files, rather than the second overwriting the first.</summary>
    private static string NewStyleRefFile() =>
        $"style-refs/{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.png";

    /// <summary>True when <paramref name="reference"/> is this very object in
    /// <paramref name="project"/>'s list — identity, not an equal-looking entry.</summary>
    private static bool ListsStyleRef(Project project, StyleRefInfo reference) =>
        project.Generation.StyleRefs.Any(r => ReferenceEquals(r, reference));

    /// <summary>Add a style reference: persisted to the workspace under style-refs/ and
    /// appended to the ordered attachment list.
    ///
    /// The session and Project are captured before the write. If the session ends while the
    /// write is in flight (a close, or a close and another open), the file stays in the folder
    /// it was issued to — a write already issued is not undone — and nothing is appended,
    /// cached or reported into whatever is open by then.</summary>
    public async Task AddStyleRefAsync(byte[] png)
    {
        if (RefuseWhileClosing("Adding a style reference"))
        {
            return;
        }
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            SetStatus("Adding a style reference needs a writable workspace.");
            return;
        }
        var epoch = _sessionEpoch;
        var project = Project;
        var file = NewStyleRefFile();
        await workspace.WriteAsync(file, png);
        if (SessionEnded(epoch))
        {
            return; // the session that asked for it is gone; the file stays where it landed
        }
        if (!ReferenceEquals(project, Project))
        {
            Fail("The style reference was not added: the project was reloaded while its image " +
                 $"was being written. The file stays in the workspace as '{file}'.");
            return;
        }
        project.Generation.StyleRefs.Add(new StyleRefInfo { File = file });
        _styleRefUrls[file] = "data:image/png;base64," + Convert.ToBase64String(png);
        SetStatus("Style reference added.");
        Notify();
    }

    /// <summary>Replace a style reference's image with new bytes, keeping its context and
    /// position in the attachment order.
    ///
    /// Refused, with no write, for a reference that is not in the current project's list (one
    /// held over from a closed session, or already removed). Ownership is captured before the
    /// write and re-checked after it under the same rules as <see cref="AddStyleRefAsync"/>:
    /// the new file stays wherever it was written, but nothing is published once the session
    /// has ended or the reference has left the list.</summary>
    public async Task SwapStyleRefAsync(StyleRefInfo reference, byte[] png)
    {
        if (RefuseWhileClosing("Swapping a style reference"))
        {
            return;
        }
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            SetStatus("Swapping a style reference needs a writable workspace.");
            return;
        }
        var epoch = _sessionEpoch;
        var project = Project;
        if (!ListsStyleRef(project, reference))
        {
            Fail("That style reference is no longer in this workspace's list, so its image " +
                 "was not swapped.");
            return;
        }
        var file = NewStyleRefFile();
        await workspace.WriteAsync(file, png);
        if (SessionEnded(epoch))
        {
            return; // the session that asked for it is gone; the file stays where it landed
        }
        if (!ReferenceEquals(project, Project) || !ListsStyleRef(project, reference))
        {
            Fail("The style reference left the list while its new image was being written, so " +
                 $"nothing was swapped. The new file stays in the workspace as '{file}'.");
            return;
        }
        _styleRefUrls.Remove(reference.File);
        _styleRefFullUrls.Remove(reference.File);
        reference.File = file;
        _styleRefUrls[file] = "data:image/png;base64," + Convert.ToBase64String(png);
        SetStatus("Style reference image swapped (context kept).");
        Notify();
    }

    public void RemoveStyleRef(StyleRefInfo reference)
    {
        Project.Generation.StyleRefs.Remove(reference);
        _styleRefUrls.Remove(reference.File);
        SetStatus("Style reference removed (its file stays in the workspace).");
        Notify();
    }

    /// <summary>Thumbnail data URLs by workspace-relative file. Session state: cleared by
    /// <see cref="ResetSessionState"/>, and fills started in one session never publish into
    /// a later one.</summary>
    private readonly Dictionary<string, string> _styleRefUrls = [];

    /// <summary>Thumbnail data URL for a style reference (async fill). No fill starts while
    /// the workspace is closed or closing.</summary>
    public string? StyleRefUrl(StyleRefInfo reference)
    {
        if (_styleRefUrls.TryGetValue(reference.File, out var url))
        {
            return url.Length > 0 ? url : null;
        }
        if (!workspace.IsOpen || ClosePending)
        {
            return null;
        }
        _styleRefUrls[reference.File] = "";
        _ = FillStyleRefUrlAsync(reference.File);
        return null;
    }

    private async Task FillStyleRefUrlAsync(string file)
    {
        var epoch = _sessionEpoch;
        try
        {
            var png = await workspace.ReadAsync(file);
            if (SessionEnded(epoch))
            {
                WithdrawPreviewPlaceholder(_styleRefUrls, file, epoch);
                return;
            }
            if (png is not null)
            {
                var preview = await codec.PreviewDataUrlAsync(png, 160);
                if (SessionEnded(epoch))
                {
                    WithdrawPreviewPlaceholder(_styleRefUrls, file, epoch);
                    return;
                }
                _styleRefUrls[file] = preview;
                Notify();
            }
        }
        catch
        {
            // thumbnail only — generation reads the file directly
        }
    }

    /// <summary>Lightbox data URLs by workspace-relative file. Session state, exactly like
    /// <see cref="_styleRefUrls"/>.</summary>
    private readonly Dictionary<string, string> _styleRefFullUrls = [];

    /// <summary>Large preview for the style-reference lightbox (async fill). No fill starts
    /// while the workspace is closed or closing.</summary>
    public string? StyleRefFullUrl(StyleRefInfo reference)
    {
        if (_styleRefFullUrls.TryGetValue(reference.File, out var url))
        {
            return url.Length > 0 ? url : null;
        }
        if (!workspace.IsOpen || ClosePending)
        {
            return null;
        }
        _styleRefFullUrls[reference.File] = "";
        _ = FillStyleRefFullUrlAsync(reference.File);
        return null;
    }

    private async Task FillStyleRefFullUrlAsync(string file)
    {
        var epoch = _sessionEpoch;
        try
        {
            var png = await workspace.ReadAsync(file);
            if (SessionEnded(epoch))
            {
                WithdrawPreviewPlaceholder(_styleRefFullUrls, file, epoch);
                return;
            }
            if (png is not null)
            {
                var preview = await codec.PreviewDataUrlAsync(png, 1400);
                if (SessionEnded(epoch))
                {
                    WithdrawPreviewPlaceholder(_styleRefFullUrls, file, epoch);
                    return;
                }
                _styleRefFullUrls[file] = preview;
                Notify();
            }
        }
        catch
        {
            // preview only
        }
    }

    /// <summary>A style-reference preview fill that will not publish. After its session has
    /// ended the reset already cleared the cache and a later session owns it, so nothing is
    /// touched. Still in its own session (a close is pending), its own "" placeholder is
    /// withdrawn, so a close that does not complete cannot leave the thumbnail blank for good.</summary>
    private void WithdrawPreviewPlaceholder(Dictionary<string, string> cache, string file, int epoch)
    {
        if (epoch == _sessionEpoch && cache.TryGetValue(file, out var url) && url.Length == 0)
        {
            cache.Remove(file);
        }
    }

    /// <summary>Hex outline colors for the four revision blocks (matches RevisionTools'
    /// palette and the UI chip styling).</summary>
    private static readonly string[] AnnotationColors = ["#ff0000", "#005aff", "#00c800", "#ff8c00"];

    /// <summary>Thinking levels the given model supports (empty = no thinking control).
    /// Conservative best-known map; unknown models get the full menu and the API
    /// arbitrates (a rejected value surfaces as a clear job error).</summary>
    public static string[] ThinkingLevelsFor(string modelId)
    {
        var id = modelId.ToLowerInvariant();
        if (id.StartsWith("gpt-image-2.5"))
        {
            // The 2.5 generation adds two tiers above high; earlier GPT Image models stop there.
            return ["low", "medium", "high", "xhigh", "max"];
        }
        if (id.StartsWith("gpt-image"))
        {
            return ["low", "medium", "high"]; // maps to the OpenAI quality parameter
        }
        if (id.Contains("gemini-3.1") && id.Contains("flash"))
        {
            return ["minimal", "low", "medium", "high"];
        }
        if (id.Contains("gemini-3.1"))
        {
            return ["low", "medium", "high"];
        }
        if (id.Contains("gemini-3"))
        {
            return ["low", "high"];
        }
        if (id.Contains("gemini-2.5"))
        {
            return []; // thinkingLevel is a Gemini 3+ control
        }
        return ["minimal", "low", "medium", "high"];
    }

    /// <summary>Best-known API default thinking level per model ("" = no thinking control).
    /// Flash 3.1 family defaults to minimal (latency-first); the pro line defaults to
    /// high. Single source of truth — correct here if Google shifts a default.</summary>
    public static string DefaultThinkingFor(string modelId)
    {
        var id = modelId.ToLowerInvariant();
        if (id.StartsWith("gpt-image"))
        {
            return "high";
        }
        if (id.Contains("gemini-3.1") && id.Contains("flash"))
        {
            return "minimal";
        }
        if (id.Contains("gemini-3"))
        {
            return "high";
        }
        return "";
    }

    /// <summary>Per-run thinking override (set inline next to Generate); null follows the
    /// AI Model drawer setting, "" forces the API default.</summary>
    public string? ThinkingOverride { get; set; }

    /// <summary>The concrete level the next run resolves to (override → drawer setting →
    /// model default) — what the inline selector displays.</summary>
    public string ResolvedThinkingLevel
    {
        get
        {
            var levels = ThinkingLevelsFor(Project.Generation.ModelId);
            if (levels.Length == 0)
            {
                return "";
            }
            var candidate = ThinkingOverride ?? Project.Generation.ThinkingLevel;
            return candidate.Length > 0 && levels.Contains(candidate)
                ? candidate
                : DefaultThinkingFor(Project.Generation.ModelId);
        }
    }

    /// <summary>The thinking level actually sent: override, else the drawer setting —
    /// silently dropped to API default when the selected model doesn't support it.</summary>
    public string EffectiveThinkingLevel
    {
        get
        {
            var level = ThinkingOverride ?? Project.Generation.ThinkingLevel;
            return ThinkingLevelsFor(Project.Generation.ModelId).Contains(level) ? level : "";
        }
    }


    /// <summary>All frames eligible for the group's approved-frames reference (before
    /// per-group exclusions) — what the preview strip shows.</summary>
    public List<string> ApprovedReferenceCandidates(TileGroup group)
    {
        var groupKeys = group.TileKeys.ToHashSet();
        return Project.Items
            .Where(item => item.TileKeys.Any(groupKeys.Contains))
            .SelectMany(item => item.TileKeys)
            .Where(k => Game.KindOf(k) == TileKind.Cutout && HasRedraw(k))
            .Distinct()
            .ToList();
    }

    /// <summary>The approved-frames candidates as VIRTUAL units: a join whose members all
    /// have redraws is one unit (shown and attached stitched); everything else is itself.
    /// The join's shape rides along for the stitch.</summary>
    public List<(List<string> Keys, bool Vertical, int Columns)> ApprovedReferenceUnits(TileGroup group)
    {
        var candidates = ApprovedReferenceCandidates(group);
        var candidateSet = candidates.ToHashSet();
        var itemByKey = new Dictionary<string, TileItem>();
        foreach (var item in Project.Items)
        {
            foreach (var key in item.TileKeys)
            {
                itemByKey[key] = item;
            }
        }
        var units = new List<(List<string>, bool, int)>();
        var seen = new HashSet<string>();
        foreach (var key in candidates)
        {
            if (!seen.Add(key))
            {
                continue;
            }
            var join = itemByKey.GetValueOrDefault(key) is { } item ? JoinFor(item, key) : null;
            if (join is not null && join.Keys.All(candidateSet.Contains))
            {
                seen.UnionWith(join.Keys);
                units.Add((join.Keys.ToList(), join.Vertical, join.Columns));
            }
            else
            {
                units.Add(([key], false, 0));
            }
        }
        return units;
    }

    /// <summary>Approved redraws actually attached as the identity anchor: only the ones
    /// the user picked, gated by the toggle. Opt-in — nothing attaches by default. Capped
    /// at 25.</summary>
    public List<string> ApprovedReferenceKeys(TileGroup group)
    {
        if (!group.UseApprovedRef)
        {
            return [];
        }
        return ApprovedReferenceCandidates(group)
            .Where(group.ApprovedRefIncluded.Contains)
            .Take(25)
            .ToList();
    }

    /// <summary>Character reference for a group: any image showing what the subject looks
    /// like (e.g. a portrait), persisted to the workspace at refs/<group>.png.</summary>
    public async Task SetCharacterRefAsync(TileGroup group, byte[] png)
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            SetStatus("Setting a character reference needs a writable workspace.");
            return;
        }
        var file = $"refs/{SafeName(group.Name)}.png";
        await workspace.WriteAsync(file, png);
        group.CharacterRefFile = file;
        _characterRefUrls.Remove(group.Name);
        SetStatus($"Character reference set for '{group.Name}'.");
        Notify();
    }

    public void RemoveCharacterRef(TileGroup group)
    {
        group.CharacterRefFile = null;
        _characterRefUrls.Remove(group.Name);
        SetStatus($"Character reference removed from '{group.Name}' (file kept in refs/).");
        Notify();
    }

    private readonly Dictionary<string, string> _characterRefUrls = [];

    // ---- Frame variants (the light/dark pairing, generalised) ----

    /// <summary>Convert the legacy five-role classification into pairings, once per workspace.
    ///
    /// Only two of the five values carried information. 2 (derived dark) and 3 (alternate dark)
    /// become variants of their light source; 1 (light) said only "something may point at me",
    /// which is now simply being pointed at; 0 (unclassified) and 4 (unique) both said "not
    /// paired", which is the absence of a variant. In this workspace that is 665 tiles marked
    /// unique whose marking no code ever read.
    ///
    /// The mapping to a form is the game's, not this layer's: a derived legacy role takes the
    /// game's first derives-from-base form, an alternate takes its first own-art form. Blake
    /// Stone is the only game with an axis, and its two forms are exactly those.</summary>
    private void MigrateVariants()
    {
        var derived = Game.Variants?.Values.FirstOrDefault(v => v.DerivesFromBase);
        var ownArt = Game.Variants?.Values.FirstOrDefault(v => !v.DerivesFromBase);
        var converted = 0;
        foreach (var (key, meta) in Project.Meta)
        {
            if (meta.MigratedRole is not (2 or 3) || meta.VariantId is not null)
            {
                continue;
            }
            var form = meta.MigratedRole == 2 ? derived : ownArt;
            if (form is null)
            {
                continue;
            }
            meta.VariantOf = meta.MigratedLightSource ?? Game.DefaultVariant(key)?.BaseTileId;
            meta.VariantId = form.Id;
            converted++;
        }
        if (converted > 0)
        {
            // A variant holds no position of its own, so anything that was carrying one loses it.
            foreach (var item in Project.Items)
            {
                foreach (var set in item.FrameSets)
                {
                    set.TileKeys.RemoveAll(IsVariant);
                }
            }
            _variantIndex = null;
        }
    }

    /// <summary>Variants by the frame they hang off, built lazily. A frame cell asks for its
    /// variants on every render, and scanning every tile's meta each time is quadratic on a
    /// workspace with a thousand of them.</summary>
    private Dictionary<string, List<string>>? _variantIndex;

    private Dictionary<string, List<string>> VariantIndex
    {
        get
        {
            if (_variantIndex is not null)
            {
                return _variantIndex;
            }
            _variantIndex = [];
            foreach (var (key, meta) in Project.Meta)
            {
                if (meta.VariantId is null)
                {
                    continue;
                }
                if (VariantBase(key) is { } baseKey)
                {
                    (_variantIndex.TryGetValue(baseKey, out var list)
                        ? list
                        : _variantIndex[baseKey] = []).Add(key);
                }
            }
            return _variantIndex;
        }
    }

    /// <summary>Which form this frame takes on the game's variant axis, or null when it stands
    /// on its own — which is every frame in a game that declares no axis.</summary>
    public VariantValue? VariantForm(string key) =>
        Game.Variants?.Value(Project.Meta.GetValueOrDefault(key)?.VariantId);

    /// <summary>The frame this one is a variant of. Falls back to the engine's default pairing,
    /// so a workspace that predates explicit pairing still resolves; null when the frame is not
    /// a variant at all.</summary>
    public string? VariantBase(string key) =>
        VariantForm(key) is null
            ? null
            : Project.Meta.GetValueOrDefault(key)?.VariantOf ?? Game.DefaultVariant(key)?.BaseTileId;

    /// <summary>The frames hanging off this one, in tile order. Empty for almost everything.</summary>
    public IReadOnlyList<string> VariantsOf(string baseKey) =>
        VariantIndex.TryGetValue(baseKey, out var list) ? list : [];

    /// <summary>True when the frame is somebody's variant, and so is never shown, ordered or
    /// assigned on its own — it is drawn stacked under the frame it belongs to.</summary>
    public bool IsVariant(string key) => VariantForm(key) is not null;

    /// <summary>Pair one frame to another. The variant leaves every ordered list it was in:
    /// from here it travels with its base, and two places recording its position is exactly the
    /// disagreement this model exists to remove.</summary>
    public void PairFrames(string baseKey, string variantKey, string variantId)
    {
        if (baseKey == variantKey || Game.Variants?.Value(variantId) is null)
        {
            return;
        }
        // Pairing onto something that is itself a variant means pairing onto ITS base: the axis
        // has one base and n forms, not a chain.
        var target = VariantBase(baseKey) ?? baseKey;
        var meta = GetMeta(variantKey);
        meta.VariantOf = target;
        meta.VariantId = variantId;
        DetachFromSets(variantKey);
        _variantIndex = null;
        Notify();
    }

    /// <summary>Unpair a frame. It returns to its item's own row as a frame in its own right,
    /// at the end, because the position it used to hold was its base's.</summary>
    public void UnpairFrame(string variantKey)
    {
        var meta = GetMeta(variantKey);
        meta.VariantOf = null;
        meta.VariantId = null;
        _variantIndex = null;
        Notify();
    }

    /// <summary>Take a key out of every named set. Called when it becomes a variant: its
    /// position is its base's from then on.</summary>
    private void DetachFromSets(string key)
    {
        foreach (var item in Project.Items)
        {
            foreach (var set in item.FrameSets)
            {
                set.TileKeys.Remove(key);
            }
        }
    }

    // ---- Item frame sets ----

    /// <summary>The frame set whose detail column is open, or null for none. Held by
    /// identity, so selecting a different item closes it.</summary>
    public FrameSet? SelectedSet { get; private set; }

    public void SelectSet(FrameSet? set)
    {
        SelectedSet = ReferenceEquals(SelectedSet, set) ? null : set;
        ReferencesSelected = false;
        SpareSelected = false;
        SheetViewOpen = false;
        Notify();
    }

    /// <summary>References behave like a first, fixed set: they open the same third column,
    /// which drops the name/kind/description fields it has nothing to show for them.</summary>
    public bool ReferencesSelected { get; private set; }

    public void SelectReferences()
    {
        ReferencesSelected = !ReferencesSelected;
        SelectedSet = null;
        SpareSelected = false;
        Notify();
    }

    public FrameSet AddSet(TileItem item, string name = "")
    {
        var set = new FrameSet { Name = name };
        item.FrameSets.Add(set);
        SelectedSet = set;
        Notify();
        return set;
    }

    /// <summary>Drop a set. Its frames are not deleted — they fall back to the item's
    /// unassigned row, because a set is a grouping over frames, not their owner.</summary>
    public void RemoveSet(TileItem item, FrameSet set)
    {
        item.FrameSets.Remove(set);
        if (ReferenceEquals(SelectedSet, set))
        {
            SelectedSet = null;
        }
        Notify();
    }

    /// <summary>Fill in anything a stored project may be missing — collections *and* strings.
    /// A property initializer only runs in the constructor, so a project.json written before a
    /// field existed — or one written while the app was hot-reloaded, which adds the field to
    /// live objects without running the initializer — deserializes it as null and every reader
    /// throws. The auto-save then persists that null, so it outlives the reload that caused it.
    /// Normalising once on load beats null-guarding every use site; any new field on these
    /// types belongs here the same day it is added.</summary>
    private void NormaliseItems()
    {
        foreach (var item in Project.Items)
        {
            item.References ??= [];
            item.FrameSets ??= [];
            item.TileKeys ??= [];
            item.Name ??= "";
            item.Category ??= Categories.Uncategorized;
            item.Description ??= "";
            foreach (var set in item.FrameSets)
            {
                set.TileKeys ??= [];
                set.Name ??= "";
                set.Description ??= "";
            }
            foreach (var reference in item.References)
            {
                reference.Label ??= "";
            }
        }
        foreach (var meta in Project.Meta.Values)
        {
            meta.Name ??= "";
            meta.Label ??= "";
            meta.Category ??= Categories.Uncategorized;
        }
    }

    /// <summary>The item's own frames: everything no named set has claimed, in item order,
    /// minus the variants — a variant is drawn stacked under the frame it belongs to and is
    /// never a cell of its own.
    ///
    /// This is the row the crate case lives in. An item with three finishes and no named set
    /// shows three frames here, labelled, under the item's own name — no set to create, no
    /// name and description repeating what the item already says.</summary>
    public List<string> UnassignedFrames(TileItem item)
    {
        var claimed = item.FrameSets.SelectMany(a => a.TileKeys).ToHashSet();
        return item.TileKeys.Where(k => !claimed.Contains(k) && !IsVariant(k)).ToList();
    }

    /// <summary>A set's frames as they are drawn: its own keys, minus any variant that ended
    /// up there before it was paired.</summary>
    public List<string> SetFrames(FrameSet set) =>
        set.TileKeys.Where(k => !IsVariant(k)).ToList();

    /// <summary>Move a frame into a set, removing it from whichever set held it — a frame
    /// belongs to at most one, so this is one edit. A null target unassigns it back to the
    /// item's spare row. <paramref name="index"/> is where to insert; -1 appends.</summary>
    public void AssignFrame(TileItem item, string tileKey, FrameSet? target, int index = -1)
    {
        foreach (var existing in item.FrameSets)
        {
            var from = existing.TileKeys.IndexOf(tileKey);
            if (from < 0)
            {
                continue;
            }
            existing.TileKeys.RemoveAt(from);
            // Reordering within one set: the removal shifts everything after it down, so a
            // target further along the list has to come back one to land where the user aimed.
            if (ReferenceEquals(existing, target) && index > from)
            {
                index--;
            }
        }
        target?.TileKeys.Insert(
            index < 0 ? target.TileKeys.Count : Math.Clamp(index, 0, target.TileKeys.Count),
            tileKey);
        Notify();
    }

    /// <summary>Move several frames at once — the multi-select version of
    /// <see cref="AssignFrame"/>, one edit and one notify for the whole batch. Order within
    /// <paramref name="keys"/> is preserved at the insertion point; -1 appends.</summary>
    public void AssignFrames(TileItem item, IReadOnlyList<string> keys, FrameSet? target,
                             int index = -1)
    {
        if (keys.Count == 0)
        {
            return;
        }
        var moving = keys.ToHashSet();
        // A join whose members all travel moves WITH them to the target set — joining is a
        // fact about the frames, and refiling them should not quietly dissolve it.
        var travelling = item.FrameSets
            .SelectMany(set => set.Joins.Where(j => j.Keys.All(moving.Contains)))
            .ToList();
        foreach (var existing in item.FrameSets)
        {
            if (ReferenceEquals(existing, target) && index >= 0)
            {
                // Removals above the aim point pull it down, same as the single-frame move.
                index -= existing.TileKeys.Take(index).Count(moving.Contains);
            }
            existing.TileKeys.RemoveAll(moving.Contains);
            existing.Joins.RemoveAll(travelling.Contains);
        }
        if (target is not null)
        {
            target.Joins.AddRange(travelling);
        }
        target?.TileKeys.InsertRange(
            index < 0 ? target.TileKeys.Count : Math.Clamp(index, 0, target.TileKeys.Count),
            keys);
        // Refiling can break a join's contiguity in any touched set; broken joins dissolve.
        foreach (var set in item.FrameSets)
        {
            ValidateJoins(set);
        }
        Notify();
    }

    /// <summary>Drop joins no longer an ordered contiguous slice of the set's frames.</summary>
    public static void ValidateJoins(FrameSet set)
    {
        set.Joins.RemoveAll(join =>
        {
            if (join.Keys.Count < 2)
            {
                return true;
            }
            var start = set.TileKeys.IndexOf(join.Keys[0]);
            if (start < 0 || start + join.Keys.Count > set.TileKeys.Count)
            {
                return true;
            }
            for (var i = 0; i < join.Keys.Count; i++)
            {
                if (set.TileKeys[start + i] != join.Keys[i])
                {
                    return true;
                }
            }
            return false;
        });
    }

    /// <summary>File the given frames into a brand-new set on the item and open that set in
    /// the set column, where the first thing to do is name it.</summary>
    public FrameSet CreateSetFromFrames(TileItem item, IReadOnlyList<string> keys)
    {
        var set = new FrameSet();
        item.FrameSets.Add(set);
        AssignFrames(item, keys, set);
        SelectedSet = set;
        SpareSelected = false;
        Notify();
        return set;
    }

    /// <summary>Reorder a set within its item. Same remove-then-insert as frames, including
    /// the decrement when moving down the list.</summary>
    public void MoveSet(TileItem item, FrameSet set, int index)
    {
        var from = item.FrameSets.IndexOf(set);
        if (from < 0)
        {
            return;
        }
        item.FrameSets.RemoveAt(from);
        if (from < index)
        {
            index--;
        }
        item.FrameSets.Insert(Math.Clamp(index, 0, item.FrameSets.Count), set);
        Notify();
    }

    /// <summary>Label shown under a frame: the frame's own Label, else the set name and
    /// ordinal ("Walk 3"), which reads correctly for variants and joined panels as well.</summary>
    /// <summary>Label for a frame in the item's own row, where there is no set name to fall
    /// back on — the item's name and the frame's position say it instead.</summary>
    public string FrameLabel(TileItem item, FrameSet? set, string tileKey)
    {
        if (set is not null)
        {
            return FrameLabel(set, tileKey);
        }
        if (GetMeta(tileKey).Label is { Length: > 0 } label)
        {
            return label;
        }
        var ordinal = UnassignedFrames(item).IndexOf(tileKey) + 1;
        return item.Name is { Length: > 0 } ? $"{item.Name} {ordinal}" : ordinal.ToString();
    }

    public string FrameLabel(FrameSet set, string tileKey)
    {
        if (GetMeta(tileKey).Label is { Length: > 0 } label)
        {
            return label;
        }
        // The engine's own description beats a made-up ordinal: a portrait strip reads
        // happy · sad · unique rather than beach 1 · beach 2 · beach 3.
        if (GetCanonical(tileKey)?.FrameLabel is { Length: > 0 } frame)
        {
            return frame;
        }
        var ordinal = set.TileKeys.IndexOf(tileKey) + 1;
        return set.Name is { Length: > 0 } ? $"{set.Name} {ordinal}" : ordinal.ToString();
    }

    /// <summary>Display name for a set's kind — also the title of the detail column.</summary>
    public static string SetKindLabel(FrameSetKind kind) => kind switch
    {
        FrameSetKind.Variant => "Variant",
        FrameSetKind.Join => "Join",
        _ => "Action",
    };

    // ---- Item reference images ----

    /// <summary>Add a reference image to an item. Files are per item and per index, so two
    /// items never collide and replacing one does not disturb the others.</summary>
    public async Task AddItemReferenceAsync(TileItem item, byte[] png)
    {
        if (!workspace.IsOpen || workspace.WritesBlocked)
        {
            SetStatus("Adding a reference image needs a writable workspace.", "Errors");
            return;
        }
        var file = $"refs/item-{item.Id}-{Guid.NewGuid().ToString("N")[..6]}.png";
        await workspace.WriteAsync(file, png);
        item.References.Add(new ItemReference { File = file });
        Notify();
    }

    public void RemoveItemReference(TileItem item, ItemReference reference)
    {
        item.References.Remove(reference);
        _itemRefUrls.Remove(reference.File);
        Notify();
    }

    /// <summary>Label shown under a reference: the author's, else its ordinal.</summary>
    public string ReferenceLabel(TileItem item, ItemReference reference) =>
        reference.Label is { Length: > 0 } label
            ? label
            : $"Reference {item.References.IndexOf(reference) + 1}";

    private readonly Dictionary<string, string> _itemRefUrls = [];

    /// <summary>Thumbnail data URL for an item reference image (async fill).</summary>
    public string? ItemReferenceUrl(string file)
    {
        if (!workspace.IsOpen)
        {
            return null;
        }
        if (_itemRefUrls.TryGetValue(file, out var url))
        {
            return url;
        }
        _itemRefUrls[file] = "";
        _ = FillItemRefUrlAsync(file);
        return null;
    }

    private async Task FillItemRefUrlAsync(string file)
    {
        try
        {
            if (await workspace.ReadAsync(file) is { } png)
            {
                _itemRefUrls[file] = await codec.PreviewDataUrlAsync(png, 160);
                Notify();
            }
        }
        catch
        {
            // thumbnail only — generation reads the file directly
        }
    }

    /// <summary>Thumbnail data URL for the group's character reference (async fill).</summary>
    public string? CharacterRefUrl(TileGroup group)
    {
        if (group.CharacterRefFile is null || !workspace.IsOpen)
        {
            return null;
        }
        if (_characterRefUrls.TryGetValue(group.Name, out var url))
        {
            return url;
        }
        _characterRefUrls[group.Name] = "";
        _ = FillCharacterRefUrlAsync(group);
        return null;
    }

    private async Task FillCharacterRefUrlAsync(TileGroup group)
    {
        try
        {
            var png = await workspace.ReadAsync(group.CharacterRefFile!);
            if (png is not null)
            {
                _characterRefUrls[group.Name] = await codec.PreviewDataUrlAsync(png, 160);
                Notify();
            }
        }
        catch
        {
            // thumbnail only — generation reads the file directly
        }
    }

    /// <summary>Style refs whose files are reachable right now — the single source both the
    /// prompt enumeration and the attachment list draw from, so indexes always agree.</summary>
    private List<StyleRefInfo> ActiveStyleRefs() =>
        workspace.IsOpen ? Project.Generation.StyleRefs : [];

    /// <summary>The items whose frames appear on this sheet, in library order — the single
    /// source the prompt enumeration and the attachment list both walk, so their image
    /// indexes always agree. Usually one item, since a sheet belongs to its set.</summary>
    private List<TileItem> ItemsOn(TileGroup group)
    {
        var keys = group.TileKeys.ToHashSet();
        return Project.Items.Where(i => i.TileKeys.Any(keys.Contains)).ToList();
    }

    /// <summary>An item's primary frame, provided it still exists on the item — a stale key
    /// (the frame was re-imported away) silently means "none chosen".</summary>
    private static string? PrimaryFrameOf(TileItem item) =>
        item.PrimaryKey is { Length: > 0 } key && item.TileKeys.Contains(key) ? key : null;

    /// <summary>What generations call this item: the safety alias when set, else the curated
    /// name, else the engine-derived placeholder.</summary>
    public string GenerationItemName(TileItem item) =>
        item.GenerationAlias is { Length: > 0 } alias ? alias
        : item.Name.Length > 0 ? item.Name
        : ItemNamePlaceholder(item);

    public void SetPrimaryFrame(TileItem item, string? key)
    {
        item.PrimaryKey = key;
        Notify();
    }

    /// <summary>Assembles the attachment list for a generation call. Order matters and must
    /// match <see cref="BuildPrompt"/>: sheet, style refs (in order), character ref,
    /// approved frames.</summary>
    private async Task<List<byte[]>> BuildGenerationImagesAsync(TileGroup group, byte[] sheetPng)
    {
        var images = new List<byte[]> { sheetPng };
        foreach (var reference in ActiveStyleRefs())
        {
            if (await workspace.ReadAsync(reference.File) is { } png)
            {
                images.Add(png);
            }
        }
        if (group.CharacterRefFile is not null && workspace.IsOpen &&
            await workspace.ReadAsync(group.CharacterRefFile) is { } characterRef)
        {
            images.Add(characterRef);
        }
        // The subject's own identity references, per item on the sheet: the primary frame
        // (its redraw when one exists — the HD art is the better likeness), then the item's
        // attached reference images. Same walk as BuildPrompt, so image indexes line up.
        foreach (var item in ItemsOn(group))
        {
            if (PrimaryFrameOf(item) is { } primaryKey)
            {
                images.Add(await codec.EncodePngAsync(GetRedraw(primaryKey) ?? GetOriginal(primaryKey)));
            }
            foreach (var reference in item.References)
            {
                if (workspace.IsOpen && await workspace.ReadAsync(reference.File) is { } png)
                {
                    images.Add(png);
                }
            }
        }
        var approvedKeys = ApprovedReferenceKeys(group).ToHashSet();
        if (approvedKeys.Count > 0 && workspace.IsOpen)
        {
            var pngs = new List<byte[]>();
            // Units, not raw keys: a join contributes ONE stitched frame — the halves are
            // an implementation detail the reference grid should never show the model.
            foreach (var (unitKeys, vertical, unitColumns) in ApprovedReferenceUnits(group))
            {
                if (!unitKeys.All(approvedKeys.Contains))
                {
                    continue;
                }
                if (unitKeys.Count > 1)
                {
                    var members = unitKeys.Select(GetRedraw).ToList();
                    if (members.All(m => m is not null))
                    {
                        pngs.Add(await codec.EncodePngAsync(SheetComposer.StitchGrid(
                            members!.Select(m => m!).ToList(),
                            unitColumns > 1 ? unitColumns : vertical ? 1 : unitKeys.Count)));
                    }
                }
                else if (await workspace.ReadAsync($"redraws/{FileNameFor(unitKeys[0])}") is { } png)
                {
                    pngs.Add(png);
                }
            }
            if (pngs.Count > 0)
            {
                images.Add(await codec.ComposePngGridAsync(pngs, 256));
            }
        }
        return images;
    }

    public string BuildPrompt()
    {
        var group = ActiveGroup;
        var sb = new System.Text.StringBuilder();
        sb.Append("Upscale this sprite sheet.\n");
        if (Project.Generation.StylePrompt is { Length: > 0 } style)
        {
            sb.Append($"\nSTYLE\n{style}\n");
        }

        var items = group is null ? new List<TileItem>() : ItemsOn(group);
        if (items.Count > 0)
        {
            sb.Append("\nSUBJECT\n");
            var onSheet = group!.TileKeys.ToHashSet();
            foreach (var item in items)
            {
                sb.Append($"{GenerationItemName(item)} ({item.Category})");
                if (item.Description is { Length: > 0 } about)
                {
                    sb.Append($" \u2014 {about}");
                }
                sb.Append('\n');
                foreach (var set in item.FrameSets)
                {
                    if (!set.TileKeys.Any(onSheet.Contains))
                    {
                        continue;
                    }
                    var kind = set.Kind switch
                    {
                        FrameSetKind.Variant => "variants \u2014 alternative art of the same subject",
                        FrameSetKind.Join => "joined panels of one continuous image",
                        _ => "an action (steps of one motion, in order)",
                    };
                    sb.Append($"Set \"{(set.Name.Length > 0 ? set.Name : "untitled")}\", {kind}");
                    if (set.Description is { Length: > 0 } says)
                    {
                        sb.Append($": {says}");
                    }
                    sb.Append('\n');
                }
            }
        }

        // IMAGES — the enumeration must mirror BuildGenerationImagesAsync's order exactly.
        var imageLines = new List<string> { "the sprite sheet to upscale" };
        foreach (var reference in ActiveStyleRefs())
        {
            imageLines.Add(
                "a style reference (context only \u2014 never copy its subjects or layout)" +
                (reference.Context is { Length: > 0 } context ? $": {context}" : ""));
        }
        if (group?.CharacterRefFile is not null)
        {
            imageLines.Add("what the subject looks like: match appearance only; " +
                           "composition, framing and layout come from image 1");
        }
        foreach (var item in items)
        {
            var itemName = GenerationItemName(item);
            if (PrimaryFrameOf(item) is not null)
            {
                imageLines.Add($"{itemName}'s primary frame: match their appearance from " +
                               "it; take composition, framing and layout from image 1");
            }
            foreach (var reference in item.References)
            {
                imageLines.Add($"a reference for {itemName}" +
                               (reference.Label is { Length: > 0 } label ? $": {label}" : "") +
                               " (appearance only)");
            }
        }
        if (group is not null && ApprovedReferenceKeys(group).Count > 0)
        {
            var who = items.Count == 1 ? GenerationItemName(items[0]) : "the subject";
            imageLines.Add($"a grid of {who}'s already-upscaled frames from earlier " +
                           "sheets: keep new frames consistent with their style, " +
                           "appearance, proportions and rendering (same character)");
        }
        sb.Append("\nIMAGES\n");
        for (var i = 0; i < imageLines.Count; i++)
        {
            sb.Append($"Image {i + 1} is {imageLines[i]}.\n");
        }

        sb.Append("\nSHEET RULES\n");
        sb.Append("- Keep the exact canvas size and cell layout: every bright cell stays " +
                  "exactly where it is, at its size, with its art at its original position " +
                  "and scale inside it. Never re-layout, enlarge, crop, extend, or add " +
                  "borders, watermarks or text. The dark canvas and separators stay flat " +
                  "dark gray; empty areas stay empty.\n");
        if (group?.TileKeys.Any(k => Game.KindOf(k) == TileKind.Cutout) == true)
        {
            sb.Append("- Magenta (#FF00FF) is transparency: keep each magenta cell's " +
                      "background flat solid magenta right to the cell's edges, keep the " +
                      "art inset with magenta visible on all four sides (exactly as the " +
                      "input shows), and never use magenta inside the art itself.\n");
        }
        sb.Append("- Cells vary in size; each cell is one complete picture whatever its " +
                  "size. Stay faithful to each original design; small objects stay small.");

        // No trailing newline: the CELLS section (and a custom template) opens with its
        // own blank-line separator, so every section boundary is exactly one blank line.
        var custom = group?.PromptTemplate;
        return string.IsNullOrWhiteSpace(custom) ? sb.ToString() : $"{sb}\n\n{custom.Trim()}";
    }

    /// <summary>Kick off a generation as a background job: the UI stays free, the job appears
    /// in the Jobs rail, and its result awaits review when the API returns.</summary>
    public async Task StartGenerationJobAsync(string prompt)
    {
        if (RefuseWhileClosing("The generation"))
        {
            return;
        }
        if (!HasProviderCredential)
        {
            SetStatus(MissingCredentialMessage);
            return;
        }
        if (ActiveGroup is not { TileKeys.Count: > 0 } group)
        {
            SetStatus("⚠ Select a group with tiles first.");
            return;
        }
        // Captured before the first await: the session and the group this generation is
        // for. Nothing below dereferences the live ActiveGroup again.
        var epoch = _sessionEpoch;
        // Layout math is instant; the jobs appear immediately and ALL heavy work (canvas
        // compose, network, preview) happens behind awaits so the UI never stalls.
        var manifest = PlanGroup(group).Manifest;
        group.LastExport = manifest;
        var fullPrompt = prompt + BuildSheetMapPrompt(manifest);
        // Compose once up front: versions run serially and the active group can change
        // while later versions wait their turn.
        var (inputPng, _) = await ComposeActiveGroupPngAsync();
        if (SessionEnded(epoch))
        {
            return; // closed while composing: no archive write, no jobs
        }
        if (!ReferenceEquals(ActiveGroup, group))
        {
            // The canvas is this group's; the selection is now another's. Stop rather than
            // risk mixing the two.
            Fail($"Generation for '{group.Name}' was not started: the open sheet changed " +
                 "while it was being composed. Press Generate again.");
            return;
        }
        // Archived once for the whole batch: Review & Revise flips result <-> input.
        var inputFile = await ArchiveRawSheetAsync("input", inputPng, group.Name);
        if (SessionEnded(epoch))
        {
            return; // closed while archiving the input: no jobs for a session that has gone
        }
        var nextNumber = NextJobNumber(group);
        var versions = Math.Clamp(Project.Generation.VersionCount, 1, 4);
        var batchCts = new CancellationTokenSource();
        var batch = new List<GenerationJob>();
        for (var i = 0; i < versions; i++)
        {
            // Spread top-p across siblings so the takes genuinely diverge (Gemini only —
            // the OpenAI images API has no top-p; takes differ by sampling alone).
            double? topP = versions > 1 && !UsesOpenAi ? 0.95 - 0.10 * i : null;
            var job = new GenerationJob
            {
                Kind = "generate",
                Group = group,
                Manifest = manifest,
                TopP = topP,
                VariantLabel = versions > 1
                    ? (topP is null ? $"take {i + 1}" : $"top-p {topP:0.00}")
                    : null,
                State = JobState.Queued,
                Cts = batchCts, // one cancel stops the whole batch
                Number = nextNumber + i,
                InputPng = inputPng,
                InputFile = inputFile,
            };
            job.Prompts.Add(fullPrompt);
            Jobs.Insert(0, job);
            batch.Add(job);
        }
        // No tab yet — jobs live in their toasts/the jobs list until clicked open.
        _ = RunBatchAsync(batch, fullPrompt, inputPng, epoch);
        SetStatus($"{(versions > 1 ? $"{versions} generations" : "Generation")} started for " +
                  $"'{group.Name}', {manifest.Columns}×{manifest.Rows} sheet at " +
                  $"{OutputSizeFor(manifest).ApiSize}, running in the background.");
        Notify();
    }

    /// <summary>Run a batch's versions strictly in series: one arming countdown covers
    /// the whole batch, one cancel stops it, finished versions stay reviewable.</summary>
    private async Task RunBatchAsync(
        List<GenerationJob> batch, string prompt, byte[] inputPng, int epoch)
    {
        try
        {
            await ArmCountdownAsync(batch[0]);
        }
        catch (OperationCanceledException)
        {
            foreach (var job in batch)
            {
                job.State = JobState.Cancelled;
                _ = AutoCloseCancelToastAsync(job);
            }
            SetStatus($"'{batch[0].Group.Name}' generation cancelled before the API call, " +
                      "no credits used.");
            Notify();
            return;
        }
        foreach (var job in batch)
        {
            if (job.Cts.IsCancellationRequested)
            {
                if (job.State == JobState.Queued)
                {
                    job.State = JobState.Cancelled;
                    _ = AutoCloseCancelToastAsync(job);
                    Notify();
                }
                continue;
            }
            await RunGenerationAsync(job, prompt, inputPng, epoch);
        }
    }

    private int _runningJobs;

    /// <summary>Polled concurrency gate: honors MaxConcurrentJobs changes immediately for
    /// jobs still waiting (single-threaded WASM, no interlocking needed).</summary>
    private async Task WaitForJobSlotAsync(GenerationJob job)
    {
        while (_runningJobs >= Math.Clamp(Project.Generation.MaxConcurrentJobs, 1, 5))
        {
            await Task.Delay(300, job.Cts.Token);
        }
        _runningJobs++;
    }

    private static readonly int[] RetryDelaysSeconds = [5, 15, 45];

    /// <summary>How long one paid image request may go without a reply before the job fails.
    /// Explicit, generous (large high-quality sheets take minutes), and never followed by a
    /// retry: the provider may still finish and bill the abandoned request.</summary>
    public static readonly TimeSpan ProviderRequestTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Errors worth re-sending a paid request for; delegates to
    /// <see cref="ApiErrorClassifier.IsTransient"/>. An <see cref="HttpRequestException"/>
    /// with a status code is retried only for 429, 500, 502, 503 or 504, regardless of its
    /// message text; only when the status code is null does the legacy message check apply
    /// (" 429", " 500", " 502", " 503", " 504", "RESOURCE_EXHAUSTED", "UNAVAILABLE",
    /// ordinal and case-sensitive). Inner exceptions are not inspected.
    /// A cancellation is never one — the user's Cancel is excluded by the caller, our
    /// own deadline becomes a <see cref="TimeoutException"/> that is not retried, and any
    /// other non-HTTP failure is not transient.</summary>
    private static bool IsTransientApiError(Exception ex) => ApiErrorClassifier.IsTransient(ex);

    private async Task<byte[]> GenerateWithRetryAsync(
        GenerationJob job, string prompt, IReadOnlyList<byte[]> images)
    {
        for (var attempt = 0; ; attempt++)
        {
            // Each attempt gets its own explicit deadline, linked to the job's Cancel.
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(job.Cts.Token);
            attemptCts.CancelAfter(ProviderRequestTimeout);
            job.AttemptDeadline = DateTimeOffset.Now + ProviderRequestTimeout;
            Notify();
            try
            {
                var modelId = Project.Generation.ModelId;
                if (OpenAiImageClient.IsOpenAiModel(modelId))
                {
                    // The Effort level rides the OpenAI quality parameter.
                    return await openai.GenerateImageAsync(
                        await OpenAiBearerAsync(attemptCts.Token), modelId, prompt, images,
                        OpenAiImageClient.SizeFor(modelId, job.Manifest.CanvasWidth, job.Manifest.CanvasHeight),
                        EffectiveThinkingLevel is { Length: > 0 } quality ? quality : null,
                        attemptCts.Token);
                }
                return await gemini.GenerateImageAsync(
                    ApiKey, modelId, prompt, images,
                    OutputSizeFor(job.Manifest).ApiSize,
                    OutputSizeFor(job.Manifest).AspectRatio,
                    job.TopP,
                    EffectiveThinkingLevel,
                    attemptCts.Token);
            }
            catch (OperationCanceledException) when (!job.Cts.IsCancellationRequested)
            {
                // Our deadline, not the user's Cancel: fail loudly, and do not re-send.
                job.AttemptDeadline = null;
                throw new TimeoutException(
                    $"No reply from the provider after {ProviderRequestTimeout.TotalMinutes:0} " +
                    "minutes, so the request was abandoned. Not retried: the provider may " +
                    "still finish and bill it.");
            }
            catch (Exception ex) when (attempt < RetryDelaysSeconds.Length &&
                                       !job.Cts.IsCancellationRequested &&
                                       IsTransientApiError(ex))
            {
                var delay = RetryDelaysSeconds[attempt];
                job.AttemptDeadline = null;
                job.RetryNote = $"attempt {attempt + 2} of {RetryDelaysSeconds.Length + 1}: " +
                                $"the provider replied {FirstLine(ex.Message)}, " +
                                $"retrying at {DateTimeOffset.Now.AddSeconds(delay):HH:mm:ss}";
                SetStatus($"⚠ '{job.Group.Name}' {job.Kind}: {job.RetryNote}.");
                await Task.Delay(delay * 1000, job.Cts.Token);
            }
        }
    }

    private async Task RunGenerationAsync(
        GenerationJob job, string prompt, byte[] inputPng, int epoch)
    {
        var holdingSlot = false;
        try
        {
            await WaitForJobSlotAsync(job);
            holdingSlot = true;
            job.State = JobState.Running;
            Notify();
            var images = await BuildGenerationImagesAsync(job.Group, inputPng);
            // No provider call for a session that has closed (or begun to) meanwhile.
            if (SessionEnded(epoch))
            {
                throw new OperationCanceledException();
            }
            job.Cts.Token.ThrowIfCancellationRequested();
            var resultPng = await GenerateWithRetryAsync(job, prompt, images);
            job.AttemptDeadline = null;
            // A reply that arrives after the session ended (or began closing) is not
            // archived: the open folder may be another workspace by now.
            if (SessionEnded(epoch))
            {
                throw new OperationCanceledException();
            }
            job.SheetFile = await ArchiveRawSheetAsync(
                job.Kind == "revise" ? "rev" : "gen", resultPng, job.Group.Name) ?? job.SheetFile;
            if (SessionEnded(epoch))
            {
                throw new OperationCanceledException();
            }
            await AttachSheetPngAsync(job, resultPng);
            job.State = JobState.Ready;
            SetStatus($"'{job.Group.Name}' {job.Kind} ready for review " +
                      $"({job.SheetWidth}x{job.SheetHeight}).");
        }
        catch (OperationCanceledException)
        {
            job.State = JobState.Cancelled;
            SetStatus($"'{job.Group.Name}' {job.Kind} cancelled" +
                      (job.Countdown > 0 ? " before the API call, no credits used." : "."));
            _ = AutoCloseCancelToastAsync(job);
        }
        catch (Exception ex)
        {
            job.State = JobState.Failed;
            job.Error = ex.Message;
            job.AttemptDeadline = null;
            SetStatus($"⚠ '{job.Group.Name}' {job.Kind} failed: {FirstLine(ex.Message)}");
        }
        finally
        {
            if (holdingSlot)
            {
                _runningJobs--;
            }
            job.AttemptDeadline = null;
            job.RetryNote = null;
        }
        Notify();
    }

    /// <summary>Store a new sheet on a job: raw bytes + header dimensions + a browser-built
    /// preview. No pixel decode — that happens lazily via EnsureJobSheetAsync. Everything is
    /// measured first, so a failing size/preview call leaves the job exactly as it was.</summary>
    private async Task AttachSheetPngAsync(GenerationJob job, byte[] png) =>
        CommitSheetPng(job, png, await MeasureSheetPngAsync(png));

    /// <summary>Header dimensions and a browser-built preview of a sheet. Touches no job.</summary>
    private async Task<(int Width, int Height, string PreviewUrl)> MeasureSheetPngAsync(byte[] png)
    {
        var (width, height) = await codec.PngSizeAsync(png);
        var previewUrl = await codec.PreviewDataUrlAsync(png, 1600);
        return (width, height, previewUrl);
    }

    /// <summary>Synchronous, all-or-nothing switch of a job's displayed sheet to an already
    /// measured PNG. Does not touch SheetFile; callers own the persisted pointer.</summary>
    private static void CommitSheetPng(
        GenerationJob job, byte[] png, (int Width, int Height, string PreviewUrl) measured)
    {
        job.RawPng = png;
        job.Sheet = null;
        job.SheetWidth = measured.Width;
        job.SheetHeight = measured.Height;
        job.PreviewUrl = measured.PreviewUrl;
    }

    /// <summary>A workspace file's bytes, for callers outside this service — the input
    /// flip reads the archived input sheet through this.</summary>
    public Task<byte[]?> ReadWorkspaceFileAsync(string path) => workspace.ReadAsync(path);

    /// <summary>Materialize decoded pixels for slice/composite operations.</summary>
    public async Task<RgbaImage> EnsureJobSheetAsync(GenerationJob job)
    {
        return job.Sheet ??= await codec.DecodePngAsync(
            job.RawPng ?? throw new InvalidOperationException("Job has no sheet."));
    }

    /// <summary>Region revision on a job's sheet, run in the background. Each color-labeled
    /// block carries its own instruction; the revised output is composited back strictly
    /// inside the union of all marked regions.</summary>
    public async Task ReviseJobAsync(GenerationJob job)
    {
        // Nothing new starts while a close is pending (its final write may be in flight).
        if (RefuseWhileClosing("The revision"))
        {
            return;
        }
        // Only a Ready sheet can be revised: a second click while one is pending is refused.
        if (job.State != JobState.Ready)
        {
            SetStatus($"⚠ '{job.Group.Name}' is busy ({job.State}); revise it once it is " +
                      "ready for review.");
            return;
        }
        var blocks = job.Blocks
            .Where(b => b.Regions.Count > 0 && !string.IsNullOrWhiteSpace(b.Prompt))
            .ToList();
        if (job.RawPng is null || blocks.Count == 0)
        {
            SetStatus("⚠ Mark regions and give each colored set an instruction first.");
            return;
        }
        if (!HasProviderCredential)
        {
            SetStatus(MissingCredentialMessage);
            return;
        }
        // A stale reference (a job the current session no longer lists — its workspace was
        // closed) is refused before it is claimed or annotated.
        if (!Jobs.Contains(job))
        {
            Fail("This sheet is no longer in the jobs list (its workspace was closed), so it " +
                 "cannot be revised.");
            return;
        }
        var originalPng = job.RawPng;
        var colored = blocks
            .SelectMany(b => b.Regions.Select(r => (r, b.ColorIndex)))
            .ToList();
        // Claim the job before the first await, so a double click cannot start two
        // revisions. Each revision owns a fresh token source: the old one may still be
        // shared with batch siblings, so it is neither cancelled nor disposed here.
        job.Cts = new CancellationTokenSource();
        job.CancelRequested = false;
        job.NotificationDismissed = false;
        job.Countdown = 0;
        job.State = JobState.Queued;
        _revisionsInFlight.Add(job);
        var holdingReviseSlot = false;
        try
        {
            SetStatus($"Revision starting for '{job.Group.Name}' ({blocks.Count} instruction set(s)).");
            Notify();
            // Outlines are stroked browser-side onto the PNG — no decode, no big marshal.
            var annotatedPng = await codec.AnnotatePngAsync(originalPng,
                colored.Select(c => (c.r.X, c.r.Y, c.r.Width, c.r.Height, AnnotationColors[c.ColorIndex])));
            // Cancelled (or workspace closed) while annotating: stop before arming.
            job.Cts.Token.ThrowIfCancellationRequested();
            await ArmCountdownAsync(job);
            await WaitForJobSlotAsync(job);
            holdingReviseSlot = true;
            job.State = JobState.Running;
            Notify();
            // Revisions keep the lean attachment set (annotated sheet + style refs); the
            // identity references apply to full generations.
            var revisionImages = new List<byte[]> { annotatedPng };
            var styleRefClauses = new List<string>();
            foreach (var reference in ActiveStyleRefs())
            {
                if (await workspace.ReadAsync(reference.File) is { } refPng)
                {
                    revisionImages.Add(refPng);
                    styleRefClauses.Add(
                        $"Image {revisionImages.Count} is a style reference, " +
                        (reference.Context is { Length: > 0 } context
                            ? context
                            : "match its art direction while revising") + ".");
                }
            }
            var prompt =
                "Revise ONLY the areas outlined in colored boxes; keep every other pixel " +
                "exactly the same. Remove all colored outlines from your output. Keep the " +
                "exact canvas size and framing. " +
                string.Join(" ", blocks.Select(b =>
                    $"Areas outlined in {RevisionTools.ColorNames[b.ColorIndex]}: {b.Prompt.Trim()}.")) +
                (styleRefClauses.Count > 0
                    ? " Image 1 is the sheet to revise. " + string.Join(" ", styleRefClauses) +
                      " Use them as context only; do not copy their subject matter, " +
                      "characters, or layout into your output."
                    : "");
            job.Prompts.Add(prompt);
            var resultPng = await GenerateWithRetryAsync(job, prompt, revisionImages);
            // The attachments did their job; drop them before the pixel work below — this
            // path OOMs on a growth-capped dev heap when full-canvas buffers stack up.
            revisionImages.Clear();
            annotatedPng = null!;
            // Nothing on the job changes until the single synchronous commit below: any fault
            // or cancel before it leaves the old pixels, pointer, dimensions, preview and marks.
            // Cancel (or a workspace close) is checked after every post-provider await so a
            // closed session is not archived into.
            job.Cts.Token.ThrowIfCancellationRequested();
            // The provider's raw reply is an audit copy only, kept verbatim and best-effort.
            // It is never the job's SheetFile: the job shows the composite, not this.
            var rawAudit = await ArchiveRawSheetAsync("rev", resultPng, job.Group.Name);
            job.Cts.Token.ThrowIfCancellationRequested();
            // Composite needs real pixels for both sheets — the one deliberately heavy step
            // on the revision path (decode ×2, in-place region blend, re-encode). The blend
            // lands in originalSheet; the revised decode is released before the encode, and
            // nothing pins the pixels afterwards: slicing re-decodes from RawPng on demand
            // (EnsureJobSheetAsync), which costs a beat later instead of ~60MB forever.
            var originalSheet = await codec.DecodePngAsync(originalPng);
            job.Cts.Token.ThrowIfCancellationRequested();
            var revised = await codec.DecodePngAsync(resultPng);
            job.Cts.Token.ThrowIfCancellationRequested();
            var composite = RevisionTools.CompositeRegions(
                originalSheet, revised, colored.Select(c => c.r).ToList());
            revised = null!;
            var compositePng = await codec.EncodePngAsync(composite);
            composite = null!;
            originalSheet = null!;
            job.Cts.Token.ThrowIfCancellationRequested();
            var measured = await MeasureSheetPngAsync(compositePng);
            job.Cts.Token.ThrowIfCancellationRequested();
            // The composite is what reopening the job must show, so it gets its own archive
            // file. Unique per revision (the stamp is only to the second) so an earlier
            // revision's composite is never overwritten; "revised" stays the final kind.
            var compositeFile = await ArchiveSheetAsync(
                "revised", compositePng, job.Group.Name,
                uniqueSuffix: $"{job.Id}-{Guid.NewGuid():N}",
                label: "revised sheet");
            job.Cts.Token.ThrowIfCancellationRequested();
            // Commit: no await from here on. A null compositeFile drops the old pointer
            // rather than leave one that would reload a sheet the job no longer shows.
            CommitSheetPng(job, compositePng, measured);
            job.SheetFile = compositeFile;
            job.Blocks.Clear();
            var rawNote = rawAudit is null ? " The provider's raw reply was not archived." : "";
            SetStatus(compositeFile is null
                ? $"⚠ '{job.Group.Name}' revision composited into the marked regions, but the " +
                  "revised sheet could not be saved to the workspace. It is kept for this " +
                  "session only and will not reopen after the project is closed." + rawNote
                : $"'{job.Group.Name}' revision composited into the marked regions." + rawNote);
        }
        catch (OperationCanceledException)
        {
            // A cancelled revision just returns to reviewing the unchanged sheet.
            SetStatus($"'{job.Group.Name}' revision cancelled, sheet unchanged.");
        }
        catch (Exception ex)
        {
            SetStatus($"'{job.Group.Name}' revision failed: {FirstLine(ex.Message)}");
        }
        finally
        {
            // Every exit, annotation failure included, returns the sheet to review with its
            // marks and pixels intact; the slot is released only if this revision took one.
            if (holdingReviseSlot)
            {
                _runningJobs--;
            }
            _revisionsInFlight.Remove(job);
            job.CancelRequested = false;
            job.AttemptDeadline = null;
            job.RetryNote = null;
            job.State = JobState.Ready;
            Notify();
        }
    }

    // ---- Workspace ----

    /// <summary>Pick a folder and load it. Refused (status only, no picker) while a workspace
    /// is open or another open/close is in flight; switching goes through an awaited close.
    /// Stays a plain Task: success is read off Workspace.IsOpen.</summary>
    public async Task OpenWorkspaceAsync()
    {
        if (!TryBeginWorkspaceOpen(interactive: true, out var opened))
        {
            return;
        }
        try
        {
            // The picker is the first await, so the click's user activation is still live.
            if (!await workspace.PickAsync())
            {
                SetStatus("Workspace selection cancelled (or the browser lacks the File System Access API).",
                    kind: "Errors");
                return;
            }
            await VerifyWorkspaceWritableAsync();
            await LoadFromWorkspaceAsync();
        }
        finally
        {
            EndWorkspaceOpen(opened);
        }
    }

    /// <summary>The synchronous gate every open entry passes before its picker/permission
    /// call. Nothing here awaits or calls JS, so an allowed open reaches the browser inside the
    /// click's activation and a refused one never reaches it at all. Refused while a workspace
    /// is open (close it first), while another open is in flight, or while a close is pending
    /// (<see cref="_closeTask"/> is published before the close body runs, so this covers a
    /// close that is still waiting on an open, too).</summary>
    private bool TryBeginWorkspaceOpen(bool interactive, out TaskCompletionSource opened)
    {
        var busy = _openingWorkspace || _closingWorkspace || _closeTask is { IsCompleted: false };
        if (!busy && !workspace.IsOpen)
        {
            // A new open attempt: nothing is known about this folder's project.json yet, so no
            // project.json write is allowed until the load has read it (see _projectSafeToSave).
            _projectSafeToSave = false;
            // Nor is anything known to have failed yet: a failure from an earlier folder does
            // not describe this attempt.
            ClearProjectLoadFailure();
            _openingWorkspace = true;
            opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _openTask = opened.Task;
            return true;
        }
        opened = null!;
        if (interactive)
        {
            Fail(busy
                ? "A workspace is still opening or closing. Wait for it to finish, then try again."
                : $"Workspace '{workspace.Name}' is already open. Close it before opening another.");
        }
        return false;
    }

    /// <summary>Every exit of an allowed open, failure and throw included: clear the flag,
    /// then release any close waiting on it (asynchronously, never inline here).</summary>
    private void EndWorkspaceOpen(TaskCompletionSource opened)
    {
        _openingWorkspace = false;
        opened.TrySetResult();
    }

    /// <summary>Probe the connected workspace with a real write; a read-only handle gets
    /// flagged immediately instead of crashing the first save.</summary>
    private async Task VerifyWorkspaceWritableAsync()
    {
        if (!await workspace.ProbeWriteAsync())
        {
            SetStatus($"⚠ Workspace '{workspace.Name}' is read-only: the browser refused a test " +
                      "write, so changes made here cannot be saved to it. The workspace stays " +
                      "open to protect unsaved edits until write access returns.");
        }
    }

    /// <summary>Close the current workspace: flush a final save, then return the app to the
    /// blank slate. Opening a different folder is done via Open workspace afterwards.
    ///
    /// A second call while one is in progress returns the same task, so every caller waits
    /// until the workspace is actually closed and reset.
    ///
    /// When the final project.json save was due but did not land (the write failed, or the
    /// folder still refuses writes after a fresh probe), the close is refused: it returns
    /// normally with the workspace, project and session left open and a ⚠ warning in the
    /// banner. Callers read the outcome off <see cref="WorkspaceService.IsOpen"/>. Calling it
    /// again retries the save.</summary>
    public Task CloseWorkspaceAsync()
    {
        if (_closeTask is { IsCompleted: false } active)
        {
            return active;
        }
        // Published before the body runs (the body runs synchronously up to its first real
        // await), so even a re-entrant call — an OnChange handler reacting to the close's own
        // Notify — joins this close rather than starting a second one.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _closeTask = done.Task;
        _ = RunCloseAsync(done);
        return done.Task;
    }

    private async Task RunCloseAsync(TaskCompletionSource done)
    {
        try
        {
            // An open still picking/probing/loading finishes first, so the reset never lands
            // underneath a load and this close then closes whatever it loaded. The published
            // _closeTask already refuses new opens while this waits. The open's task never
            // faults and never waits on a close, so this cannot deadlock.
            if (_openTask is { IsCompleted: false } opening)
            {
                await opening;
            }
            await CloseWorkspaceCoreAsync();
            done.TrySetResult();
        }
        catch (OperationCanceledException oce)
        {
            done.TrySetCanceled(oce.CancellationToken);
        }
        catch (Exception ex)
        {
            done.TrySetException(ex); // surfaces to every joined caller, as before to the one
        }
    }

    private async Task CloseWorkspaceCoreAsync()
    {
        _closingWorkspace = true;
        try
        {
            var epoch = _sessionEpoch;
            // Stop generating and packing first, while the jobs are still listed, so nothing
            // starts new work for a session that is on its way out. Anything already mid
            // request finishes on its own (see CancelActiveWork).
            CancelActiveWork();
            await SettlePendingAutoSaveAsync();
            string? name;
            await _projectWriteGate.WaitAsync();
            try
            {
                // The final flush. Holding the gate across the close itself means no other
                // writer can slip in between this write and the session ending: a save that
                // held the gate first has finished, and any save that gets it after this one
                // (queued earlier or later, whatever order the gate releases waiters in) sees
                // the advanced epoch / closed workspace and drops itself.
                if (await WriteProjectWhileGatedAsync(epoch, finalCloseWrite: true) ==
                    ProjectWriteOutcome.NotSaved)
                {
                    // The save was due and did not land. Closing now would reset Project and
                    // lose every change since the last good save, so the workspace, Project and
                    // the epoch stay exactly as they are. The writer has already shown the
                    // warning. The finallys release the gate and clear the closing flag, so the
                    // session carries on, and the next Close retries the save. Work this close
                    // cancelled stays cancelled.
                    return;
                }
                name = workspace.Name;
                workspace.Close();
                _sessionEpoch++;
                _autoSaveCts?.Cancel();
            }
            finally
            {
                _projectWriteGate.Release();
            }
            // Read before the reset clears it. The final write above dropped itself for a
            // failed load, so the status must not suggest that anything was saved.
            var loadHadFailed = ProjectLoadFailure is not null;
            ResetSessionState();
            if (loadHadFailed)
            {
                SetStatus($"Workspace '{name}' closed. Its project.json was left as it was; " +
                          "nothing was saved to it.", "Workspace");
            }
            else
            {
                SetStatus($"Workspace '{name}' closed. Open a workspace to continue.");
            }
        }
        finally
        {
            _closingWorkspace = false;
        }
    }

    /// <summary>Cancel queued/running jobs and a running pack. Cancellation is cooperative:
    /// work already past its last token check (a provider reply being archived, a pack PNG
    /// being written) still completes.</summary>
    private void CancelActiveWork()
    {
        // Cancel queued/running work while it is still listed, so nothing keeps generating
        // for a session that no longer shows it. Snapshot first: cancellation callbacks may
        // run inline. Batch siblings share a source (cancelling it twice is harmless); Ready
        // jobs are left alone; each run's own finally releases its concurrency slot.
        foreach (var job in Jobs.Where(j => j.State is JobState.Queued or JobState.Running).ToList())
        {
            job.CancelRequested = true;
            job.Cts.Cancel();
        }
        _packCts?.Cancel();
    }

    private void ResetSessionState()
    {
        CancelActiveWork();
        Archive = null;
        GameDataVia = GameDataRoute.None;
        _sourceFiles = [];
        TileKeys.Clear();
        _originals.Clear();
        _redraws.Clear();
        _derivedDarks.Clear();
        ResetUrlCache();
        // Style-reference previews are data URLs keyed by workspace-relative path, which a
        // later folder can reuse for different bytes: they go with the session.
        _styleRefUrls.Clear();
        _styleRefFullUrls.Clear();
        Selection.Clear();
        ActiveGroup = null;
        Project = new Project();
        Jobs.Clear();
        OpenTabs.Clear();
        ActiveJob = null;
        // The failed folder is closed, so its failure (and its banner) no longer describe
        // anything on screen.
        ClearProjectLoadFailure();
        // Likewise a save warning: it described the session that has just ended.
        ClearProjectSaveWarning();
    }

    /// <summary>Open a remembered project. Same tail as picking one: verify it is writable, then
    /// load. Failure is silent here because the browser has already told the user why — either it
    /// prompted and they declined, or the grant is gone and the wizard's folder picker is the
    /// next thing they see.</summary>
    /// <remarks>Refused (false, with a status, no JS) under the same rule as
    /// <see cref="OpenWorkspaceAsync"/>.</remarks>
    public async Task<bool> OpenRecentWorkspaceAsync(string id)
    {
        if (!TryBeginWorkspaceOpen(interactive: true, out var opened))
        {
            return false;
        }
        try
        {
            // First await is the permission-prompting reopen, inside the click's activation.
            if (!await workspace.OpenRecentAsync(id))
            {
                return false;
            }
            await VerifyWorkspaceWritableAsync();
            await LoadFromWorkspaceAsync();
            return true;
        }
        finally
        {
            EndWorkspaceOpen(opened);
        }
    }

    /// <summary>Re-grant the remembered handle. Refused under the same rule as
    /// <see cref="OpenWorkspaceAsync"/>: with a status when interactive, silently on the
    /// startup (non-interactive) path.</summary>
    public async Task ReconnectWorkspaceAsync(bool interactive)
    {
        if (!TryBeginWorkspaceOpen(interactive, out var opened))
        {
            return;
        }
        try
        {
            if (await workspace.RestoreAsync(interactive))
            {
                await VerifyWorkspaceWritableAsync();
                await LoadFromWorkspaceAsync();
            }
            else if (interactive)
            {
                SetStatus("Workspace permission was not granted.");
            }
            else if (await workspace.HasStoredHandleAsync())
            {
                SetStatus("A workspace is remembered. Click 'Reconnect workspace' to re-grant access.");
            }
        }
        finally
        {
            EndWorkspaceOpen(opened);
        }
    }

    /// <summary>Restore a session from the workspace folder: project.json (which names the
    /// game), then the archived game data and the redrawn tiles.</summary>
    private async Task LoadFromWorkspaceAsync()
    {
        try
        {
            await LoadFromWorkspaceCoreAsync();
        }
        finally
        {
            // The overlay blocks the app, so it comes down on every exit — including a throw
            // part way through a load, which would otherwise strand it on screen.
            LoadingStep = null;
            Notify();
        }
    }

    /// <summary>Read project.json and, when present, parse and migrate it into
    /// <see cref="Project"/>. Absent (null) leaves the new project in place. Throws on a read
    /// or parse failure; the caller keeps project saving disabled in that case.</summary>
    private async Task LoadProjectFileAsync()
    {
        var projectJson = await workspace.ReadStrictAsync("project.json");
        if (projectJson is not null)
        {
            // A present file holding the JSON literal null is not a new project: treating it as
            // one would let the first save overwrite it. Fail the load so saving stays disabled.
            Project = JsonSerializer.Deserialize<Project>(projectJson, JsonOptions)
                ?? throw new JsonException("project.json contains JSON null, not a project object.");
            // A workspace saved before generation size became a factor carries an absolute cell
            // size; turn it into the factor that reproduces it, so nobody's sheets change size
            // because the setting was renamed.
            Project.Generation.MigrateUpscaleFactor(Game.UnitPixels);
            // Groups are no longer a user-facing concept: a sheet belongs to a frame set and
            // opens from it. Ownerless groups that hold nothing — no art, no history — are
            // deleted outright; ones with revisions are kept in the model (their history and
            // files stay valid) and a matching set adopts them by name when it first opens.
            Project.Groups.RemoveAll(g =>
                g.OwnerKey is null && g.TileKeys.Count == 0 && g.Revisions.Count == 0);
            NormaliseItems();
            MigrateVariants();
            ActiveGroup = Project.Groups.FirstOrDefault();
            RestoreJobHistory();
        }
    }

    private async Task LoadFromWorkspaceCoreAsync()
    {
        // Protection is in place before the first Notify below can arm a debounce; it is lifted
        // only once project.json has been read and parsed, or found absent (a new project).
        _projectSafeToSave = false;
        SetLoading($"Reading '{workspace.Name}'…");
        try
        {
            await LoadProjectFileAsync();
        }
        catch (Exception ex)
        {
            // Saving stays disabled for this session, so the file is left exactly as it was.
            // The load stops here; the error is reported, not rethrown into the open's caller.
            Console.Error.WriteLine($"project.json load failed in '{workspace.Name}': {ex}");
            // Set directly rather than through Fail: a parse that succeeded before a migration
            // threw may have loaded a notification filter that would hide this warning.
            LoadingStep = null;
            // Also kept apart from the banner, so dismissing it or a later Fail cannot hide
            // the fact that this folder is open on a project that never loaded.
            ProjectLoadFailure =
                $"⚠ project.json in '{workspace.Name}' could not be loaded " +
                $"({FirstLine(ex.Message)}). Project saving is disabled for this session so " +
                "the file is not overwritten, and changes made now will not be saved to it. " +
                "Close the workspace and re-open it to try again.";
            Banner = ProjectLoadFailure;
            Notify();
            return;
        }
        _projectSafeToSave = true;
        ClearProjectLoadFailure();
        // The reference table is per-game, so a workspace on a different game needs a reload.
        _metadataTask = null;
        var sources = await workspace.ListAsync("source");
        if (Archive is null && sources.Length > 0)
        {
            var mirrored = new List<GameAssetFile>(sources.Length);
            foreach (var name in sources.OrderBy(n => n, StringComparer.Ordinal))
            {
                if (await workspace.ReadAsync($"source/{name}") is { Length: > 0 } bytes)
                {
                    mirrored.Add(new GameAssetFile(UnflattenSourcePath(name), bytes));
                }
            }
            if (mirrored.Count > 0)
            {
                try
                {
                    LoadGameData(mirrored, GameDataRoute.Workspace);
                }
                catch (Exception ex)
                {
                    var what = mirrored.Count == 1 ? $"'{mirrored[0].Path}'" : "the mirrored source";
                    SetStatus($"⚠ {what} is not {Game.Name} game data " +
                              $"({FirstLine(ex.Message)}), check the workspace's game in " +
                              "Settings → Game.");
                }
            }
        }
        var keyBytes = await workspace.ReadAsync(ApiKeyFileName);
        if (keyBytes is { Length: > 0 })
        {
            _apiKey = System.Text.Encoding.UTF8.GetString(keyBytes).Trim();
        }
        var openAiKeyBytes = await workspace.ReadAsync(OpenAiKeyFileName);
        if (openAiKeyBytes is { Length: > 0 })
        {
            _openAiApiKey = System.Text.Encoding.UTF8.GetString(openAiKeyBytes).Trim();
        }
        await LoadChatGptPlanAsync();
        var redrawCount = 0;
        foreach (var file in await workspace.ListAsync("redraws"))
        {
            var png = await workspace.ReadAsync($"redraws/{file}");
            if (png is null || KeyForFileName(file) is not { } key)
            {
                continue;
            }
            _redraws[key] = await codec.DecodePngAsync(png);
            InvalidateUrl(key, redraw: true);
            redrawCount++;
        }
        _derivedDarks.Clear();
        await EnsureItemLayerAsync();
        // The overlay comes down here, and the one summary that survives goes to the banner.
        LoadingStep = null;
        SetStatus($"Workspace '{workspace.Name}': {Project.Items.Count} items, " +
                  $"{Project.Groups.Count} groups, {redrawCount} redraws loaded.", "Workspace");
    }

    /// <summary>Tile id for a file in <c>redraws/</c>, resolved through the map the archive
    /// built. Null for a file no loaded tile claims — a leftover from another game or an
    /// older id scheme, which is skipped rather than guessed at.</summary>
    private string? KeyForFileName(string fileName) => _fileToTile.GetValueOrDefault(fileName);

    /// <summary>Debounced project.json auto-save; a no-op without an open workspace, and while
    /// a close is in progress (the close writes the final copy itself).</summary>
    public void ScheduleAutoSave()
    {
        if (!workspace.IsOpen || _closingWorkspace || !_projectSafeToSave)
        {
            return;
        }
        _autoSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _autoSaveCts = cts;
        var epoch = _sessionEpoch;
        _autoSaveTask = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, cts.Token);
                // The token also abandons the wait for the gate: a debounce superseded while
                // queued behind another writer has nothing newer to say than its successor.
                // Once it holds the gate it is not cancelled mid-write.
                await SaveProjectAsync(epoch, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>Cancel the pending debounce and let the newest auto-save task finish (it
    /// either stops at its cancelled delay / gate wait, or completes the write it holds).
    /// Older, superseded tasks are not tracked here; the write gate orders them instead.</summary>
    private async Task SettlePendingAutoSaveAsync()
    {
        _autoSaveCts?.Cancel();
        if (_autoSaveTask is { } inFlight)
        {
            try
            {
                await inFlight;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>Settle the workspace: cancel the pending debounce, wait for every save already
    /// in flight (the write gate queues this one behind all of them), then write once more.
    /// Anything that ends the session — the Update button's reload above all — must await
    /// this, or the last 1.5 seconds of edits go with it.</summary>
    public async Task FlushAsync()
    {
        var epoch = _sessionEpoch;
        await SettlePendingAutoSaveAsync();
        await SaveProjectAsync(epoch);
    }

    public Task SaveProjectToWorkspaceAsync() => SaveProjectAsync(_sessionEpoch);

    /// <summary>Take the write gate, then write project.json for the session that was current
    /// when <paramref name="epoch"/> was captured. <paramref name="waitCancel"/> only abandons
    /// the wait for the gate.</summary>
    private async Task SaveProjectAsync(int epoch, CancellationToken waitCancel = default)
    {
        await _projectWriteGate.WaitAsync(waitCancel);
        try
        {
            await WriteProjectWhileGatedAsync(epoch);
        }
        finally
        {
            _projectWriteGate.Release();
        }
    }

    /// <summary>The project.json write itself. The caller must hold
    /// <see cref="_projectWriteGate"/>; the state checks are made here, under it, so they
    /// cannot go stale before the snapshot is taken.
    ///
    /// <paramref name="finalCloseWrite"/> marks the close's own write. Only that write
    /// re-probes a folder already flagged <see cref="WorkspaceService.WritesBlocked"/>, because
    /// the flag may be stale (write access can come back), and only that write words its warning
    /// as a refused close. Other writers keep trusting the flag and return without a new warning,
    /// as before.</summary>
    private async Task<ProjectWriteOutcome> WriteProjectWhileGatedAsync(int epoch, bool finalCloseWrite = false)
    {
        if (epoch != _sessionEpoch || !workspace.IsOpen)
        {
            return ProjectWriteOutcome.Skipped; // armed for a session that has since closed
        }
        // Checked before WritesBlocked, so a close after a failed load is a deliberate skip
        // (it closes, with no probe and no write) even when the folder is also read-only.
        if (!_projectSafeToSave)
        {
            // project.json has not loaded in this session (still loading, or the read/parse
            // failed and a warning was shown): writing now would replace it with this model.
            return ProjectWriteOutcome.Skipped;
        }
        if (workspace.WritesBlocked)
        {
            if (!finalCloseWrite)
            {
                return ProjectWriteOutcome.NotSaved; // probed read-only; a warning was already shown
            }
            if (!await ProbeProjectFolderAsync())
            {
                WarnProjectNotSaved("the folder still refuses writes", finalCloseWrite);
                return ProjectWriteOutcome.NotSaved;
            }
            // Write access came back since the folder was flagged: go on and save.
        }
        SyncJobHistory();
        try
        {
            // Redraw art lives beside project.json as PNG files.
            await workspace.WriteAsync("project.json", JsonSerializer.SerializeToUtf8Bytes(Project, JsonOptions));
        }
        catch (Exception ex)
        {
            await ProbeProjectFolderAsync();
            WarnProjectNotSaved(FirstLine(ex.Message), finalCloseWrite);
            return ProjectWriteOutcome.NotSaved;
        }
        if (ClearProjectSaveWarning())
        {
            OnChange?.Invoke(); // the "not saved" warning came down; no new save is armed
        }
        return ProjectWriteOutcome.Saved;
    }

    /// <summary>Probe the open folder after a failed or blocked project.json write. A probe that
    /// itself throws counts as "not writable": it must not hide the warning or turn a refused
    /// close into a closed one.</summary>
    private async Task<bool> ProbeProjectFolderAsync()
    {
        try
        {
            return await workspace.ProbeWriteAsync();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Write probe failed in '{workspace.Name}': {ex}");
            return false;
        }
    }

    /// <summary>Show that project.json was not saved and that the changes are still in memory.
    /// The banner is set directly, so the warning shows even when the Errors notification kind
    /// is hidden. It raises OnChange but does NOT go through <see cref="Notify"/>: Notify arms a
    /// debounced save, and a failed save that re-armed itself would retry every 1.5 seconds
    /// forever. The next real change, an explicit save or flush, or Close retries instead.</summary>
    private void WarnProjectNotSaved(string reason, bool finalCloseWrite)
    {
        var warning = finalCloseWrite
            ? $"⚠ Workspace '{workspace.Name}' was not closed: project.json could not be saved " +
              $"({reason}). Unsaved changes were kept in the open workspace. Close will save " +
              "and close it once the folder accepts writes again."
            : $"⚠ Could not write project.json to '{workspace.Name}' ({reason}). Unsaved " +
              "changes were kept in the open workspace; " +
              (workspace.WritesBlocked
                  ? "the folder now refuses writes, so they are not saved automatically. Close " +
                    "checks the folder again and saves them once it accepts writes."
                  : "the next change tries the save again.");
        _projectSaveWarning = warning;
        Banner = warning;
        OnChange?.Invoke();
    }

    /// <summary>Forget this session's save warning, and take it out of the banner if it is
    /// still the one showing. Any other message is left alone. True when the banner changed.</summary>
    private bool ClearProjectSaveWarning()
    {
        if (_projectSaveWarning is null)
        {
            return false;
        }
        var showing = Banner == _projectSaveWarning;
        if (showing)
        {
            Banner = null;
        }
        _projectSaveWarning = null;
        return showing;
    }

    private static string FirstLine(string s)
    {
        var index = s.IndexOf('\n');
        return index < 0 ? s : s[..index];
    }

    /// <summary>Apply the active game's light/dark pairing convention to every tile the user
    /// has not classified. Tiles the game has no opinion about are left alone.</summary>
    public void AutoPairTiles()
    {
        foreach (var key in TileKeys)
        {
            var meta = GetMeta(key);
            // Never re-pair what is already paired: the engine default is a starting point,
            // and a pairing the user made by hand outranks it.
            if (meta.VariantId is not null || Game.DefaultVariant(key) is not { } pairing)
            {
                continue;
            }
            meta.VariantOf = pairing.BaseTileId;
            meta.VariantId = pairing.VariantId;
            DetachFromSets(key);
            meta.Category = meta.Category == Categories.Uncategorized
                ? Game.AutoPairCategory
                : meta.Category;
        }
        _variantIndex = null;
        SetStatus($"Applied {Game.AutoPairDescription} to unclassified tiles, " +
                  "fix the exceptions by hand.");
    }

    private static string SafeName(string name) =>
        string.Join("-", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries))
            .Replace(' ', '-');
}
