# Architecture

How the pieces fit together and how data moves through them. For project status,
conventions and open questions see [CONTEXT.md](CONTEXT.md).

## Layering

```
┌─────────────────────────────────────────────────────────────┐
│  Browser                                                     │
│    wwwroot/js/interop.js      ← ALL pixel work + FS Access   │
│           ▲ JSInterop (small payloads only)                  │
├───────────┼─────────────────────────────────────────────────┤
│  TextureStudio.App (Blazor WASM)                             │
│    Pages/*.razor              ← UI, no domain logic          │
│    Services/StudioState.cs    ← the single app state object  │
│    Services/ImageCodec.cs     ← typed wrapper over interop   │
│    Services/WorkspaceService  ← workspace handle (readwrite) │
│    Services/ContentSearchSvc  ← search handle (read-only)    │
├─────────────────────────────────────────────────────────────┤
│  TextureStudio.Core (pure, no UI, no JS)                     │
│    Games/     IGame · IGameArchive · IGameMetadata           │
│               IGameLocator · IDirectoryTree · PackPlan       │
│               GameEdition · GameCatalog                      │
│      BlakeStone/  VSWAP archive, VGA palette, sprite table,  │
│                   installed-copy locator                     │
│    Formats/   VSWAP container + tile codecs (shared)         │
│    Imaging/   compose · slice · key · placement · darken     │
│    Generation/ model clients, revision tools                 │
│    Model/     Project + everything persisted                 │
└─────────────────────────────────────────────────────────────┘
        ▲                                   ▲
   TextureStudio.Pack                 TextureStudio.Rekey
   (workspace → mod dir)          (re-slice archived sheets)
```

Dependencies point inward only: Core knows nothing about Blazor, JS, or the
workspace. The two CLIs reuse Core directly, which is why pack/re-slice logic
never has to be duplicated for the browser.

## The game layer

Everything a *source game* dictates sits behind `Games/IGame`; everything after
the tiles are decoded is game-agnostic. One workspace targets one game
(`Project.GameId`) and one edition (`Project.EditionId`, empty = detect).

| Concern | Interface member | Blake Stone | Stardew Valley |
| --- | --- | --- | --- |
| Which files to read | `AssetPathsFor(edition, listing, groups)` | `VSWAP.<ext>` | every catalogued `Content/**.xnb` in the chosen groups |
| What the user may skip | `ImportGroups` | none — ~1,000 tiles arrive whole | characters / portraits / buildings / tilesheets |
| Asset container | `OpenArchive(files)` → `IGameArchive` | `VswapArchive` over `VswapFile` + `TileDecoders` + `BlakeStonePalette` | `StardewArchive` over `XnbFile` + `LzxDecoder` |
| Tile identity | `IGameArchive.Tiles` (`GameTile`), `KindOf` | `w22` walls (Full), `s53` sprites (Cutout) | `ch-abigail.0007` frames (Cutout), `ts-…` terrain (Full) |
| Grid unit | `UnitPixels`, `GameTile.Units` | 64px; every tile 1×1 | 16px; 1×1 terrain, 1×2 villager frame, 4×4 portrait, 7×8 barn |
| Workspace file names | `WorkspaceFileName` | `w12` → `wall_00012.png` | `ch-abigail.0007.png` |
| Which release | `Editions`, `DetectEdition` | extension: `.BS6` full, `.BS1` shareware, `.VSI` Planet Strike | one edition |
| Import UI | `ImportAccept`, `ImportHint` | `.BS6,.BS1,.VSI` | folder only — a lone `.xnb` is refused |
| Variant axis | `Variants`, `DefaultVariant`, `AutoPairCategory`, `AutoPairDescription` | lighting: odd wall ← even sibling as `dark-derived`; `dark-own` for walls with their own dark art | none; the engine tints at draw time |
| Sheet grids | `IGameArchive.SheetLayouts` → `Project.SheetLayouts` | none | one per sliced XNB |
| Pack contents | `PlanPack(project, edition, redrawKeys)` → `PackPlan` | `aog/wall_00000012.png`, darks synthesized | `assets/Characters/Abigail.png`, stitched at 2× |
| Install steps | `InstallGuide` | links to BStone + its addon and external-texture docs | links to HD Sprites |
| Engine reference data | `Metadata` → `IGameMetadata` | `canonical-sprites.json`, `SPR_*` constant parsing | computed from ids; sheet key is the item family |
| Finding installed copies | `Locator` → `IGameLocator` | bounded walk for `AUDIOHED.*` markers, `VSWAP.*` art | bounded walk for a `Content/` holding Characters+Portraits+Maps |

### One texture per file, or sheets

The two shipped games sit at opposite ends of one axis, and most of the game
layer's shape comes from spanning it.

**Blake Stone** is one texture per file both ways in: VSWAP hands out one chunk
per tile, and bstone probes for one PNG per texture. Nothing has to be cut up or
put back together.

**Stardew Valley** is sheets at both ends. Its Content folder is ~3,550 XNBs,
each holding one big sprite sheet, and where one sprite ends and the next begins
is not in the file — it is in the game's own C#. So `StardewArchive` **slices**
on import against a hand-written catalogue (`StardewSheets`), and `PlanPack`
**stitches** on the way out. Between those two points every stage of the studio
sees ordinary small tiles and never learns a sheet was involved.

Slicing and stitching must be exact inverses. A test stitches a real sliced
sheet straight back and requires the source bytes, because an off-by-one row in
a 14-row walk sheet is not something a looser check would catch.

### Units, and why resolution is a factor

A tile is never split, so tiles come in different shapes — and the pipeline has to know which.
`GameTile.Units` is that shape, measured in the game's own grid: `IGame.UnitPixels` is what one
unit is worth in source pixels (Blake Stone 64, Stardew 16), so a Stardew villager frame is 1×2,
a portrait 4×4, a barn 7×8, and every Blake Stone tile is 1×1.

