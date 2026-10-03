# Project Context

## Overview

`retro-texture-studio` is a Blazor WebAssembly app for AI-redrawing the wall and
sprite art of retro games, producing hi-res external texture packs for their
source ports. Textures are genuinely *redrawn* — composed into sprite sheets, sent
to an image model with rich per-cell context, then sliced, alpha-keyed,
hand-placed and packed — not batch-upscaled.

**Games are plugins** (`Core/Games/IGame`). Two ship today: **Blake Stone**
(Aliens of Gold full/shareware, Planet Strike) targeting the
[BStone](https://github.com/bibendovsky/bstone) source port, and **Stardew
Valley** (1.6) targeting the [HD Sprites](https://www.nexusmods.com/stardewvalley/mods/49679)
SMAPI mod. Each workspace picks its game and edition; everything downstream of
tile decoding is game-agnostic.

The two are deliberately opposite in shape, which is what keeps the abstraction
honest: Blake Stone is one texture per file at both ends, Stardew is sprite
sheets at both ends — sliced into tiles on import and stitched back on pack.

- Repo: <https://github.com/AdamCoulterOz/retro-texture-studio> (public, GPL-2.0-or-later)
- Live: <https://adamcoulteroz.github.io/retro-texture-studio/> (published from `gh-pages`)
- Listed as project 04 on <https://adamcoulteroz.github.io/>
- Renamed from `bstone-texture-studio` when the game abstraction landed. GitHub
  redirects the old repo URL; the old **Pages** URL does not, and now 404s. The
  sibling `adamcoulteroz.github.io` repo carries the project-04 row, structured
  data, keywords and sitemap entry — all four moved with the rename.

Everything runs client-side. The workspace is a local folder chosen via the File
System Access API; generation calls go straight from the browser to the model
provider with the user's own key.

### The pipeline end to end

1. **Choose the game** for the workspace (*Settings → Game*, or the topbar chip),
   then **import** its data. Grant a folder to search and the game's locator
   finds installed copies inside it — including in macOS application bundles —
   or pick the file yourself (`VSWAP.BS6`/`.BS1`/`.VSI` for Blake Stone; Stardew
   needs the folder, since its art is hundreds of XNBs). All tiles eager-decode
   into `originals/`.
2. **Curate** items/frames (names, purposes, roles, categories, prompt aliases).
3. **Group** tiles into sheets; optionally **join** contiguous cells into seamless
   runs (murals that must flow across cell edges).
4. **Generate** — the group composes into one square sheet PNG with a generated
   prompt (style description, style refs, character ref, approved-frames grid,
   per-cell map) and goes to the model. Cells are sized from each tile's grid
   footprint times the project's upscale factor, so a 1×2 sprite stays 1×2.
5. **Review & Revise** — mark coloured regions on the result, describe changes per
   set, re-run region revisions composited back into the marked areas only.
6. **Adjust & Apply** — every cell is sliced and alpha-keyed, then each sprite is
   hand-positioned (move/scale/rotate/align) over a ghost of its original before
   baking. Any tile can be unticked to keep its existing art.
7. **Pack** — the *Pack* button in the Game drawer, under "Installing a pack",
   writes `<workspace>/pack/…` in
   whatever layout the game asks for (Blake Stone:
   `pack/aog/{wall|sprite}_<id:08>.png`, mapped from `w`/`s` ids; Stardew:
   `pack/assets/<Content path>.png`, whole sheets stitched at 2×);
   `TextureStudio.Pack <workspace>` does
   the same from the CLI. Point the source port or loader mod at that folder —
   the Game drawer links to its download and its own mod-loading docs.

Status at time of writing: ~939 Blake Stone textures packed and played in-game for
hours. The remaining content gap is non-Goldfire bosses and menus (menus are a
different engine system, out of scope for external textures).

## Key Files

| Path | Role |
| --- | --- |
| `src/TextureStudio.Core/` | Pure logic, no UI. Game plugins, sheet compose/slice, alpha keying, dark generation, model clients. |
| `src/TextureStudio.Core/Games/` | `IGame` / `IGameArchive` / `IGameMetadata` / `IGameLocator` / `IDirectoryTree`, plus `GameTile`, `GameEdition`, `PackPlan` and `GameCatalog` — everything a source game dictates. See ARCHITECTURE.md for the member-by-member map. |
| `src/TextureStudio.Core/Games/BlakeStone/` | One of two shipped plugins: `BlakeStoneGame` (editions, pairing, pack plan, install links), `BlakeStoneTiles` (the only place `w`/`s` ids mean anything), `VswapArchive`, `BlakeStonePalette`, `BlakeStoneMetadata`, `BlakeStoneLocator`. Ported from bstone, hence GPL. |
| `src/TextureStudio.Core/Games/StardewValley/` | The sheet-slicing plugin: `StardewGame` (catalogue wiring, 2× stitched pack plan, import groups, HD Sprites links), `StardewSheets` (which Content assets are sliced, **on what grid**, and the import groups — the only place tile ids mean anything), `StardewArchive` (slices XNBs into tiles, one-sheet decode cache), `StardewMetadata` (names and frame labels computed from ids, and the family key that collapses a sheet into one item), `StardewLocator`. |
| `src/TextureStudio.App/Services/ContentSearchService.cs` | The read-only folder granted for the locator to search — an `IDirectoryTree` over a second File System Access handle, remembered separately from the workspace. |
| `src/TextureStudio.App/wwwroot/{manifest.webmanifest,service-worker.js,service-worker.published.js}` | PWA install + offline cache. Dev worker never caches but *does* wait, so the update flow is exercisable locally. |
| `src/TextureStudio.App/Services/AppUpdateService.cs` | Watches for a waiting service worker and offers the title-bar update button. |
| `tools/make-icons.py` | Generates every icon size plus `favicon.svg` from one geometry. Re-run after changing it: `python3 tools/make-icons.py src/TextureStudio.App/wwwroot`. |
| `tools/deploy.sh` | **The only way to deploy.** Publish → base-href rewrite → re-stamp → verify → force-push `gh-pages`. |
| `tools/sw_manifest.py` | Re-stamps `service-worker-assets.js` for files the deploy edits, and (`--verify`) refuses a tree whose hashes would make the worker's install throw. |
| `tools/css_equivalent.py` | **Run before landing any CSS move.** Answers whether two stylesheets are the same cascade — no declaration lost, no order-critical pair flipped. Reordering CSS changes rendering; a text diff of a reordered file cannot tell you that. |
| `src/TextureStudio.App/Services/BrowserSupport.cs` + `Pages/BrowserGate.razor` | The capability gate: which browser APIs the studio requires, and the blocking overlay shown when one is absent. |
| `src/TextureStudio.Core/Formats/` | VSWAP container + wall/sprite codecs (the whole Wolfenstein family shares them), plus `XnbFile` and `LzxDecoder` — XNA's compiled-content container and its compression, which any XNA/MonoGame game needs. Outside any one plugin for that reason. |
| `src/TextureStudio.Core/Imaging/PackComposer.cs` | Renders one `PackEntry` — a lone redraw, or a sheet stitched from many placements — so the CLI and the browser pack identically. Whole-multiple enlargement is nearest-neighbour, never bilinear. |
| `src/TextureStudio.Core/Imaging/SheetComposer.cs` | `PlanLayoutRuns` — the layout planner, packing `TileUnits` footprints on a unit grid. Seamless runs butt edge-to-edge and never wrap; placement is monotonic so the sheet's reading order matches the prompt's cell list; the grid stays square. `FitInto` scales art aspect-true and centres it. Returns `PlannedLayout{Manifest, Ghosts, Side}`. |
| `src/TextureStudio.Core/Imaging/SheetSlicer.cs` | Cuts a returned sheet back into tiles: content-box detection with proportional fallback, per-cell seamless handling, sprite-box erosion, aspect-true sprite tiles on matte. |
| `src/TextureStudio.Core/Imaging/AlphaKeyer.cs` | `KeyAuto` — alpha-trust for pre-keyed cells, magenta matte key with despill + warm-glow unmix, else border flood. |
| `src/TextureStudio.Core/Imaging/SpriteFootprint.cs` | `SpritePlacement` record + `ComputePlacement`/`ApplyPlacement`/`Normalize` — the placement-tuning maths. |
| `src/TextureStudio.Core/Generation/GeminiImageClient.cs` | Gemini image API (`thinkingLevel`, `topP`, defensive response parsing). |
| `src/TextureStudio.Core/Generation/OpenAiImageClient.cs` | OpenAI GPT Image API (`/v1/images/edits` with reference inputs, quality parameter). |
| `src/TextureStudio.Core/Model/ProjectModel.cs` | `Project` and everything persisted in `project.json`. |
| `src/TextureStudio.App/Services/StudioState.cs` | ~3k lines: the single app state object. Game/edition resolution, prompt building, job lifecycle, slicing orchestration, URL caches, workspace I/O, persistence. |
| `src/TextureStudio.App/Pages/GroupPane.razor` | The main area: tabs, group grid (platter), results views, placement tuning. The busiest UI file. |
| `src/TextureStudio.App/Pages/Home.razor` | Shell: topbar, settings drawers, sidebar/props columns, statusbar. |
| `src/TextureStudio.App/Pages/{TileGridPane,InspectorPane,JobsPanel,JobToasts,StudioLightbox}.razor` | Items grid, properties, jobs list, toasts, shared lightbox (style refs only — frames use the fourth column). |
| `src/TextureStudio.App/Pages/FramePane.razor` | Fourth column: the focused frame large, join-aware, nothing else. |
| `src/TextureStudio.App/Pages/Icon{Add,Dismiss,Chevron}.razor` | Shared Fluent icon components. |
| `src/TextureStudio.App/wwwroot/js/interop.js` | All pixel work that must not run in C# (`composeSheet`, `composePngGrid`, `pngPreviewDataUrl`, `annotatePng`, `imageSize`, `copyText`, `autoSizePrompt`), plus two File System Access blocks: the read-write workspace (`ws*`) and the read-only content search root (`content*`). |
| `src/TextureStudio.Pack/` | CLI: workspace → mod dir, from the game's `PlanPack`. `pack <workspace> [out-dir] [--edition <id>]`. |
| `src/TextureStudio.Rekey/` | CLI: re-slice archived generations against `project.json` manifests. Game-agnostic — it only touches workspace files. |
| `tests/TextureStudio.Core.Tests/` | 49 tests. The real-data archive test skips when game data is absent (`BSTONE_VSWAP` env override); the locator tests run against an in-memory `IDirectoryTree`. `StardewTests` builds an uncompressed XNB by hand (no game data may be committed, and nothing here can produce an LZX stream); its slice/stitch round trip needs a real install and skips without one (`STARDEW_CONTENT`). |

### Workspace layout (user data, not in this repo)

```
<workspace>/
  project.json          # the whole project: game+edition, items, meta, groups, versions, jobs, UI state
  source/               # the imported game data, verbatim
  originals/            # decoded source tiles
  redraws/              # applied redraw PNGs
  revisions/<group>/<id>/   # per-accepted-slice tile snapshots
  generations/          # every raw sheet that ever entered the app, verbatim
  jobs/<jobId>/         # keyed tiles of an in-progress placement session
  refs/, style-refs/    # character and style reference images
  gemini-api-key.txt    # NEVER commit
  openai-api-key.txt    # NEVER commit
  pack/                 # Pack output (rebuildable)
```

The author's local data root is `../../../../RetroTextureStudio`. The primary Blake
Stone workspace is
`../../../../RetroTextureStudio/Workspaces/BlakeStone/bstone-textures`; its isolated
tooling-test copy is
`../../../../RetroTextureStudio/Workspaces/BlakeStone/bstone-textures-test`. Refresh
the test copy from the local data root using the command documented in its
`CONTEXT.md`. **Both contain API keys** — never add them to a repo, and never fire
real generations from automated tests. The distinct Stardew Valley workspaces
live under `../../../../RetroTextureStudio/Workspaces/StardewValley`.

## Build + Deploy Pipeline

### Local development

```bash
dotnet build src/TextureStudio.App
dotnet test tests/TextureStudio.Core.Tests
```

Dev server: preview name `texture-studio` (`.claude/launch.json` in this repo),
always on **port 5610** — `launchSettings.json` says 5034, so the launch config
passes `--urls http://localhost:5610` explicitly.

The launch config runs **`dotnet watch`**, not `dotnet run`: it rebuilds and
hot-reloads C#/Razor in-process and serves changed static assets immediately.

> **Do not run `dotnet build` while `dotnet watch` is running.** net11 fingerprints
> framework assets (`dotnet.<hash>.js`); an out-of-band build re-fingerprints them
> underneath the running server, the served `index.html` then points at a file that
> 404s, and Blazor never boots — a blank page that looks like a code error and is
> not. Let watch do the building; if it happens anyway, restart the server. Never
> switch ports — the File System Access workspace handle is origin-scoped to
> `localhost:5610`.

> **The browser's HTTP cache outlives a reload.** `location.reload()` re-serves
> cached CSS/JS even when the server has new bytes. `studioInterop._refillHttpCache()`
> re-fetches the document and its same-origin assets with `cache: "reload"`, which
> is what the Update button's no-worker path now does.

> **The installed app can serve frozen CSS and JS for days without a single
> error.** Razor deltas arrive over watch's websocket, so markup keeps updating
> and the loop *looks* healthy while every static asset comes from a stale cache
> keyed by exact URL. The tell is that `fetch('/css/app.css?x=' + Date.now())`
> returns the new bytes — a query string misses the cache — while the `<link>`
> requesting the bare path gets the old ones. Clear it from the app's own console
> (a different browser profile from the preview pane, with its own registration
> and Cache Storage):
>
> ```js
> for (const r of await navigator.serviceWorker.getRegistrations()) await r.unregister();
> for (const k of await caches.keys()) await caches.delete(k);
> location.reload();
> ```
>
> This cost most of a session: CSS edits were landing correctly and being read
> back correctly from the server the whole time.

**Live CSS reload.** `interop.js` runs a dev-only watcher (localhost origins only)
that polls `css/app.css?live=<ts>`, hashes the body, and on a change swaps the
`<link>` for one with a fresh query string. CSS then applies **without a reload**,
so the open workspace, selection and scroll position survive. It logs
`[live-css] watching …` on start and one line per swap. If those lines are absent,
the running `interop.js` is itself stale — see the cache note above.

The app is used in Edge/Chrome (File System Access API required). The embedded
preview pane refuses FS Access writes on restored handles.

### Deploying to GitHub Pages

No CI yet (the net11 preview SDK is awkward in Actions), but the recipe is a
script — do not hand-roll it:

```bash
tools/deploy.sh "what changed (short sha)"
```

It publishes, rewrites the base href, re-stamps `service-worker-assets.js`,
writes `.nojekyll` and `404.html`, drops `.br`/`.gz` (Pages won't
content-negotiate), verifies every asset against the manifest, force-pushes
`gh-pages`, and waits for the Pages build. GitHub's CDN can still serve the old
files for a few minutes after that.

> **Why it is a script.** The base href rewrite happens *after* publish, which
> invalidates the integrity hash the service worker holds for `index.html`. Its
> install caches every asset with `integrity`, and `cache.addAll` is
> all-or-nothing, so install throws — and a worker that never installs never
> waits, so the update button never appears and offline never works. It is
> completely silent; the app keeps running from the network. Two deploys shipped
> that way. `tools/sw_manifest.py` re-stamps and then verifies, and the verify
> pass aborts the deploy rather than publishing a broken worker.

> The base href **must** match the repo name — a mismatch serves an index that
> cannot find its own assets. This bit once already: the rename moved the Pages
> URL (GitHub redirects renamed *repos*, not their Pages) and the published build
> kept the old base href until it was redeployed.

## Domain Model

- **Game → Edition.** A workspace targets one `Project.GameId` (the `IGame`
  plugin) and one `Project.EditionId` (empty = detected from the archive). The
  game owns tile decoding, the light/dark convention, the mod-dir layout and the
  engine reference table; nothing downstream of decoding knows which game it is.
- **Category → Item → Frame set → Frame → Variant.** `TileItem` owns
  Name/Category/Description/IsAnimation/FramesKind, an ordered list of frame keys,
  its `FrameSets` and its `References`; per-frame `TileMeta` holds Label (the
  differentiator only, once called Purpose), its variant pairing, and prompt alias.
- **Variants** are the same subject in another form, and they are the game's
  concept, not the model's. A frame with `VariantOf`/`VariantId` set hangs off
  another frame: it appears in no ordered list, is never dragged or assigned by
  itself, and travels with its base everywhere. One cell, one position, both
  forms of the art.
- **The pipelines know only the mechanism**: a frame's art can come from another
  frame's, and a transform can run on the way out. Which forms exist, what they
  are called and which transform each implies is `IGame.Variants`. A game that
  declares no axis has no variants and never shows the pairing affordance.
- **This replaced a five-value `PairRole`** whose taxonomy was Wolf3D's, not
  tiles' in general — that engine draws north/south wall faces from one texture
  and east/west from a darker one, so the format ships wall art in pairs. Doom
  fakes the same effect with sector light levels and has none. Of the five values,
  `Unique` was read by nothing (665 tiles carried it), `Unclassified` was a
  sentinel, `Light` only meant "something may point at me", and the two dark
  values reduced to the two facts above.
- **An item's own frames are a grouping already.** They carry `FramesKind` and
  per-frame labels without a `FrameSet` around them, because the item supplies
  the name a set would. Three crate finishes are one item with three frames, not
  three sets of one frame and not a set whose name repeats the item's. **Naming
  is what promotes a grouping to a set.**
- **Frame sets** (`FrameSet`) are the semantic grouping *inside* an item: a name,
  a `FrameSetKind` (Action / Variant / Join), a description, and an ordered slice
  of the item's frame keys. A frame belongs to at most one set, so membership is
  the key's presence in exactly one `TileKeys` list and nothing else records it.
  Kind is a statement about what the frames are *to each other* — a motion, an
  alternative, or panels of one continuous image — never a layout instruction,
  and never a property of the item: an item can hold an Action set and three
  single-frame Variant sets at once.
- **Frame sets are not `TileGroup`s.** Groups are sheets, a packing concern; sets
  are meaning, independent of how anything is laid out. A Join set says three
  frames form one picture; it does not say they will be rendered butted together.
- **Reference images** (`ItemReference`) hang off the item, ordered and each
  labelled. `File` is always a workspace-relative path under `refs/` — references
  are **imported into the workspace on attach, never linked to a path elsewhere
  on disk**, since the workspace has to stay self-contained and portable.
- **Tile ids** are opaque short strings minted by the game — `w22`, `s53`. Only
  the plugin knows what the characters mean; everything else treats them as keys
  and asks `IGame` for anything it needs. Ids are the game's to mint and to change; there is no
  compatibility layer, so a change to the scheme is a migration to plan.
- **Tile kinds** (`TileKind.Full` / `TileKind.Cutout`) are the only tile
  distinction the pipelines make: fills-its-cell-and-opaque versus
  object-with-transparency. Walls and sprites are a *Blake Stone* concept and
  live entirely in its plugin.
- **Groups** (`TileGroup`) are sheets: ordered `TileKeys` plus `SeamlessRuns`
  (each an ordered *contiguous* slice of TileKeys rendered butted together).
- **Jobs** (`GenerationJob`) are generate/import/revise runs with states
  `Queued → Running → Ready → Placing → Done`, plus `Failed`,
  `Cancelled`, `Interrupted`. Persisted to `Project.JobHistory` (newest first,
  cap 50).
- **Versions**: every applied slice records a `TileVersionInfo` per tile, so
  frames can be cherry-picked across runs independently.
- **Dark model**: all redraws are drawn light. A variant that derives from its
  base = darken(base's redraw). A variant with its own art = darken(that art);
  its base is a brightness *reference* only. Derived variants never go on
  sheets. `LightenParams` brightens own-art variant originals *into* sheets so the
  model redraws them as light art (dark inputs come back as noise). Which tiles
  pair by default is the *game's* call (`IGame.DefaultLightSource`); Blake Stone
  pairs odd walls to their even sibling.

## Current Decisions

### PWA and updates

- **Updates are offered, never taken automatically.** Accepting reloads the page,
  and the studio holds unsaved in-flight work. A new worker waits until the user
  says yes; neither worker calls `skipWaiting()` on install.
- The **dev worker waits too**, deliberately. It does not cache (that would serve
  stale builds), but if it activated immediately the update flow would be
  impossible to exercise before it reached users.
- A new build is detected by `service-worker-assets.js`'s version hash changing,
  which makes `service-worker.js` byte-different. Nothing else triggers it — the
  browser compares only the worker script's bytes, so the version stamp the build
  injects as a leading comment is what carries every asset change into it.
- **A failed install is silent and looks exactly like "no update available".**
  Install caches every asset with its recorded `integrity` hash and `cache.addAll`
  is all-or-nothing, so one post-publish edit breaks it completely. Deploy only
  via `tools/deploy.sh`, which re-stamps and verifies. If the button ever stops
  appearing, check that first, before the app code.
- Detection does not wait on the browser's schedule: `interop.js` checks
  immediately on registration, on `visibilitychange`, and on `UPDATE_POLL_MS`, and
  it picks up a worker already `installing` or `waiting` when it attaches — the
  `updatefound` event can fire during `register()`, before the listener exists.
- **`UPDATE_POLL_MS` is currently 15s, deliberately low** while the update path is
  being exercised by hand. Pages serves with `max-age=600`, so a deploy can take ten
  minutes to become visible and a long poll on top of that reads as "it never
  arrived". 10 minutes is the sensible resting value.
- Registration passes **`updateViaCache: "none"`**. The default (`"imports"`) keeps
  the main script off the HTTP cache but allows imported ones from it — and the
  import here is `service-worker-assets.js`, holding every integrity hash. A fresh
  main script plus a cached manifest means every changed asset's hash is wrong and
  install throws, silently. Note this only takes effect from the build *after* the
  one a client is running, since it is set at registration time.
- Manifest URLs are all **relative** (`start_url: "./"`), because the app is
  served at `/` in dev and `/retro-texture-studio/` in production.
- The **update flow does work in the embedded browser pane** — a waiting worker,
  the Install click, the `SKIP_WAITING` handover and the reload were all verified
  there. (An earlier note here claimed the pane virtualised service workers and
  made this untestable; that was wrong, and it is why the flow went unverified
  for so long.) What the pane *cannot* show is `app-region` dragging, which
  Chromium only honours in an installed app window.

### Window controls overlay

- The reserved rectangle is **queried, never assumed** — window buttons are on the
  left on macOS and the right on Windows, so `interop.js` publishes
  `--titlebar-h/-l/-r` from `getTitlebarAreaRect()` and re-reads on
  `geometrychange`.
- `.wco` on `<html>` comes from `windowControlsOverlay.visible`, not from the API
  existing: a supporting browser still reports `false` in an ordinary tab, where
  the topbar must keep its normal flow height.
- Controls inside the bar need `app-region: no-drag` or the drag region eats the
  click.
- **The bar's background and `<meta name="theme-color">` are one setting in two
  files.** The browser paints the overlay strips at either end in the theme
  colour, and a page cannot read that value back, so `.topbar` has to name the
  same literal. Dark is `#262a31` in both `app.css` and `index.html`; they drifted
  apart once when the palette moved to neutral tokens and the strips showed as
  blocks. (Light is still mismatched: meta `#e9ebef` against a `--panel2` bar.)
- **Overriding `.topbar` needs `:root.wco .topbar` named explicitly**, and needs
  to sit *after* it in the file. The two selectors have equal specificity, so
  source order decides, and a bare `.topbar` rule (0,1,0) loses to the WCO one
  (0,2,0) outright — which means an override can look completely inert in the
  installed window while working fine in a tab.

### Legacy and migrations

- **Migrations are one-shot, not permanent.** All known workspaces are local and
  enumerable, so a format change is applied to every retained workspace with
  affected data and the migration is then deleted. Carrying compatibility code
  for data nobody has is cost without benefit.
- Deleting one has a checklist: convert **every affected retained workspace**
  (the CLIs migrate in memory only — packing converts nothing), confirm on disk,
  and deal with any `.bak` files, which otherwise restore into ids matching no
  art.
- **Archived snapshots are data too.** Groups had long since moved to
  `SeamlessRuns`, but one group's `LastExport` manifest still carried the old
  sheet-level seamless flag — migrations only ever rewrote live fields, never the
  snapshot. That single manifest kept the slicer's fallback alive. Check
  `LastExport` and `JobHistory[].Manifest` when retiring a format, not just the
  live model.
- `ItemLayerBuilder` is **not** a migration despite its history — items are
  derived from tiles, so it runs on every fresh import. Same for
  `ReconcileDuplicateItems` and `ValidateRuns`: invariants, not compatibility.
- `TileMeta.LegacyRole` / `LegacyLightSourceKey` convert the five-value role into
  a pairing, once per workspace. The role was written as an **int**, never a
  string — nothing ever configured a string enum converter — so the shim reads
  numbers: 2 and 3 become variants, and 0/1/4 said only "not paired". In
  `bstone-textures` that converts 73 of 1016 tiles and drops 665 `Unique` marks
  that no code ever read. The conversion lives in `StudioState.MigrateVariants`
  rather than the model, because resolving a missing partner needs the game.
- Two more set-only shims read older keys and are due for deletion once every
  retained workspace with legacy data is converted: `TileItem.LegacyReferenceFiles`
  (bare paths → `References`) and `TileMeta.LegacyPurpose` (`"Purpose"` → `Label`). Set-only
  properties deserialise without ever being written back, so the old key
  disappears on the next save.
- `NormaliseItems` runs on load and repairs nulls in every new field. This is not
  belt-and-braces: **hot reload adds a field to objects that already exist**, so
  its initialiser never runs, the field arrives `null`, and the auto-save writes
  that null into `project.json` where it outlives the session. Any new
  collection or string on the item model needs a line here.

### Games

- **The Items panel does not split by kind.** Kinds drive the pipeline, not
  browsing, so there is one item list in the game's tile order and one flat
  category dropdown. A game whose tiles need different handling expresses that
  as a `TileKind`, never as a UI tab.
- **One game per workspace, and it locks once there is content.** Tile ids mean
  different things in different games, so `SetGame` refuses once anything is
  imported or curated. Changing game = new workspace.
- `IGame.Id` is persisted in every `project.json` — **never** change a shipped
  one. `Project.GameId` defaults to `"blake-stone"` precisely so pre-plugin
  projects, which have no such field, land on the game they were made with; a
  test asserts the two literals agree.
- Edition is stored empty by default and *detected*; pinning it is a user
  override, not the norm. Importing a located copy whose edition contradicts a
  manual pin drops the pin — the file is the better witness.
- `Core/Formats` (VSWAP container + tile codecs) stays outside the plugin
  because the whole Wolfenstein family shares it; only the **palette** is game
  data, so it lives in `Games/BlakeStone/`.
- Core must stay HTTP-free, so `IGameMetadata` declares an `AssetPath` and the
  app feeds it bytes. Reference data failing to load is never fatal — lookups go
  null and the studio keeps working.
- **The locator only searches what the user granted.** bstone's launcher also
  finds installs unprompted (registry, Steam `libraryfolders.vdf`, GOG Galaxy
  sqlite); none of that exists in a browser, so only the "search under a folder
  the user chose" half was ported. The granted root is remembered in IndexedDB
  and re-scanned silently on load — but *only* when no game data is loaded yet,
  because a scan is up to 4096 interop round trips.
- The search root is a **second, read-only** handle, never the workspace: it
  points at Applications or a Steam library, which must not be written to.
- Edition comes from the art file's extension (`.BS6`/`.BS1`/`.VSI`), not from
  the archive's contents. Sprite count is only the fallback for a renamed file.
- **Packing is planned, not performed, by the game.** `PlanPack` returns a file
  list; the app and the CLI each read art and write bytes their own way. That is
  the only reason one packer can serve both a browser and a console app. The
  pixel work they share lives in `PackComposer`, so stitching cannot drift
  between them.
- **A game's art may be one file or several hundred.** `OpenArchive` takes a list
  of `GameAssetFile`, and the game names what it wants via `AssetPathsFor` — the
  caller does the reading, because Core has no filesystem. Handing a
  folder-shaped game a single file is refused with a message pointing at the
  folder route; that failure is load-bearing, not an edge case.
- **Sheet games slice on import and stitch on pack.** Everything between those
  two points sees plain tiles. The grids are recorded into `Project.SheetLayouts`
  at import because the Pack CLI only ever has `project.json`.
- **A stitched sheet is replaced whole, so it must be complete.** Cells with no
  redraw are packed from the original, enlarged nearest-neighbour. Bilinear
  would blur exactly the tiles the user has not got to yet, which would read as
  the tool smearing their game rather than as a placeholder.
- **Stardew's catalogue is hand-written and deliberately partial.**
  `StardewSheets` names its terrain sheets one at a time rather than sweeping
  `Content/Maps`, because 16×16 granularity over all 77 of them is ~87,000 tiles
  and import decodes and mirrors every tile. The seven named sheets plus
  characters, portraits and buildings come to ~15,600. Adding a sheet is one
  line; the cost of that line is written next to it.
- **A tile carries its shape, and resolution is a factor.** `GameTile.Units` is a
  footprint on the game's own grid (`IGame.UnitPixels`: Blake Stone 64, Stardew
  16), so a villager frame is 1×2 and a barn 7×8. `GenerationSettings.UpscaleFactor`
  multiplies the unit rather than naming a cell size, because one sheet can hold a
  16px tile and a 112px building and "512px cells" would mean different things to
  each.
- **One resolution input; the rest is derived.** The factor says what the workspace
  should end up with. What a sheet is *generated* at comes from what the model can
  actually return (`ModelOutputSizes.MaxEdge` → `GeneratedFactorFor`), and the
  slicer resamples between them — which is what the old Generated/Target pair did
  by hand. Equal factors, the normal case, resample not at all.
- **There is a desktop build: Electron around the unchanged web app (`desktop/`).**
  Electron because the studio needs Chromium (File System Access, OffscreenCanvas,
  `corner-shape`), which it ships. `desktop/main.js` serves the published wwwroot
  on a FIXED `http://127.0.0.1:5640` (a web origin keeps saved workspace handles,
  recent projects and the ChatGPT host id across launches; it is also the only host
  OpenAI's sign-in accepts), adds the `Access-Control-Allow-Origin` header OpenAI
  omits on successful ChatGPT-plan responses (the browser build gets "Failed to
  fetch" without it), and sends the ChatGPT sign-in to the DEFAULT BROWSER — macOS
  only offers iCloud Keychain passkeys to Apple-entitled browsers, so they never
  appear inside Electron, and signing the app cannot change that. OpenAI redirects
  the browser to the shell's own 127.0.0.1 server, which answers it and hands the
  callback straight into the studio window. macOS packaging is set for hardened
  runtime (`entitlements.mac.plist`) and signs with "Developer ID Application:
  Adam Coulter (8S8KDFR38A)" as bundle `au.adamcoulter.texturestudio`.
  `npm run dist:mac` notarises through the keychain profile `AC_NOTARY`
  (created once by the owner with `xcrun notarytool store-credentials`).
  `npm start` in `desktop/` publishes and launches; `npm run dist` packages
  (unsigned until a signing identity is configured). Route 2 — Blazor Hybrid,
  native .NET instead of WebAssembly — is deferred, not rejected.
- **OpenAI requests can run on a ChatGPT plan instead of the API key.** "Sign in
  with ChatGPT" (Settings → Model API) is OAuth code + PKCE as a public client
  (`ChatGptPlanAuth`), offered ONLY when the studio is served from
  `http://127.0.0.1` at the root, because OpenAI accepts no other callback than
  `http://127.0.0.1:{port}/auth/callback` — not localhost, not Pages. The callback
  lands in a new tab (`Pages/ChatGptCallback.razor`), which hands the URL to the
  studio tab through localStorage; the studio tab validates state, exchanges the
  code and saves the rotating credential to `chatgpt-plan.json` in the workspace
  (never project.json). The per-browser `ext_agent_host_id` lives in localStorage.
  The ID token's claims are checked, not its signature (direct TLS from the token
  endpoint; no RSA verify in browser .NET). OpenAI's plan preview EXCLUDES image
  generation, so OpenAI image jobs fail on the plan; it serves text through the
  Responses API (`ChatGptPlanClient`, `AskChatGptPlanAsync`) — the base for the
  sprite organising and naming assists. Plan rules: `store:false`, `stream:true`,
  input as an array, no temperature/top_p/max_output_tokens, no system items.
- **The model roster is what the providers currently ship.** OpenAI: the 2.5
  generation (`gpt-image-2.5-sunburst` for edit precision, `-flare` for speed),
  then `gpt-image-2` and older; the 2.5 ids alone take quality `xhigh` and `max`
  above `high`. Google: Nano Banana Pro, Nano Banana 2 and 2 Lite.
  `gemini-2.5-flash-image` left the picker when Google deprecated it; a
  workspace still set to it keeps it selectable.
- **A paid image request fails loudly at five minutes and is never re-sent after
  a timeout.** `StudioState.ProviderRequestTimeout` (the owner's floor: at least
  five minutes) bounds each attempt; the provider may still bill an abandoned
  request, so a timeout ends the job with an explicit error. Only replies the
  provider does not bill (429, 5xx) are retried, and each retry is shown on the
  running card (`RetryNote`) as well as the banner. The shared `HttpClient` has
  no blanket timeout; the .NET default 100s once silently re-sent slow runs.
- **Models are told a precise size where they take one.** `ModelOutputSizes` holds
  the per-provider rules: gpt-image-2 and the 2.5 generation (`sunburst`, `flare`,
  which OpenAI documents with identical limits) take any 16px multiple ≤3840 per edge AND
  inside a 655,360–8,294,400 pixel budget (the API 400s a 592×592 sheet as "below
  the minimum pixel budget", and 3840² is over the top of it — the true square
  ceiling is 2880²). Sheets outside the window are scaled as one onto it, small
  ones UP, and the slicer maps the reply back. Gemini takes a tier (512/1K/2K/4K)
  plus one of fourteen aspect ratios and gets the nearest — with the ratio
  actually sent, since without it a non-square sheet returns square and every
  cell lands wrong.
- **A Gemini tier is a pixel budget, not a long-edge cap.** 1K is 1024² at 1:1 but
  1344×768 at 16:9 — about a megapixel either way. Reading it as a long-edge limit
  under-asked by a third on wide sheets. Ratio is picked before tier: a wrong ratio
  squashes every sprite, a small tier only costs rescalable detail.
- **Units round up; pixels do not.** A sprite that is not a whole number of units
  (Stardew's 16×24 Dwarf in a 1×2 box) is centred with the remainder as padding,
  never stretched — in both the C# composer and `interop.js`. Stretching would
  redraw the game wrong in a way that only shows up in-engine.
- **Sheet placement is monotonic.** The prompt lists cells in order and tells the
  model to leave each where it is, so a small tile is never backfilled into an
  earlier gap. Where every tile is 1×1 the packer reproduces the old square grid
  exactly, and a test pins that so Blake Stone's layout cannot move.
- **Cell size belongs to the sheet, not the game.** There is no useful size
  shared across a game's sheets: the greatest common divisor here is 1×1, and
  even 16×16 halves every villager frame, quarters every portrait and cuts every
  big craftable in two. Families carry a default and `CellOverrides` names the
  sheets that differ. **Splitting one logical sprite across cells is the thing
  slicing must never do** — a sheet with no grid that fits is left out
  (`TileSheets/furniture`) or taken whole (`Buildings/*`, `Characters/Grandpa`).
- **Cell sizes are read off the art, and that is a weakness, not a method.**
  Slicing is exact once a size is known — it round-trips byte for byte — but
  nothing in a sheet says what the size *is*: sprites are packed edge to edge with
  no gutters or header, so 64×120 fits 16×24, 32×24 and 16×30 equally well. The
  game sets it per entity in its own C#, from `Data/Characters`'s `Size` for
  villagers and hardcoded for everything else.
- **The divisibility check only rejects impossible sizes, never merely wrong
  ones.** `Characters/Junimo` is 128×128 of 16×16 forest spirits; it divides
  perfectly by the family's 16×32, so nothing complained while every tile held two
  Junimos stacked. Found by scanning every cell for a transparent band across its
  middle — one sheet out of 268, but that scan only catches the stacked-with-a-gap
  case, so it bounds the problem rather than closing it. Reading
  `Data/Characters.Size` would close it for villagers; nothing in Content covers
  Junimo, Crow or Bear at all.
- **Row bands hold the sheets no uniform grid can.** The shadow-figure sheet
  (`asldkfjsquaskutanfsldk`) stacks a 48px walk band over an 80px band; on the
  family's 16×32 rows, a walker's FEET and a big form's HEAD land in the same
  tile — and horizontal joins can never reassemble a vertical split.
  `RowBandOverrides` gives such a sheet per-row heights ([48, 80] there;
  [32, 32, 40, 56] for KrobusRaven — ravens, hat-Krobus, witches, banner), each
  measured from the art's own empty row gaps and verified by rendering the
  lines onto the sheet. The archive slices each row at its own height (units
  from the band), `SheetLayout.RowBands` rides through `TargetOf`, and every
  wide sprite becomes side-by-side halves in ONE row — the shape joins rebuild.
- **Naming and grouping come from the id, not a table.** `StardewMetadata`
  implements `IGameMetadata` with an empty `AssetPath` — a provider that computes
  its answers has nothing to fetch, and the app skips the round trip. Its
  `ActorFamily` returns the sheet key, which is what makes all 56 of Abigail's
  frames arrive as one item called "Abigail" rather than 56 one-frame items.
- **Import groups are the user's dial on import size.** `IGame.ImportGroups` is
  empty for a game whose art arrives in one piece, so no picker is shown; Stardew
  offers its four families with their tile counts, because that count is what the
  user is actually deciding about. `Project.ImportGroups` **empty means all** —
  which is why unticking the last group is refused rather than stored, since
  empty cannot also mean none.
- **Nothing is claimed about Stardew asset versions.** `KnownAssetVersions` is
  empty on purpose: one VSWAP is a whole game and can be named by SHA-1, but
  Stardew's art is hundreds of files that move independently across point
  releases, so any table would be a claim the plugin cannot back.
- **LZX came from libmspack's semantics, not MonoGame's decoder.** MonoGame's
  `LzxDecoder.cs` is the obvious thing to paste in and is Ms-PL, which is not
  GPL-compatible. libmspack is LGPL-2.1, which this repo's GPL-2.0-or-later may
  absorb. There is a comment at the top of the file saying so, because the
  tempting mistake is a copy-paste away.
- Install steps are **links, not commands** (`InstallGuide`). Spelled-out command
  lines differ per platform and rot here; the port's own docs do not. The README
  anchors are section-numbered, so re-check them when bumping a port version.

### UI conventions for sprite art

- **Every frame renders in its own aspect.** `StudioState.AspectStyle(key)` pins an
  element to the tile's native art ratio (falling back to its grid footprint before
  originals decode), and every sprite view uses it — item cells, frame strips, the
  inspector hero, set rows, approved-ref thumbs, seamless-run cells, placement
  thumbnails and the placement stage. Strip thumbnails keep a constant **height**
  and take their width from the aspect, so rows stay even while a 1×2 walk frame
  reads as the tall thing it is. Never reintroduce a fixed square box for tile art.
- **Adjust & Apply is a workbench: one editor, one picker.** The editor shows the
  focused frame at stage size; the thumbnail grid beside it owns selection (click
  replaces, ctrl/cmd toggles, shift ranges, All/One buttons). Every edit — drag,
  nudge, scale, rotation, align, match, reset, and the include toggle — applies to
  **every selected frame**, which is how a walk cycle is adjusted as one thing.
  The selection is never empty, so the editor always has a frame. Tab steps
  through the selection when it holds more than one frame, otherwise through all.
- **The stage is the tile's shape.** Pointer maths converts px→cell fractions per
  axis (width from `--stage`, height from the aspect), so drags stay exact on
  non-square tiles.

### Generating

- **A frame set owns its redraw sheet — and sheets are the only groups.** Every
  set row (and the spare row) carries a sheet button that opens the set's sheet
  as a panel: underneath it is still a `TileGroup` (the whole pipeline runs on
  groups), but there is no group dropdown and no way to name or create one — the
  sheet header only ever shows the open sheet as a closable chip, or a hint
  pointing at the item column. Keys refresh from the owning set every open;
  legacy named sheets are adopted by name on first open, so no twins linger;
  ownerless empty groups are swept on load (ones still carrying revisions are
  kept for adoption). Generation is the sheet's own Generate press.
- **An item has one primary frame — its portrait.** Right-click any frame in the
  set column's grid → "Make primary frame" (`TileItem.PrimaryKey`; the gesture is
  singular even over a multi-selection). A ★ marks it in the grid, it fronts the
  item's card in place of frame zero (animations keep cycling), and it travels
  with every generation as the subject's definitive appearance.
- **A join can be a GRID — the double join.** `FrameJoin.Columns` (0 = flat
  legacy) makes Keys row-major rows×cols; `Cols`/`Rows` derive the shape, so a
  horizontal run is one row and a vertical run one column of the same model. The
  packer butts grid members on BOTH axes and stamps every run member with its
  lead key (`SheetCell.RunLead`) — ComposeGroups follows the stamp, because
  geometry cannot tell a grid's second row from a flush neighbour (pre-RunLead
  manifests keep the geometric walk). `StitchGrid` = rows stitched then stacked;
  bakes split row-bands-then-columns; join URL cache keys carry `g{cols}`.
  Authoring: select equal-width horizontal runs and join above/below (or
  equal-height vertical runs left/right) — the merged cell wears ⊞; un-join
  dissolves the grid to singles.
- **Variants replace `PairRole`, and the pairing lives in the frames grid.** The
  game declares the axis (`IGame.Variants`): Blake Stone's lighting has
  `dark-derived` (computed from the base, never generated) and `dark-own` (its own
  art, drawn light, darkened on pack); Stardew declares none, so the affordance
  never appears. `TileMeta.VariantOf`/`VariantId` is the whole pairing — a variant
  holds no position of its own: it renders stacked in its base's grid cell, travels
  with the base through sets, joins and moves, and `SetFrames`/`UnassignedFrames`
  never list it. Gestures: drag one frame onto another cell's ⇵ badge, or select
  two, right-click the base and pick "Pair … to this frame" with its form; "Unpair"
  sits on the base's menu. Sheets: derived variants stay off (they are computed at
  pack), own-art variants ride beside their base lightened, and the CELLS line
  tells the model to match the base's lighting. Legacy `Role`/`LightSourceKey`
  (ints and strings on disk — no enum converter was ever configured) migrate once
  on load in `StudioState.MigrateVariants`.