Units are a **footprint, not an exact size**. A sprite whose pixels are not a whole number of
units rounds up and is centred in the spare space — Stardew's 16×24 Dwarf occupies a 1×2 box and
pads. Stretching it to fill would redraw the game wrong in a way nobody notices until it is
in-engine, so both `SheetComposer.FitInto` and `interop.js`'s composer scale aspect-true and
centre. Exact pixels stay exact; the archive is the authority on them.

That is what lets generation resolution be a **factor** instead of a pixel size. One sheet can
hold a 16px terrain tile and a 112px barn, and "512px cells" would mean eight times life size
for one and four and a half for the other. `GenerationSettings.UpscaleFactor` multiplies the
unit, and it is the **only** resolution input: it says what the workspace should end up with.
Blake Stone's 64px unit at the default factor of 8 is the 512px cell this project always
generated at, and a workspace saved before the change migrates its old pixel settings to the
factor that reproduces them.

What a sheet is actually *generated* at is derived, not asked for:

- **What's available** — `ModelOutputSizes.MaxEdge` says how big a sheet the chosen model will
  return, so `GeneratedFactorFor` drops the factor until the grid fits. A group too large for
  the ceiling composes lower rather than failing.
- **What's needed** — slicing returns each tile at its own size times the factor the user asked
  for. Where the two agree, which is the normal case, nothing is resampled; where they differ
  the slicer's proportional mapping bridges them. That is the resampling the old
  Generated/Target pair provided, now derived instead of configured.

Models are asked for a **precise size** where they take one. `ModelOutputSizes.Resolve` owns
the per-provider rules and reports what will actually come back:

| Model | What it accepts | Asked for |
| --- | --- | --- |
| `gpt-image-2`, `gpt-image-2.5-sunburst`, `gpt-image-2.5-flare` | 16px multiples, ≤3840 edge, 655,360–8,294,400 pixels, ≤3:1 aspect | the sheet's real size when inside the window, else scaled as one onto it (small sheets scale UP to the floor; the square ceiling is 2880²) |
| earlier `gpt-image` | 1024² only | `1024x1024` |
| Gemini | tier (512/1K/2K/4K) + one of fourteen aspect ratios | nearest ratio, then smallest tier that covers — e.g. `4K` + `2:3` |

`ModelOutputSize.Exact` says whether the reply will match the sheet, which is how the slicer
knows whether it is mapping or copying. In practice gpt-image-2 is exact for most real sheets
and Gemini rarely is, because its sizes are tiers.

A Gemini tier is a **pixel budget**, not a cap on the long edge: 1K is 1024×1024 at 1:1,
1344×768 at 16:9 and 1536×640 at 21:9 — all within a few percent of a megapixel. Reading it as
a long-edge limit under-asks by a third on wide sheets, so dimensions are predicted by spreading
the tier's area over the chosen ratio. Those predictions land within a few percent of Gemini's
published numbers, which is well inside what the slicer's proportional mapping absorbs.

Ratio is chosen before tier, because the two fail differently: a wrong ratio squashes every
sprite on the sheet, while a small tier only costs detail that can be rescaled. The full ratio
list runs to 8:1 and 1:8, so a seamless mural strip lands on 21:9 rather than being forced
square — which is most of what makes a non-square canvas worth doing.

Layout packs those footprints on a unit grid. Placement is **monotonic**: a tile is never put
somewhere earlier than the one before it, because the prompt lists cells in order and asks the
model to leave every one where it is — a small tile backfilling an earlier gap would renumber
the sheet against its own instructions. Where every tile is 1×1 the packer reproduces the plain
square grid exactly, which a test pins so Blake Stone's layout cannot move.

The limit that falls out of this is on the **canvas**, not the cell. A large cell is just a
hi-res subject, which is the point; what has to fit a model's output is the sheet, and that is
now negotiated rather than hoped for. What large subjects still cost is **waste**, because the
canvas is square: `Buildings/houses` needs 17×27 units but gets a 27×27 grid, so 37% of the
sheet is ghosts the model still has to paint. A non-square canvas would give identical tile
resolution on 9.6M pixels instead of 15.2M; the manifest already carries width and height
separately, so `side` becoming `sideX`/`sideY` is the change.

**Some of a game's own reference data is readable.** `XnbFile.ReadStringDictionary` handles the
one shape worth handling — `Dictionary<string, string>`, two type readers — and `StardewReference`
turns `Data/animationDescriptions` into per-frame labels. Every element of a reference type
carries its own type-reader index before the value, which is easy to miss because the length
prefix that follows looks like a plausible length on its own: the read drifts one byte per string
and falls over several entries later, somewhere unrelated. The richer tables use `ReflectiveReader`
over typed models and are deliberately out of scope.

**The item layer arrives sorted.** `IGameMetadata.Hints` returns a `TileHints` per tile — the
family it groups into, the category it is filed under, and the frame set it belongs to — and
`ItemLayerBuilder` builds category → item → frame set from that. The user's own `TileMeta` wins
wherever it says anything; hints only fill blanks. A game that overrides nothing gets the flat
uncategorised layer this produced before hints existed.

Stardew reads all three off the tile id. A villager's family is the *person*, not the sheet, so
`ch-abigail`, `ch-abigail-beach` and `po-abigail` are one Abigail: the first slug segment names
the subject and whatever follows names the variant, which becomes a frame set fed by the walk
sheet and the portrait set alike. On a real import that turns 4,583 tiles into 102 items across
Buildings and Characters, with sets like beach, winter, jojamart and hospital falling out of the
file names — where before it was 259 items in one uncategorised list that the panel tried to
render at once.