- **The prompt is five labelled sections, and joins never leak into it.**
  Upscale line, STYLE, SUBJECT (item + description + each set on the sheet with
  its kind as intent), IMAGES (numbered, mirroring the attachment order
  exactly), SHEET RULES (layout, magenta, faithfulness — each rule once), then
  CELLS: one line per VISUAL cell in reading order, numbered — a joined run is
  one cell, exactly as the composed sheet shows it, with no coordinates, no
  unit sizes and no join vocabulary for the model to miscount. A cell's label
  is its first member's explicit alias/label, else the lead's placeholder;
  own-art variant notes reference cells by their new numbers.
- **Generations know what the author wrote.** The sheet-map prompt's item lines
  carry the item description ("About this subject: …"), and each frame set with
  cells on the sheet gets its own line — name, kind spelled out as intent
  ("an action — steps of one motion in order" / variants / joined panels), its
  cells by (row,col), and its description. Frame labels were already per-cell.
- **Identity references attach per item on the sheet.** After the style refs and
  the legacy per-group character ref: the item's primary frame (its redraw when
  one exists — the HD art is the better likeness, else the original), then every
  `TileItem.References` image with its label woven into the prompt. `ItemsOn` /
  `PrimaryFrameOf` are the single source both `BuildPrompt` and
  `BuildGenerationImagesAsync` walk, so attachment indexes always agree.
- **The sheet is a three-step workflow, and each bar says which step it is.**
  The layout platter is "Layout · step 1 of 3", a pending result's bar is
  "Review & Revise · step 2 of 3", placement is "Adjust & Apply · step 3 of 3" —
  the steps only ever appear in that order under one open sheet.
- **The item column's sets are cards on a grid, the library's grammar.** Each
  set (and Unassigned) is one still card — its first frame at its footprint,
  capped 2×2 — that opens the set on click and takes dropped frames from the
  set column's grid. Reordering keeps the Edit-mode drag handle. The strips are
  gone; frames are dragged FROM the set column's grid, never from cards.
- **The redraw sheet lives in the set column, behind a segmented control.**
  [Frames | Sheet] at the column's top: Sheet opens (or adopts) the owned
  redraw sheet via the same OpenFrameSheet, rendered by `SheetPanel` — the
  whole Layout step (platter, joins, refs, prompt, Generate) extracted from the
  main window, which is now ONLY for jobs (empty-state hint when none is open).
  Switching sets returns the segment to Frames.
- **The − / + in columns 2 and 3 zoom only their grids.** Column 2's resizes
  set-card cells (`SetCardPx`), column 3's the frame grid (`FrameGridPx`,
  `--fgrid-cell`). The top-level previews never zoom: the item hero is pinned
  at the old zoom's minimum (144px), the Action preview at its fixed 96px.