**Blank slots never become tiles.** `IGameArchive.Tiles` promises slots that actually hold art,
and a fixed grid always has spares — the tail of a portrait sheet, rows a villager's animation
set does not use. `StardewArchive` drops a cell that has nothing visible in it (definitive in any
family) or that is one flat colour *and* is a cutout, since a subject-on-transparency with no
subject is padding. It deliberately does **not** apply that second rule to `Full` tiles: flat
terrain is real art, and dropping it would quietly delete water and grass from the pack. The
count is reported as `BlankCellsSkipped` rather than left silent.

**The cell is a property of the sheet.** There is no cell size worth sharing
across a game: the greatest common divisor of Stardew's sheets is 1×1, and even
16×16 halves every villager frame, quarters every portrait and cuts every big
craftable in two. So a family carries a default and individual sheets override
it — villagers 16×32 but Dwarf 16×24 and robot 35×42, portraits 64×64,
craftables 16×32, terrain 16×16, a building its whole sheet. Where no grid fits
at all the sheet is taken whole or left out; **one logical sprite must never be
split across cells**, because everything downstream treats a tile as a complete
subject to redraw.

**A sheet is one item.** `IGameMetadata.ActorFamily` returns the sheet key, so
the item layer collects all of a sheet's frames into a single item and
`ItemNamePlaceholder` names it from the asset — Abigail's 56 frames arrive as
"Abigail" with 56 frames, ready to group and generate as one subject. Stardew
needs no shipped table for this: its ids already carry their sheet, so its
provider computes every answer and declares an empty `AssetPath`, which the app
takes as "nothing to fetch".

### Tile identity and tile kind

These are separate on purpose, because they answer different questions.

**Identity** is an opaque short string the game mints — `w22`, `s53`. Nothing
outside the plugin parses it; the app carries it as a key and asks the game
whenever it needs to know anything. That is what lets `w`/`s` stay a naming
convenience rather than a concept the pipeline understands.

**Kind** (`TileKind`) is the *only* tile distinction the pipelines may make:

| Kind | Meaning | Pipeline treatment |
| --- | --- | --- |
| `Full` | fills its cell, opaque | composed flush, resampled to the target square exactly, never keyed or placed |
| `Cutout` | an object with transparency around it | composed inset over matte, content-box detected, alpha keyed, hand-placed |

Add a kind only when some stage would otherwise have to ask *which game it is*.
`SheetCell` carries its kind so `SheetSlicer` can branch without ever seeing an
id, which is why Core/Imaging has no game dependency at all.

`IGameArchive.Tiles` is a flat list of `GameTile(Id, Kind)` in the game's own
order, already filtered to slots holding art. That order is canonical: the studio
sorts an item's frames and the platter by position in it, so "engine order" costs
the game nothing beyond listing tiles in it.

`IGameMetadata` never fetches: it declares `AssetPath` (a wwwroot-relative JSON
table) and the app hands the bytes to `Load`, which keeps Core HTTP-free. A
malformed or missing table degrades to "no reference data" rather than throwing,
so the studio still works.

`GameCatalog` is the registry — a singleton in the app (so a game's loaded
reference table is shared), constructed directly by the CLIs. `Get` falls back
to the first plugin, so a workspace naming a game that is no longer installed
still opens with its art intact.

### Locating installed game data

`IGameLocator` finds copies of a game under a directory the user granted, so
nobody has to know where a storefront buried the files — on macOS they sit
inside an application bundle eight levels down, which a folder picker cannot
even select. The walk is ported from bstone's launcher
(`bstone_game_source.cpp`) and keeps its rules:

- Bounded at **10 levels** and **4096 directories**, so granting a whole drive
  gives up rather than hanging. `GameSearchResult.Exhausted` says a cap stopped
  it, and the drawer tells the user to pick a narrower folder.
- A folder holding a **marker file** (`AUDIOHED.BS6`/`.BS1`/`.VSI`) is an
  *answer, not a place to search under* — what is below it belongs to that
  game, so a mod directory never reads as a second install.
- Sub-directories are walked in sorted order, so the same grant always yields
  the same list.
- The store label (`Steam`/`GOG`/`Folder`) is read off the path, so two copies
  of one edition are tellable apart.

The art container's extension names the edition outright — `.BS6` full, `.BS1`
shareware, `.VSI` Planet Strike — which is why `DetectEdition` trusts it and
only falls back to sprite count for a renamed file.

**What could not come across:** bstone also finds installs *without* asking, via
the Windows registry, Steam's `libraryfolders.vdf` and GOG's Galaxy database. A
browser has no ambient filesystem — every byte comes from a handle the user
granted — so that half has no equivalent. The closest thing, and what the app
does, is remember the granted root in IndexedDB (`ContentSearchService`, a
read-only sibling of `WorkspaceService`) and re-scan silently on return, but
only when no game data is loaded yet: a scan is thousands of interop round
trips and is not worth doing on a session that already has its art.

### Adding a game

1. Implement `IGame` and `IGameArchive` under `Core/Games/<YourGame>/`. Reuse
   `Core/Formats` where it fits — the VSWAP container and tile codecs are shared
   by the whole Wolfenstein family (only the palette is per-game), and
   `XnbFile`/`LzxDecoder` read any XNA-built content, not just Stardew's.
   If the game's art is sprite sheets, slice in the archive and stitch in
   `PlanPack`; record the grids in `Project.SheetLayouts` so packing works
   without the game's files.
2. Optionally implement `IGameMetadata` and ship its table in
   `App/wwwroot/`.
3. Optionally implement `IGameLocator` so users need not hunt for their install
   — it only needs marker file names, art file names and the bounded walk.
4. Add the game to `GameCatalog`'s built-in list.
5. Nothing else. Sheet layout, prompt assembly, slicing, keying, placement
   tuning, packing and the whole UI already read the game through
   `StudioState.Game` / `StudioState.Edition`.