- **Every frame list in the set column is one filing grid.** The spare frames
  and every named set render through the same `FrameGrid` fragment: a selectable
  grid — click, ⇧ range, ⌘ toggle — whose selection moves as one payload three
  ways: dragged onto any set row in the item column, right-click → "Create set
  from N frames" (which opens the new set ready to name), or right-click →
  "Move to" any other set (plus "Unassigned" when a set is showing; the showing
  set is never its own target). All of it lands in `AssignFrames`/
  `CreateSetFromFrames` — one edit, one notify, whatever the count. Labels stay
  editable under each thumb.
- **Order edits are drops, not an edit mode.** Inside a set the grid's cells are
  drop targets — dropping the dragged selection on a cell inserts there, and a
  "move to end" tail appears while a drag is live — which replaced the
  handle-row reorder entirely. Only references still have an Edit mode; the
  spare view accepts drops but ignores position, because spare order is just
  item order.
- **Manual slice exists for sheets the automatic slicer cannot read.** "Manual"
  on a Ready sheet opens the cut editor: lines seeded at the planned cell edges
  (drag onto the real edges, + col/+ row adds one in the widest gap, alt-click
  removes), an eyedropper naming extra key colours (magenta starts present; a
  grey box the model drew around the matte is the canonical second colour), and
  a dropdown per grid cell saying which frame it is — unmapped cells (gutter
  slivers) are not cut. Slice keys with `AlphaKeyer.KeyManual` (matte key for
  magenta-family colours, border flood for the rest, transparent pixels
  traversable) and lands in the ordinary Adjust & Apply — downstream, nothing
  knows the cuts were hand-made.