Keep `IGame.Id` stable forever — it is persisted in every `project.json`.

## Process model and the interop boundary

The app runs on a **single WASM thread**. That one constraint shapes most of the
design:

- **Pixel work lives in JavaScript.** Composing a 2048² sheet, downscaling a
  preview, stroking annotation outlines, and building the approved-frames grid
  all happen on browser canvases. `ImageCodec` is the only caller, exposing
  `ComposeSheetAsync`, `ComposePngGridAsync`, `AnnotatePngAsync`,
  `PreviewDataUrlAsync`, `ToDataUrlAsync`, `DecodePngAsync`, `EncodePngAsync`,
  `PngSizeAsync`.
- **Only small payloads cross the boundary.** Composition sends 64px source tiles
  plus placement rectangles and gets back one PNG; it never marshals the canvas.
- **C# pixel work is deliberate and chunked.** Slicing, keying and placement
  restore are genuinely CPU-bound in Core, so they run one cell at a time with
  `await Task.Delay(1)` yields and a progress status, keeping the UI responsive
  and avoiding the browser's "page unresponsive" dialog.
- **Job PNG bytes are the source of truth; pixels are lazy.** A `GenerationJob`
  holds `RawPng` plus a cached preview data URL; `Sheet` (decoded `RgbaImage`) is
  materialized only when slicing or compositing needs it, then freed.

`interop.js` also hosts the non-image glue: `getRect` (measuring the rendered
canvas so region maths is exact at any size), `copyText`, `autoSizePrompt`,
`registerSelectAllHandler`, and two File System Access blocks — the read-write
workspace (`pickWorkspace`, `restoreWorkspace`, `wsRead`/`wsWrite`/`wsList`,
`wsProbeWrite`, `wsForget`) and the read-only content search root
(`pickContentRoot`, `restoreContentRoot`, `contentList`, `contentRead`,
`contentForget`). Both remember their handle in the same IndexedDB store under
different keys, so granting one never disturbs the other.

## Installable app and updates

The studio is a PWA: `manifest.webmanifest` plus a service worker that caches the
whole app, so it installs to the dock and runs offline. Everything is already
static and client-side, so this costs nothing architecturally.

Two workers, same filename:

- `service-worker.js` — development. Never caches (net11 fingerprints framework
  assets; a cached worker would serve the previous build after every rebuild).
- `service-worker.published.js` — swapped in at publish. Caches every asset in
  `service-worker-assets.js`, which the build regenerates with a fresh version
  hash each time. **That hash changing is the entire update-detection
  mechanism.**

Neither calls `skipWaiting()` on install, on purpose. A new worker parks in
"waiting" until the user accepts it, because taking over mid-session would
reload the page — and the studio holds unsaved in-flight work (a placement
session, a queued generation). `AppUpdateService` surfaces the offer as a yellow
**Update Available: Install** button in the title bar; accepting posts
`SKIP_WAITING` and reloads once the new worker takes control, and dismissing
keeps the current version until the *next* build.

The install step is the load-bearing part, and it fails silently. It caches every
asset with the integrity hash recorded at publish time, and `cache.addAll` is
all-or-nothing — so one deployed file whose bytes no longer match its recorded
hash makes install throw, and a worker that never installs never waits, so no
update is ever offered and offline never works. Nothing surfaces: the page runs
from the network as normal. Deploying to a project Pages site does exactly this,
because `index.html`'s `<base href>` is rewritten after publish. `tools/deploy.sh`
therefore re-stamps the manifest and refuses to push a tree whose hashes do not
match; `interop.js` logs a worker that goes `redundant`, which is what a failed
install looks like from the page.

## Window controls overlay

Installed, the app asks for `display_override: ["window-controls-overlay", …]`,
which hands the whole window to the page and leaves the OS only a small rectangle
for the window buttons.

There is **one** rectangle to query, the *usable* strip — not one per control
group — so each inset comes from an edge of it: the left is where the strip
starts, and the right is whatever is left between the strip's right edge and the
window. That matters on macOS in Edge, which has controls on *both* sides (traffic
lights on the left, its own `…` menu on the right).

Geometry comes from `env(titlebar-area-*)` first: it is the purpose-built channel,
populated in an installed window and by Edge DevTools' overlay simulator, and it
updates on resize without JS. `interop.js` publishes the same rectangle from
`getTitlebarAreaRect()` as `--titlebar-h/-l` for a fallback, and sets `.wco`. The
right inset is derived in CSS only — computing it in JS against `innerWidth` mixed
coordinate spaces with the rect and came out wrong.

The `.wco` class on `<html>` gates only the *structural* changes (nowrap, drag,
zeroed vertical padding), and is set from `windowControlsOverlay.visible`, not from
the API merely existing: a browser that supports it still reports `visible: false`
in an ordinary tab. Chromium refuses to honour `app-region` outside an installed
app window, so dragging cannot be exercised in a tab even with faked geometry.

The browser paints the reserved strips in the theme colour, so `index.html` carries
`prefers-color-scheme`-scoped `theme-color` metas. Those override the manifest's
`theme_color` and, unlike it, apply on reload rather than needing a reinstall —
which manifest changes do (Edge captures the manifest at install time).

**The metas must match `.wco .topbar`'s background, which is `--panel2`, not
`--panel`.** In overlay mode the bar is deliberately a shade off the content and
carries *no* hairline divider. Two attempts to place one — `border-bottom`, then a
`box-shadow` a pixel below the box — were both eaten at the ends, and neither could
be reproduced locally because a preview tab has no real control strips. A tone
change reads across the whole width, including under the strips, and does not
depend on any single row of pixels surviving.