- **Applying does not end the adjustment session.** The keyed frames were
  always archived under `jobs/<id>/`; apply now snapshots the transforms too,
  and clicking an applied job in the rail reopens Adjust & Apply. Re-applying
  mints a fresh revision. The workbench also carries a per-frame **trim**
  (pixels erased — never cropped, which would shift the transforms' frame of
  reference — from each edge, for ghosted box edges the keyer leaves).
- **The inset is undone automatically at Adjust & Apply.** Sprites are composed
  inset into matte (`pad = max(4, W/10)` per side) so edges survive the model.
  Content matching (`ComputePlacement`) undoes that implicitly — except when the
  original fills >85% of its cell, where it declines and used to leave the sprite
  at the inset size (a 16px frame at two thirds). The auto placement now defaults
  to the analytic inverse — scale `(W+2·pad)/W`, offsets cancelling the pad — so
  full-cell sprites land at native size, and Reset returns there.

### Performance (WASM is single-threaded)

- **Tile art reaches the DOM as blob object URLs, never data URLs.** A data URL
  parks the whole PNG as base64 in a DOM attribute and hauls the encoded bytes
  back through interop to build it; a blob stays browser-side and the attribute
  is ~50 chars. Whoever drops a URL must revoke it (`ImageCodec.RevokeUrlsAsync`)
  — eviction, invalidation and the wholesale resets all do, because a forgotten
  blob string leaks its pixels.
- **A restore decodes nothing up front.** Data loaded back out of the workspace
  is tagged `GameDataRoute.Workspace`: the source mirror is not re-written (the
  bytes were just read from `source/` itself), and when `originals/` already
  holds every tile the eager decode-all pass is skipped entirely — tiles decode
  lazily on first sight through the archive's one-sheet cache, so boot is
  seconds and the cost lands where art is actually shown. An incomplete mirror
  (an interrupted import) still falls through to the full decode-and-write pass
  and heals itself.
- **dragover never enters .NET.** The browser fires dragover continuously under
  the cursor; marshaling each one into interpreted WASM (and re-rendering for a
  highlight) floods the event queue until the drop lands ~10 seconds late. A JS
  delegate in interop.js owns allow-drop and the `.drop-indicator` highlight for
  every drop target; Blazor keeps only dragstart (payload) and drop (the one
  event that matters). Drags are recognised by a `data-dnd` attribute on their
  source elements, so OS file drags keep the browser's default behaviour.
- **The archive keeps a 4-sheet LRU of decoded textures.** Lazy per-tile access
  arrives interleaved across a screenful of sheets — a portrait row, a character
  row, a spare grid — and the old single-slot cache paid a full LZX decode on
  every flip between them. Four decoded sheets is a screenful; the app's own
  per-tile `_originals` cache takes over from there.
- **Nothing animates except the open Action set.** The library and item preview
  are still images (the primary frame when chosen, else frame zero): the old
  animation timers re-rendered whole panes and demanded fresh frame URLs on
  every tick, which is what "really laggy" was. The one cycling preview sits at
  the top of the set column and ticks only while an Action set is open. Library
  cards span their sprite's grid footprint (`grid-column/row: span`, dense flow,
  capped at 2×2) instead of squishing into one cell, and they show the FULL
  frame — never the art-box crop, whose per-sprite zoom made the grid read as
  noise.
- **URL building is a single sequential pump, and it batches: one interop call
  builds a 24-tile stride** (8-wide concurrent encodes browser-side). The
  per-call marshal-and-hop was most of the pump's time, not the encoding.
  Misses queue (`QueueUrl`); one loop drains them, notifying every 16 with a
  yield. The old fire-and-forget-per-miss launched ~2,000 concurrent encodes for
  one terrain platter and drowned the WASM thread in its own completions.
- **Eviction is oldest-half at 6,000 entries, never a wholesale clear.** The old
  cap (clear everything past 1,600) was smaller than one terrain platter's cell
  count, so every fill wiped the cache, everything re-missed, and the tab
  thrashed forever — that was the "import crashes the browser".
- **Workspace writes are batched, never per-file.** A File System Access write is
  ~100ms of ceremony (`getFileHandle` → `createWritable` → `close`); per-file, a
  Stardew import's 15k originals measured **four hours**. `wsWriteFiles` /
  `wsWriteTiles` take a batch per interop call, resolve the directory handle once
  and run 16 writers in parallel — measured at ~40 tiles/s, a ~6-minute import.
  `wsWriteTiles` also encodes JS-side, so tile pixels cross interop once and no
  PNG bytes come back.
- **Chrome throttles occluded tabs hard.** With the window covered, the same
  import crawled at ~9/s and stalled in bursts — timers clamp under occlusion.
  Keep the tab visible during an import; there is nothing the app can do about it.
- **Grids are lazy end to end**: `loading="lazy" decoding="async"` on tile imgs,
  `content-visibility: auto` on item cells, placement thumbs and platter cells,
  so offscreen art costs neither decode nor paint.

- **No multi-megapixel C# loops or big buffer marshals on hot paths.** Compose,
  preview, annotate, and grid building all happen browser-side in `interop.js`;
  only 64px source tiles cross the interop boundary.