Overlays that would otherwise cover the bar (`.drawer`, `.drawer-backdrop`) are
inset from the top by the same height, and the bar is raised to `z-index: 45` —
above the drawer's 41 — so a panel slides *under* it rather than spilling its
shadow across it, and stays undimmed by the backdrop. The bar is the window's only
drag handle once the OS title bar is gone, so a full-height panel would both make
the window immovable and hide its controls. Raising it makes `.topbar` a stacking
context, which confines the Settings menu (`60`) and its click-catching backdrop
(`59`); both still land above the drawer, since the whole context sits at 45.

The icon is generated by `tools/make-icons.py` rather than checked in as opaque
binaries — one geometry (a 2x2 checker), rendered directly at each size rather
than downsampled from 512. Re-run it after changing the design.

## Browser capability gate

The studio is client-side end to end, so a browser missing one of its APIs is not
degraded, it is unusable — without File System Access there is no workspace, and
without a workspace there is nothing to import into. `BrowserSupport` probes for
what the code actually calls (File System Access + writable handles,
`OffscreenCanvas.convertToBlob`, `createImageBitmap`, IndexedDB; clipboard image
write is tracked but optional) and `BrowserGate` blocks the app over a scrim,
naming each absence and what it was needed for.

Detection lives in `interop.js` (browser facts); which absences are fatal and how
to describe them lives in C# (app policy). WebAssembly is deliberately not
probed — the gate runs inside the Blazor app, so its own existence proves it.

Both the shell and the gate `await BrowserSupport.EnsureCheckedAsync()` in their
own `OnInitializedAsync`, which runs the probe once and hands both the same task.
That is not incidental: the gate has no parameters, so a later `StateHasChanged`
on the shell would not re-render it (see CONTEXT.md).

## State management

There is no store, reducer or DI-scoped view models — one mutable object plus one
event:

```csharp
StudioState.OnChange += StateHasChanged;   // every pane subscribes
State.Notify();                            // fire + schedule a debounced save
```

`StudioState` owns the project, the decoded archive, selection, jobs, URL caches,
locator results, and the API keys. It also resolves the workspace's `Game` and
`Edition` on every read rather than caching them, so changing either takes effect
everywhere at once. All panes render from it and call `Notify()` after mutating
it. `Notify()` both raises `OnChange` and schedules the 1.5s debounced autosave,
which is why *forgetting* `@bind:after="State.Notify"` silently loses data (see
CONTEXT.md).

Component-local state stays local: platter selection, drag targets, lightbox
index, placement focus and the placement zoom live in their `.razor` files, not in
`StudioState`.

### Image URL caches

Tiles are shown as data URLs, cached per key with a lane suffix so the same tile
can be displayed several ways without recomputation:

| Lane | Contents |
| --- | --- |
| `\|o` | original art |
| `\|r` | display art — honours the source/redraw toggle **and** applies dark derivation |
| `\|rr` | raw redraw, ignoring the display toggle |
| `\|ra` | redraw cropped to significant bounds + pad (zoom-to-art) |
| `\|da` | display art, zoom-to-art (items grid) |
| `\|oa` | original art, zoom-to-art |

The distinction matters: `|r` goes through `GetDisplay`, which returns *originals*
when "show redraws" is off and darkens AlternateDarks — so it must never feed a
reference preview. Reference strips use `|rr`/`|ra`. Suffix matching checks longer
suffixes first (`EndsWith("|r")` also matches `|rr`). The cache clears wholesale
past ~1600 entries and refills lazily for whatever is on screen.

## Persistence

Two tiers, both inside the user-chosen workspace folder:

- **`project.json`** — the entire logical project: the target game and edition,
  items, per-tile meta, groups (including `SeamlessRuns`), per-tile version
  index, dark/lighten params, generation settings, job history, and UI state.
  Debounced-saved; flushed immediately when a settings drawer closes.
- **Files on disk** — anything large: `source/` (the imported game data verbatim,
  which is what lets a returning session rebuild without re-importing),
  `originals/`, `redraws/`, `revisions/<group>/<id>/`, `generations/` (every raw
  sheet verbatim), `jobs/<jobId>/` (keyed tiles of an in-progress placement
  session), `pack/` (rebuildable output), refs, and the two API key files (never
  in `project.json`, so the project stays shareable).

`WorkspaceService` wraps the File System Access API (`PickAsync`, `RestoreAsync`,
`HasStoredHandleAsync`, `ProbeWriteAsync`, plus read/write/list). The directory
handle is remembered in IndexedDB, so a returning session silently reconnects when
permission persists. A write probe at connect time flags read-only handles rather
than failing later.

### Save/restore cycle

```
SaveProjectToWorkspaceAsync
  └─ SyncJobHistory()          rebuilds Project.JobHistory (newest 50)
                               + Project.Ui snapshot (group, tabs, filters…)
  └─ write project.json

LoadFromWorkspaceAsync
  └─ deserialize project.json  ← names the game, so this must come first
  └─ RestoreJobHistory()       rebuild live jobs; Queued/Running → Interrupted,
                               Placing keeps its placement snapshot
  └─ re-open source/           through the project's game; a mismatch is reported,
                               not thrown (the workspace still opens)
  └─ RestoreUiState()          reopen group, tabs, items filters, redraw toggle
  └─ EnsureItemLayerAsync()   build items if none yet (every fresh import),
                              then re-assert invariants: merge duplicate
                              names, drop runs no longer contiguous
```

There are **no compatibility shims**. Only two workspaces have ever existed, so
a format change is applied to the data once and the migration deleted rather
than carried forever — that is what keeps this load path short. Archived
snapshots count as data: a stale `LastExport` manifest kept the sheet-level
seamless fallback alive long after the groups themselves had moved to runs, and
converting that one manifest is what let the fallback go.

What survives here is *not* migration but **bootstrapping and invariants**: the
item layer is derived from the tiles, so a fresh import has none until
`ItemLayerBuilder` runs, and duplicate names and broken seamless runs are
re-checked because a project file can be hand-edited.