- Long C# work (slicing, keying, placement restore) is **chunked** with
  `await Task.Delay(1)` between cells plus a progress status.
- **Never schedule an autosave from a render-loop hook.** Serializing
  `project.json` is a main-thread stall; saves are scheduled only from real edit
  events. (This caused a multi-second placement freeze once.)
- Heavy background writes (placement art persistence) wait ~3s for the UI to
  settle, then yield ~30ms between files.

### Blazor / Razor

- Project-data bindings need `@bind:after="State.Notify"` (textareas also
  `@bind:event="oninput"`). Plain `@bind` never notifies, so nothing ever saves.
- Drawers flush `project.json` immediately on close; otherwise a 1.5s debounce.
- Inside an `@if` block after markup you're in code context — plain `var x = …;`,
  not `@{ }` (RZ1010).
- Nested interpolated strings with quotes inside an attribute expression break
  the parser — hoist to a local.
- `RenderFragment` icon fields (`private static readonly RenderFragment X = @<svg…>;`)
  compile fine in `@code`.
- `Project.Ui` is **replaced wholesale** on every save — any new user-preference
  field on `UiState` must be carried over explicitly in `SyncJobHistory`.
- Razor HTML-encodes the result of an `@(…)` expression, so put the *literal*
  character in the C# string: `@("<workspace>")` renders `<workspace>`, while
  `@("&lt;workspace&gt;")` renders the entity text verbatim.
- **A parameterless child component will not re-render because its parent
  called `StateHasChanged`.** With no parameters there is nothing to diff, so a
  child rendering off injected service state stays frozen at whatever that state
  was on first render. Either give the child a parameter, subscribe it to an
  event (as every pane does with `State.OnChange`), or — for a one-shot answer —
  have the child `await` the same shared task in its own `OnInitializedAsync`.
  `BrowserSupport.EnsureCheckedAsync` exists for exactly that: the shell and the
  gate both await one probe, and neither has to render before the other.

### CSS

- Declaration order matters: a later rule of equal specificity wins. Use compound
  selectors (`.platter-cell.abs-cell`) for overrides, and remember that a class
  alone does not inherit a compound-scoped rule.
- Icon `<svg>`s inside flex buttons need `flex: none`; icon-only buttons need
  `padding: 0` or the glyph gets crushed.
- Standard control height across the app is **28px**; dismiss buttons are square.
- **Focus: `:focus-visible` for buttons, a `.kbd` class for fields.** No ring ever
  appears from a mouse click, which is what the old blanket `outline: none` was
  protecting — but it also left keyboard use with no visible position anywhere.
  `:focus-visible` is "would keystrokes go here", so a clicked *field* matches it
  immediately; a clicked *button* does not, which is the case it was designed for.
  So buttons and `[tabindex]` targets use it directly, and fields gate on
  `:root.kbd`, set by `interop.js` at the first Tab and cleared on any
  `pointerdown`. Do not put a ring back on plain `:focus`.
- **Drop feedback is one token and one geometry**: `inset` shadows in `--accent`,
  rows on the top edge and strip cells on the leading edge. Inset because it
  cannot reflow the target as the cursor crosses it; `--accent` because this is
  selection feedback, not a call to action. `--cta` is identical in light and only
  parts company in dark, which is how a split survived being written.
- **The design system lives in `:root`.** Surfaces (`--bg`/`--panel`, `--panel2`,
  `--edge`), ink (`--ink`, `--ink-body`), controls (`--btn-rest/-hover/-active/
  -fg/-fg-strong/-outline`), fields (`--field`), the semantic colours (`--cta`,
  `--danger-*`, `--warn-*`), status (`--st-*`), regions (`--block-*`), stacking
  (`--z-*`) and elevation (`--e-*`). Every value has a light and a dark entry;
  nothing hardcodes a hex outside that block.
- **Ink is written twice and aliased everywhere else.** `--ink` and `--ink-body`
  are the only place those two hexes appear; `--label-setting-ink`,
  `--label-field-ink` and `--st-cancelled` alias them. There used to be three
  spellings per role — `--text`/`--dim` as well — which is twelve literals for
  four values, each pair kept in step by hand. `--text` and `--dim` are retired;
  do not reintroduce them. An alias is still re-pointable the day a role should
  diverge, it just cannot drift there by accident.
- **Two tokens are mirrors, not sources.** `--chevron-ink` and `--titlebar-fill`
  name values that are baked as literals somewhere CSS cannot reach — inside the
  chevron data-URI (a `url()` SVG is a separate resource and cannot read a
  variable) and in `index.html`'s two `theme-color` metas (the browser paints the
  overlay strips before any CSS exists). Change the token and its twin together.
  A variable cannot be read from *inside* a URI but it can hold one, so the
  chevron artwork itself is `--chevron-img`, written once per scheme and pointed
  at by both `select` and `input[list]`.
- `--cta` is **not** `--accent`. A link needs a light blue to read as text on dark;
  a filled button needs a deep one to carry white. `--accent` at `#4f9dde` gives
  white text 2.9:1, `--cta` gives 4.7:1.
- **Labels are two roles, not one style.** A *setting* label is the subject of its
  row and keeps the heading scale and heading ink (`--label-setting` +
  `--label-setting-ink`); a *field* label only names the box beneath it, so it is
  regular, 13px and in body ink (`--label-field` + `--label-field-ink`). The field
  size is deliberately its own value rather than `--h3-size`: a field label is not
  a heading, and tying it to that scale moved every label whenever headings moved.
- **Every label takes its type from one of two selector lists** near the base
  `label` rule, and nowhere else. Adding a label means joining a list. The
  declaration used to be copied to each site, and the site that got missed
  rendered bold against the rest — a silent failure, which is why the fix is the
  list rather than the token.
- Corners are `border-radius` **plus** `corner-shape: superellipse(1.6)`. A radius
  of 0 leaves nothing to reshape, so any override that drops the radius silently
  drops the squircle too.
- **A border follows `corner-shape`; a box-shadow's spread does not.** Rings drawn
  with `box-shadow: 0 0 0 Npx` render as rounded rects around squircle fills. Use a
  transparent border at rest and colour it for the active state.
- Job status has one palette — the `--st-*` list — read by `.job` cards,
  `.main-tab` tabs (both via `--job-ink`) and the `.pill-*` counts alike, with the
  card fill derived as `color-mix(--job-ink 16%, --panel)`. The cards and the pills
  were two independent lists before, under a comment claiming they matched, and
  three of five had drifted. Where they disagreed the value with the better
  contrast under white won, because a pill is a fill behind white numerals and card
  ink is not — except for done, where the card's `--ok` was the better of the two.
- `input[type="checkbox"]` is a **switch**, drawn on the input itself
  (`appearance: none`, `::after` as the thumb). The shared `input` rule's
  `min-height: 28px` has to be undone with `min-height: 0`.
- The main pane's top row is a title bar aligned with the sidebar's `h5`: shared
  geometry in `.main-tabs, .pane-header.as-title-bar`, negative margins cancelling
  `.pane`'s padding. Height is derived from the 28px control height, not pinned.
- Joined runs render as **one flex strip** (`.run-strip` with `.run-cell` children
  at `aspect-ratio: 1`) — a single box partitions exactly, so no sub-pixel seams
  and no stretched art. Never re-solve seams with image bleed/stretch.
- `.badge` is `position: absolute` — it exists to overlay grid tiles. A new badge
  used as inline text must say `position: static`, or it renders on top of its
  neighbour instead of beside it. It also spells out `display`, `font-weight`,
  `text-align` and `white-space`, which used to arrive from Bootstrap's `.badge`
  by name collision.
- **There is no CSS framework.** Bootstrap was linked but unused — zero of the 271
  class tokens in the .razor files were its — and only its reboot was doing
  anything. The app owns its reset now, at the top of `app.css`. `box-sizing:
  border-box` is the load-bearing line: several rules note that they set it
  "explicit rather than assumed", and they were only redundant because the reboot
  set it globally.
- `.drawer-body label` is a full-width stacked field, so a `.file-button` label
  in a drawer stretches into a bar unless it opts out
  (`.drawer-body label.file-button` restores `inline-flex` + row).
- **The stacking order is a token ladder**, `--z-drawer-back` (40) through
  `--z-gate` (91), and it is the only place layering is decided. Menus and the
  jobs popup share `--z-menu`; the lightbox sits above them, which used to be
  undefined because both were literal 60 and DOM order broke the tie. Toasts sit
  above the jobs popup on purpose, which is why the popup hides them rather than
  fighting the z-index. Values below 40 stay plain numbers — that is local
  stacking inside one pane, not an app layer.
- **Elevation is four steps** (`--e-1`..`--e-4`, plus `--e-drawer` for the one
  shadow thrown sideways) with alpha rising as the layer does. It did not before:
  nine unrelated recipes had the loading card above the lightbox in the stack but
  casting a lighter shadow.