## Sheet layout

`SheetComposer.PlanLayoutRuns(keys, tilePx, gutterPx, seamlessRuns)` is the single
source of geometry — the platter preview, the composed PNG, and the slicer all
consume the same `SheetManifest`.

Rules: sheets are always **square**; ordinary cells get a gutter on every side;
seamless run members butt edge-to-edge (X advances by exactly `tilePx`) and never
wrap mid-run — if a run doesn't fit in the remaining row, the row ghost-fills and
the run starts fresh on the next one. After a run the cursor resumes at the next
*nominal* column, so the gutters it skipped accumulate as a visible gap at the
run's end. The grid side starts at `max(ceil√n, longest run)` and grows until all
rows fit.

`PlannedLayout` returns the manifest plus the empty ghost slots, so the platter
renders the true predicted sheet rather than an approximation.

## Prompt assembly

`BuildPrompt()` produces the text; `BuildSheetMapPrompt(manifest)` is appended at
job start (so the map matches the exact sheet being sent):

```
"Redraw this sprite sheet to be upscaled."
"Style Description: {user text}"
{SheetMechanicsPrompt}                       ← hidden, non-editable mechanics
Image 1 is the sprite sheet to redraw.
Image 2..n are style references — {per-ref context}
  + "use them as context only; do not copy their subject matter…"
Image n+1 is a character reference — appearance only, never composition
Image n+2 is a grid of already-approved frames — match their look
--- sheet map ---
grid geometry guard (never re-layout/enlarge/crop/re-frame)
(row,col) ItemName — Purpose  [small object] [variant frame: match cell (r,c)]
CRITICAL strip clauses for each seamless run
Items on this sheet: …
magenta-cell clause (inset, front-facing, matte discipline)
```

Attachment images are assembled in the same order by
`BuildGenerationImagesAsync`, so the indices in the text always line up with what
the model receives. Revisions use a leaner attachment set (annotated sheet +
style refs only).

## Job engine

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Running: 5s arming elapsed
    Queued --> Cancelled: cancel (no API call, no cost)
    Running --> Ready: image returned
    Running --> Cancelled: cancel (aborts HTTP)
    Running --> Failed: error after retries
    Ready --> Running: revise marked regions
    Ready --> Placing: Next (slice + key)
    Placing --> Ready: Back
    Placing --> Done: Apply
    Queued --> Interrupted: app closed
    Running --> Interrupted: app closed