### Prompting

- Implementation details never leak into user-editable prompt fields. Mechanics
  live in the hidden `SheetMechanicsPrompt`; `MigrateStylePrompt` strips legacy
  seeded text on load.
- The prompt enumerates attachments by index (sheet, style refs in order,
  character ref, approved-frames grid) with a per-image clause, and always
  injects "use them as context only; do not copy their subject matter…" directly
  after the last style ref.
- Sprite cells compose over magenta `#FF00FF` and are **inset** (~8% margin per
  side) so the input demonstrates the framing we want back.
- A **joined cutout run composes as ONE sprite**: members are stitched on a
  shared baseline (`SheetComposer.StitchRun`) and the whole run matted and
  inset once, across the run's full rectangle. Matting each member separately
  put a band of magenta through the middle of every joined bear — the Bear's
  32px frames arrive as two 16×32 halves under the ch- family default, and
  joining them is how a whole bear exists at all. `SheetComposer.ComposeGroups`
  is the shared regrouping both the compose path and tests read.
- Seamless strips get a CRITICAL clause forbidding splitting, gutters, dividers
  and re-spacing. (Models do sometimes re-space a butted strip into discrete
  cells anyway — see Open Questions.)
- Prompt aliases (`GenerationAlias` on item and frame) substitute for
  Name/Purpose in prompts only, to dodge safety filters on gore/fluid terms.
  Curated metadata is never touched.

### Jobs

- Every run **arms for 5 seconds** before the API call, with a countdown toast and
  a free cancel — cancelling inside the window costs nothing. Cancel also aborts
  in-flight calls.
- Versions in one Generate run go **strictly in series** (rate limits); the sheet
  is composed once up front. `MaxConcurrentJobs` (1–5, default 1) gates
  cross-job concurrency via a polled slot.
- Transient failures (429, 5xx, `RESOURCE_EXHAUSTED`, `UNAVAILABLE`, HTTP
  timeouts) retry with 5s/15s/45s backoff; user cancellation never retries.
- Starting a job does **not** open a tab — the toast or jobs-list click does.

### Providers

- Gemini and OpenAI both selectable in the Model API drawer; each has its own key
  file in the workspace. `OpenAiImageClient.IsOpenAiModel` routes by model id
  prefix (`gpt-image*`).
- The **Effort** control maps to Gemini's `thinkingLevel` and OpenAI's `quality`;
  available levels are filtered per model.
- OpenAI has no top-p, so multi-version takes are labelled "take n" rather than
  by top-p.
- GPT Image models require OpenAI **organization verification** (done for this
  account).

## Open Questions / Ambiguities

- **Models sometimes split joined strips.** Diagnosed on a real sheet: the model
  re-spaced a butted 3-cell run into discrete cells with its own ~20px
  background gutters, compressing the last member to preserve the strip's total
  span — so the slicer's butted cuts landed on separators. The prompt is now
  hardened against this; a slicer-side adaptation (detecting the model's own
  separators) was built and **deliberately reverted** — the slicer stays
  manifest-true. If the prompt proves insufficient, revisit with the owner.
- **Not yet exercised against a live API**: the OpenAI provider, the
  serial/cancel/retry paths under real rate limits, and the lighten round-trip
  quality for own-art variant frames.
- **Not yet exercised with a real workspace**: placement resume after refresh,
  session restore (group/tabs/filters), job numbering and banners at scale, and
  the in-app **Pack** button at full size — its plan is verified byte-for-byte
  against the CLI, but ~939 canvas PNG encodes in one browser pass has only ever
  been reasoned about, never timed. If it drags, the fix is the established one:
  chunk harder and report progress.
- **UI automation stops at the directory picker, not at the door.** The FS Access
  picker is a native dialog nothing can drive, so anything workspace-gated
  (import, pack, generate) still cannot be driven end to end. Everything *else*
  is automatable: panes, drawers, menus and state transitions drive fine, and a
  service whose only dependency is interop can be exercised by overriding the
  `studioInterop` function from the console — which is how the locator's search,
  results and edition detection were verified against a fake directory tree
  without granting anything. A dev-only escape hatch (in-memory import, or a
  `?demo` flag opening a bundled read-only workspace) would close the remaining
  gap; that's a product change and needs the owner's call.
- **Stardew Valley has not been run in the browser yet.** Core is verified against
  a real 1.6 install — 1,019 textures decoded, 15,573 tiles sliced from 268
  sheets with none skipped, slice/stitch round-tripping byte-for-byte — and the
  whole solution builds and tests green. What has *not* been exercised is the
  Blazor side of it: granting a folder, walking ~3,550 entries over interop, and
  decoding plus mirroring the tiles in one import. That last number is the risk;
  Blake Stone's largest import is ~939. If it drags, the fix is the established
  one — chunk harder, report progress — and the import picker is the user's own
  dial, since world tilesheets alone are 10,708 of the 15,573.
- **HD Sprites' 1.6 support is unverified.** Nexus blocks fetching, so the mod's
  current state is second-hand. The pack format itself is verified (2×, mirroring
  `Content/` paths, from the mod's own repo), but whether it still loads on a
  current SMAPI is worth confirming before relying on a pack. If it has gone
  stale, the fallback is a 1× Content Patcher pack — redraw without the
  resolution gain — which is a `PlanPack` and `InstallGuide` change, not an
  architectural one.
- **Frames get the game's own name where it has one.** `Data/animationDescriptions`
  maps villagers to the frames of staged activities, so 217 character frames read
  "flute", "football", "dishes", "sleep" instead of "row 5 · step 1/4". Only the
  animation's **loop** is labelled — its start and end are the transition in and
  out, usually the plain standing frame, and calling frame 0 "flute" would have an
  image model draw an instrument into a neutral pose. Under-labelling costs a name;
  over-labelling redraws a frame wrong.
- **Portrait expressions are convention, and are labelled as such.** Indices 0–11
  carry the modding community's documented order (neutral, happy, sad, unique,
  love, angry, …). Nothing in Content states it: the `$h`/`$s` tokens in dialogue
  name an emotion, but the index they resolve to lives in the game's C#. Past the
  twelve the label says only where the frame is.
- **Only `Dictionary<string,string>` tables are read.** Stardew's richer ones
  (`Data/Characters`, `Objects`, `Furniture`) use `ReflectiveReader` over typed
  models — `Data/Characters` alone declares 23 readers — which means replicating
  each C# class's field order against build `1.6.15.24356`. Two things behind that
  wall are worth wanting: `Characters.Size` would replace the six frame sizes
  measured by eye, and `Furniture`'s bounding boxes would unblock the furniture
  sheet.
- **Imports arrive filed, not as one list.** `IGameMetadata.Hints` gives each tile
  a family, a category and a frame set; `ItemLayerBuilder` builds category → item →
  set from that, and the user's own `TileMeta` overrides any of it. Stardew files
  `bl-` under Buildings, `ch-`/`po-` under Characters and `ts-` under World.
- **A villager is one item, however many sheets they span.** The first slug
  segment is the subject and the rest is the variant, so `ch-abigail`,
  `ch-abigail-beach` and `po-abigail` merge into one "Abigail" whose beach set
  holds both walk frames and portraits. 4,583 tiles become 102 items; before
  hints it was 259 uncategorised ones and the panel rendered all of them at once.
- **Blank grid slots are dropped on import** (776 of 15,573 on a full 1.6 import).
  Sheets are fixed grids and villagers do not all have the same number of
  expressions, so slots go unused — they are not a decode failure, the source
  really is blank. Two signals only: nothing visible at all (definitive anywhere),
  or one flat colour **and the tile is a cutout** (a subject on transparency with
  no subject in it). Flat *terrain* is kept, because Stardew's tilesheets hold
  real translucent water, plain grass and solid voids — measured at 145 genuine
  flat terrain tiles against 133 flat cutouts that are all padding. Consequence
  worth knowing: an unused slot has no original to stitch from, so it packs
  transparent rather than its filler colour. Safe because nothing draws it.
- **`TileSheets/furniture` is left out.** Its pieces run from 16×16 to whole
  couches and rugs with the bounds held per item in `Data/Furniture`, so no grid
  cuts it without splitting sprites. Including it would need a non-texture XNB
  reader for `Data/Furniture` — which would also give real item names, so it is
  the obvious next thing if furniture matters.
- **No deploy CI** — revisit once the .NET SDK for this app is on a stable
  channel rather than a preview band. Until then every deploy is the manual
  recipe above, so the published build silently lags `main` between releases.
- **Content gaps** (owner's own work): non-Goldfire bosses; menus/VGA lumps are
  a separate engine system and out of scope.
- Ideas parked: an `oxipng` optimization pass folded into `Pack`; a share package
  for the bstone maintainer (optimized zip + before/after strip + write-up).