```

- **Arming** — every run waits 5s before the API call, counting down in its toast,
  so a mistaken Generate costs nothing.
- **Batching** — the versions of one Generate share a `CancellationTokenSource`
  and run strictly in series; the input sheet is composed once up front because
  the active group can change while later versions wait.
- **Concurrency** — `WaitForJobSlotAsync` polls a counter against
  `MaxConcurrentJobs`, so the setting takes effect immediately for anything still
  waiting.
- **Retry** — `GenerateWithRetryAsync` backs off 5s/15s/45s on 429/5xx/
  `RESOURCE_EXHAUSTED`/`UNAVAILABLE`/HTTP timeout, and never retries a user
  cancellation. Provider error messages are formatted `"<Provider> API <code>: …"`
  precisely so this classifier can read them.
- **Surfacing** — jobs appear as bottom-right toasts and in the jobs popup; a tab
  opens only when the user clicks one. `OpenTabs` + `ActiveJob` model the tab
  strip, and both persist.

## Slice and key pipeline

`PrepareSliceAsync` (state `Ready` → `Placing`), per cell:

1. **Locate** — map the manifest rect onto the returned sheet, then refine with
   `DetectCellBox`: bright RUNS in the projection profile, split on the dark
   gutters (only 1px gaps mend), choosing the run that overlaps the plan most —
   rows are profiled only inside the chosen columns so a diagonal neighbour
   cannot vote. Matte-backed cutouts search ±half a cell and accept up to 45%
   size / 40% centre disagreement (a real sheet drifted a row 30% oversized and
   35% off-centre; a MERGED pair of cells reads ~110% oversized and still falls
   back). Walls keep the half-gutter window and 8% gate — they must fill their
   cell exactly. Seamless members keep exact proportional horizontal cuts,
   because butted neighbours have no gutter to detect.
2. **Erode** — detected sprite boxes trim 0.4% (1–6px) on all sides, discarding
   the antialiased blend against the sheet border that would otherwise survive as
   a dark hairline.
3. **Square** — walls resample to the target square exactly. Sprite crops with
   >2% aspect skew scale *aspect-true* and centre on a square canvas padded with
   magenta matte (or transparency for pre-keyed sheets), so characters are never
   squished.
4. **Key** — `AlphaKeyer.KeyAuto` picks a strategy: transparent corners → trust
   the alpha and just suppress fringe; magenta matte detected → `KeyOutMatte`
   (despill with a signed R−B gate so purple art survives, plus warm-glow unmix
   for painted glows); otherwise border-connected flood.
5. **Seed placement** — `SpriteFootprint.ComputePlacement` produces the auto
   fit (aspect-fit into the original's significant bounds), plus the anchor and
   bounds rect the alignment commands aim at.

Each keyed tile is also written to `jobs/<jobId>/` so the tuning session survives
a refresh.

## Placement tuning

`SlicePlacement` carries a live transform (`Scale`, `OffsetX`, `OffsetY`,
`Rotation`) over a ghost of the original. The preview is pure CSS
(`left/top/width/height` percentages plus `rotate()`), and drag deltas convert to
cell fractions using the known stage size — no DOM measuring in the hot path.

`SpriteFootprint.ApplyPlacement` bakes it: a fast path (`Array.Copy`) when
rotation is zero, inverse-mapped bilinear sampling when not. Rotation is
clockwise about the placed rect's centre, matching CSS, and there's a parity test
for exactly that. Alignment uses two different anchors deliberately: centring
pins the *significant-bounds centre*, edge alignment uses the rotation-carried
AABB.

Apply writes each included tile to `redraws/`, records a `TileVersionInfo`
(including its placement) so frames can be swapped between runs later, and adds a
group revision.

## Revisions

Up to four colour-labelled sets, each with regions and its own instruction.
`RevisionTools.Annotate` strokes coloured outlines onto a copy of the sheet
(browser-side), the model returns a revised sheet, and
`RevisionTools.CompositeRegions` blends **only the marked rectangles** back over
the original. Pointer maths measures the rendered canvas rect via `getRect`, so
region coordinates stay exact regardless of how the responsive preview is sized.

## Variants (the light/dark convention, generalised)

- The game names the axis and its forms (`IGame.Variants`); a frame's
  `TileMeta.VariantOf` / `VariantId` is the whole pairing. Two facts per form drive
  every pipeline: `DerivesFromBase` and `Transform`.
- A form that derives from its base (Blake Stone `dark-derived`) has no art of its
  own: the packer runs the transform on the base's redraw with `DarkParams`, and it
  never goes on a sheet.
- A form with its own art (`dark-own`) transforms *itself* on the way out; its base
  is only the brightness reference the prompt quotes ("match its lighting").
- Because models return noise when asked to paint dark art, own-art originals are
  **lightened** with `LightenParams` on the way *into* a sheet beside their base;
  the transform then re-darkens the redraw for display and packing.
- Both transforms are tuned in the Generation drawer against real pairs pulled
  from the loaded VSWAP, previewing the live transform beside the 1993 ground
  truth.

## Packing

`IGame.PlanPack` decides what a pack contains: one `PackEntry` per file, naming
where it goes and the `PackPlacement`s that supply its pixels. A placement names
**which tile's art** (not always the tile the file is for — a derived dark is
made from its light source's), **which copy** of it (`PackSource.Redraw` or
`.Original`), what transform to apply, and optionally where it lands. A file
with one placement and no canvas simply *is* that redraw, which is every file a
one-texture-per-file game produces; a file with a canvas and many placements is
a stitched sheet. `PackComposer` turns either into an image, so the two callers
below cannot drift. Planning is pure, so the same plan drives both:

- **In the app** — the *Pack* button in the Game drawer, under "Installing a
  pack", writes `<workspace>/pack/…` straight through the workspace handle, reading redraws
  from memory and encoding each PNG in the browser. Each encode is an interop
  round trip, which yields on its own, so the UI stays responsive; the status
  line is throttled to every 25 files.
- **The CLI** — `TextureStudio.Pack <workspace> [out-dir] [--edition <id>]`
  reads `redraws/*.png` from disk and writes the same plan out.

Redraws go out as-is, AlternateDark as darken(own redraw), DerivedDark as
darken(light source's redraw). Sprites keep alpha; walls stay opaque. Tiles that
could have produced a file but had no usable art come back in
`PackPlan.SkippedTileKeys`, so a half-finished pack is visible rather than
silent. Writing is additive — existing files are overwritten, stale ones are
not removed, so a clean pack means deleting the folder first.

For Blake Stone the result is `pack/aog/{wall|sprite}_<id:08>.png`, which
bstone's hardware renderer probes inside any VFS search path — so pointing it at
the folder plus the External Textures option is the whole install story, and no
engine changes are needed. `IGame.InstallGuide` supplies those links rather than
spelled-out commands, which differ per platform and go stale here.

For Stardew Valley the result is `pack/assets/<Content path>.png` at exactly 2×,
which is what the HD Sprites mod loads. Two consequences fall out of the engine
replacing a sheet *whole*:

- **Every cell is placed, not just the redrawn ones.** A cell nobody has drawn
  yet is planned from `PackSource.Original` and enlarged by whole-number
  nearest-neighbour. Leaving it out would be a transparent hole in game rather
  than the original sprite, so a partly redrawn pack would be a broken one.
- **Only sheets with at least one redraw are written.** The mod falls back to the
  game's own art for anything the pack does not contain, so shipping untouched
  sheets would cost megabytes to change nothing.

The grids needed to stitch are recorded at import into `Project.SheetLayouts`,
because packing has to work from `project.json` alone — the CLI never opens the
game's files, and a workspace outlives the install it came from.

Content Patcher would be the more obvious target, and it cannot do this job:
Stardew indexes sheets by base-resolution rectangles, so a 2× sheet handed to it
draws the wrong quarter of every sprite. Scaling that indexing is precisely what
HD Sprites exists for.

## UI composition

- **Styling is one file, `wwwroot/css/app.css`, and it owns its own reset.** No CSS
  framework: Bootstrap was linked but every one of the 271 class tokens used across
  the .razor files was the app's own, so only its reboot was in play and the top of
  app.css was largely written to fight it. Both were removed together. The layers,
  top to bottom, are the reset, the `:root` token block, then the control
  primitives, compounds, surfaces and shell.
- **`app.css` is ordered by what it styles.** Twenty named sections — reset,
  tokens, type, buttons, fields, shell, tabs, and so on down to motion — each
  holding every rule for that thing and only that thing. It used to be ordered by
  when each round was written, which meant a control's rules were scattered and
  the same selector was redefined in three places. A dark-scheme block is filed by
  what it overrides, not by being an `@media`: the one that repoints `:root` sits
  with the tokens, the ones that repaint a control sit at the END of that
  control's section, because a media query carries no specificity and hoisting it
  above its target hands the win back to the light value. `tools/css_equivalent.py`
  is what keeps this honest when rules move.

- **Everything visual resolves through a token.** Colour, ink, status, region
  identity, stacking and elevation each have one list in `:root`, restated per
  scheme only where the value genuinely differs. Two tokens are mirrors rather
  than sources — the chevron's fill and the title-bar colour are baked into a
  data-URI and into `index.html`'s `theme-color` metas respectively, neither of
  which can read a variable. The chevron URI itself is a token (`--chevron-img`),
  so the dropdown and the combobox share one copy per scheme.

- **Shell** (`Home.razor`) — topbar (update pill, Preview toggle, Settings cog),
  up to three collapsible columns left of the main pane, statusbar
  (game chip, workspace split button, busy ring, Jobs button with status pills),
  and the drawer host (Game / Model API / Style / Generation / Application). The
  game chip shows the workspace's game and edition and opens the Game drawer.
- **The three columns widen as you drill in**, each opening the next:
  **Category** (the sidebar) → **Item** (`InspectorPane.razor`) → **Set**
  (`SetPane.razor`). The Item column shows the item's identity — hero image,
  name, category, animation toggle, description — then one horizontally
  scrolling row of frames per set, so an item's whole structure is legible at a
  glance without opening anything. The Set column is the detail view for one row:
  name, kind, description, and a per-frame label. It is titled by the open set's
  kind rather than carrying a fixed name.
  - **References are the first row and behave as a fixed set**, deliberately.
    They get the same row treatment and the same third-column view, minus the
    fields that would be meaningless for them (name, kind, description) — a bag
    of reference images does not depict anything. What they do get is ordering,
    removal and a label each.
  - **Description and References collapse behind `+ Description` / `+ Reference`**
    when empty, so an item that uses neither shows neither. The flags are keyed
    by item id, not booleans, or opening a second item would inherit the first
    one's disclosure state.
  - **A paired frame is drawn stacked inside its base's cell**, never as a cell of
    its own. That is the whole of "travels together": there is one position, one
    drag and one set membership, so the two forms cannot be separated by any
    gesture. Pairing lives in the Set column's frames grid: a lone frame in flight
    shows a ⇵ badge on every cell it could pair with (only mid-drag, and only when
    the game has an axis to pair on), and a drop there opens the form chooser
    inline above the grid — or pairs at once when the axis has one form. The
    right-click menu pairs the other selected frame to the right-clicked base and
    unpairs whatever hangs off it. The fourth column stacks base and forms at one
    size.
  - **The item's own row carries a kind and labels**, so an item whose frames need
    no name never has to become a set to get them. The kind sits inline on the row
    rather than in the third column, because opening a column to set one field on
    a grouping that has no name is the ceremony this removes.
  - **Each column has its own Edit**, because they edit different things: the Item
    column's reveals a set row's drag handle and delete, the Set column's reveals
    a frame's handle and ×. One shared flag would put handles in a column the
    user was not editing, so `SetEditMode` and `FrameEditMode` are separate and
    both reset when the selection changes.
  - **Two drags share the set rows and never collide**, because each starts from
    somewhere different: a frame drags from its image, a set only from the handle
    Edit reveals. Whichever is in flight decides what a drop means — dropping on a
    frame inserts *at* that position, dropping on the row appends, and dropping on
    the unassigned row takes the frame out of its set. That row therefore appears
    while a frame is in flight even when empty, since it is the only way out.
  - A cell stops the drop bubbling so it can insert at a position rather than
    append, which would make the strip a dead zone for a dragged *set*; the cell
    hands those back to the row instead.
- **Job card** (`JobCard.razor`) — one job, drawn one way. Both the jobs list
  (`JobsPanel`) and the bottom-right toasts (`JobToasts`) render this component,
  so a job looks identical floating above the Jobs button and settled in the list.
  Three columns: status glyph, group + run number + status text, one action
  (Cancel while running, dismiss once finished). The hosts differ only in what
  dismiss means, passed as a parameter.
- **Main pane** (`GroupPane.razor`) — a tab strip whose first tab is always the
  group grid; each opened job gets a closable tab, fully decoupled from the group
  selection. The tab strip is the pane's title bar, aligned with the sidebar's
  section header; with no tabs open the group toolbar takes that role instead
  (`.pane-header.as-title-bar`). Error banners render at the top of this pane.
- **Progress reporting** — progress belongs where the user is waiting for it, not
  in a banner: a blocking overlay for a workspace load (`StudioState.LoadingStep`),
  an inline bar with a cancel in the Pack row (`PackProgress` / `CancelPack`), and
  job cards for generation. `SetStatus` only raises a banner for errors; there is
  no message-text classification any more.
- **Group grid (platter)** — absolutely positioned from the layout manifest, so it
  is a true miniature of the sheet that will be sent. Joined runs render as a
  single flex strip; ghost cells show the remaining capacity.
- **Results views** — "Review & Revise" (revision sets, region marking) and
  "Adjust & Apply" (placement grid, per-frame controls, inline help).

## Extension points

- **Add a game** — see [The game layer](#adding-a-game).
- **Add a model provider** — implement a client in `Core/Generation`, register it
  in `Program.cs`, add a key property + workspace key file in `StudioState`,
  route it in `GenerateWithRetryAsync`, and extend `ThinkingLevelsFor` /
  `DefaultThinkingFor` so the Effort control filters correctly. Format API errors
  as `"<Provider> API <code>: <body>"` so retry classification keeps working.
- **Add a persisted setting** — put it on `GenerationSettings` (project-wide) or
  `UiState` (session/UI). If it goes on `UiState`, carry it through the
  `SyncJobHistory` rebuild or it will silently reset on the next save.
- **Add a prompt clause** — hidden mechanics belong in `SheetMechanicsPrompt` or
  `BuildSheetMapPrompt`, never in the user-editable style description.
- **Add pixel work** — if it touches more than a few tiles, put it in
  `interop.js` and expose it through `ImageCodec`; if it must be C#, chunk it
  with yields and a progress status.
