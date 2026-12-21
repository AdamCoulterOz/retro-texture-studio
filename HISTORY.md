# History

Significant decisions and turning points, oldest first. Day-to-day changes live
in the git log; this records *why* the shape of the project changed.

## 2026-08-04: Establish the Studio as a Browser-Only Workspace App

- Chose Blazor WebAssembly with a File System Access workspace over a desktop or
  server tool, so the whole pipeline runs client-side and game data, artwork and
  API keys never leave the machine.
- Made the workspace the lifecycle: open a folder first, everything auto-persists
  into it (`project.json` plus PNG trees), reopening restores the session. No
  separate project files, no import/export step.
- Accepted GPL-2.0-or-later, because the VSWAP/sprite format handling in Core is
  ported from bstone's GPL sources.

## 2026-08-04: Settle the Light/Dark Variant Model

- Corrected the transform direction: **all redraws are drawn light**. `DerivedDark`
  tiles have no art of their own and are darkened from their light source's
  redraw; `AlternateDark` tiles darken their *own* redraw.
- Reduced `AlternateDark.LightSourceKey` to a brightness *reference* quoted in the
  prompt, rather than an art source.
- Excluded derived darks from groups and sheets at every entry point — they are
  generated, never redrawn.

## 2026-08-05: Introduce the Category → Item → Frame Layer

- Replaced flat per-tile metadata with a three-layer model: items own Name,
  Category and animation; frames keep only the differentiator (Purpose) and their
  light/dark Role.
- Made purposes describe *what the art shows*, not the engine token — frame
  constants are reused art conventions and mislead (a "SWING" constant whose
  sprites show a sidearm and muzzle flash).
- Treated the curated metadata as the owner's data: enrichment fills empty fields
  only and never overwrites hand-authored names.

## 2026-08-05: Move Pixel Work Out of C#

- Established the rule that no multi-megapixel loop or large buffer marshal runs
  on the single WASM thread: composing, previewing, annotating and grid-building
  moved to browser canvases behind `ImageCodec`.
- Made the remaining C# pixel work (slice, key) chunked with yields and progress,
  which removed the browser's "page unresponsive" warnings.
- Kept job sheets as PNG bytes with lazily-decoded pixels, so switching between
  jobs is instant.

## 2026-08-05: Split Slicing into Review and Placement Steps

- Stopped auto-applying sliced results. Slicing now stops in a placement grid
  where each keyed sprite sits over a ghost of its original and can be moved,
  scaled, rotated and aligned before baking.
- Added per-tile include checkboxes so a partial slice can adopt some frames and
  leave the rest untouched.
- This step is what makes the output hand-finished rather than machine-fitted —
  the owner hand-placed ~50 frames in one sitting on its first outing.

## 2026-08-05: Add Per-Frame Versions and Identity References

- Recorded a version per tile on every apply, so frames can be cherry-picked
  across different generation runs independently of the group revision.
- Added per-group character references and an automatic grid of already-approved
  frames as identity anchors, with per-frame exclusion — the mechanism that keeps
  a character consistent across dozens of sprites.
- Kept reference previews on their own URL cache lanes, because the display lane
  applies the source/redraw toggle and dark derivation.

## 2026-08-05: Ship the External Texture Pack Path

- Discovered bstone already probes `<search path>/aog/{wall|sprite}_<id:08>.png`
  in the hardware renderer, so the pack needs no engine changes — only
  `--mod_dir` and the External Textures option.
- Added `TextureStudio.Pack` to turn a workspace into a mod directory,
  synthesizing dark variants from the project's dark params.
- First pack: 939 textures, played in-game for hours.

## 2026-08-06: Keep Implementation Out of User Prompts

- Moved sheet mechanics (aspect, registration, canvas rules) out of the editable
  style description into a hidden injected prompt, with a migration that strips
  the legacy seeded text from existing workspaces.
- Added prompt aliases at item and frame level so safety-filter-tripping wording
  (gore, bodily fluids) can be reworded for the model without touching curated
  metadata.
- Made every attachment enumerated by index in the prompt so image references and
  payload order can never drift apart.

## 2026-08-06: Fix Silent Save Loss

- Found that project-data fields bound with plain `@bind` never notified, so no
  autosave was ever scheduled and edits vanished on reload.
- Adopted the rule that project bindings use `@bind:after="State.Notify"`, and
  settings drawers flush immediately on close rather than relying on the debounce.

## 2026-08-06: Replace Group-Wide Seamless with Per-Run Joins

- Replaced the whole-group "seamless rows" flag with per-selection joins: any
  contiguous run of cells can be butted edge-to-edge, and several runs can coexist
  with ordinary cells on one sheet.
- Rebuilt the layout planner around runs (never wrap mid-run, grid at least as
  wide as the longest run, saved gutters surface as an end gap) and made the
  platter render from that same manifest, so the preview is the sheet.
- Extended the slicer and the prompt to be run-aware rather than sheet-aware.

## 2026-08-07: Give Results Their Own Tabs

- Moved review/placement out of a panel under the group grid into main-area tabs:
  the grid is a permanent first tab, and each opened job is a closable tab
  decoupled from the current group selection.
- Made starting a job *not* steal focus — a job opens a tab only when its toast or
  jobs-list entry is clicked.

## 2026-08-07: Make Generation Interruptible and Serial

- Added a 5-second arming countdown before every API call, so a mistaken Generate
  can be cancelled at zero cost; cancellation also aborts in-flight calls.
- Switched multi-version runs from parallel to strictly serial after rate limits,
  added an explicit `Max concurrent jobs` setting (default 1), and gave transient
  failures escalating backoff.
- Surfaced all of it as job cards: countdown, cancelling, cancelled, ready — with
  status-coloured counts on the Jobs button.

## 2026-08-07: Persist Jobs and Session State

- Persisted the jobs rail (newest 50) into `project.json`, mapping in-flight
  states to `Interrupted` on restore rather than pretending they survived.
- Snapshotted placement sessions to `jobs/<id>/` so Adjust & Apply resumes after a
  refresh with tuning intact and no re-slice.
- Restored what was open — group, tabs, item filters, redraw toggle — and learned
  the hard way that the UI-state object is rebuilt wholesale on save, so any new
  preference must be carried through it.

## 2026-08-07: Publish Publicly

- Published the repo and a GitHub Pages build, with a first commit gated on
  secret scans and a `.gitignore` covering build output.
- Moved one-off rescue scripts out of the repo: two were completed migrations,
  one had been ported into the app, and the rest were incident tools.
- Deferred deploy CI while the app sits on a preview SDK band; the manual publish
  recipe is documented instead.

## 2026-08-07: Preserve Sprite Geometry Through the Round Trip

- Rendered joined runs as a single flex strip after image-bleed and stretch
  workarounds were rejected — one box partitions exactly, so seams are structurally
  impossible and art is never distorted.
- Made the composed sheet *demonstrate* the framing we want back: sprite cells are
  inset so matte shows on all four sides, which is more reliable than asking for
  it in prose alone.
- Stopped force-squaring non-square model output; sprite crops now scale
  aspect-true onto matte, and detected boxes erode past the border antialiasing.

## 2026-08-07: Add OpenAI GPT Image as a Second Provider

- Added `gpt-image-2`/`1.5`/`1`/`1-mini` beside the Gemini models, each provider
  with its own workspace key file and routing by model id.
- Mapped the existing Effort control onto both providers (Gemini thinking level,
  OpenAI quality) rather than exposing provider-specific controls.
- Kept the error-message shape consistent across clients so the shared retry
  classifier works for both.

## 2026-08-08: Make Games Plugins — Retro Texture Studio

- Renamed the project from *BStone Texture Studio*: the pipeline was never
  Blake-Stone-specific, only its front and back doors were. Repo renamed
  `bstone-texture-studio` → `retro-texture-studio` (the old Pages URL does not
  redirect, so the live site needs a redeploy and the personal-site link an
  update).
- Extracted every game assumption behind `Core/Games/IGame`: opening the asset
  container, editions and their detection, the light/dark pairing convention,
  the mod-dir layout, the install steps, and the engine reference table. Blake
  Stone became the first implementation rather than the only possibility.
- Split *format* from *game*: the VSWAP container and tile codecs stayed in
  `Core/Formats` (the Wolfenstein family shares them), while the palette moved
  into the plugin — it is game data, not a generic VGA table.
- Kept Core HTTP-free by having `IGameMetadata` declare a static-asset path that
  the app fetches and hands back, and made missing reference data degrade to
  blank labels instead of failing.
- Chose per-workspace game selection with a hard lock once tiles exist: the same
  tile index means different art in different games, so switching would silently
  corrupt curation. `Project.GameId` defaults to Blake Stone's id so pre-plugin
  workspaces load unchanged — checked by packing a real workspace and confirming
  the same 939 file names came out (contents were spot-checked at this point; the
  exhaustive byte comparison came with the packer move below).
- Gave the workspace a **Game** drawer and a topbar chip, and moved importing
  into it — which let the Items sidebar drop its Import button. An empty items
  list then had no route to importing, so it grew a first-run empty state that
  names the game and links to the drawer.

## 2026-08-08: Let Games Find Their Own Content

- Added `IGameLocator`, porting the searching half of bstone's launcher
  (`bstone_game_source.cpp`) — its bounds (10 levels, 4096 directories), its
  marker files, its "a game folder is an answer, not a place to search under"
  rule, and its store labelling.
- Did **not** port the unprompted half — registry, Steam library manifests, GOG
  Galaxy sqlite. A browser has no ambient filesystem; every byte comes from a
  handle the user granted, so there is no equivalent to reach for. The granted
  root is remembered instead, and re-scanned silently only when no game data is
  loaded, since a scan is thousands of interop round trips.
- Kept the search root a separate, read-only handle from the workspace: it
  points at Applications or a Steam library, which must never be written to.
- Took the edition from the art file's extension rather than its contents —
  `.BS6`/`.BS1`/`.VSI` name the release outright, so the old sprite-count
  heuristic became a fallback for renamed files.
- Kept manual file-picking beside it. The locator is the fast path, not the
  only one.

## 2026-08-08: Pack From the App, and Link Rather Than Instruct

- Moved packing behind `IGame.PlanPack`, which *plans* rather than performs: a
  list of files, each naming its source tile and transform. That is what let one
  packer serve both the CLI and the browser, which share no I/O at all.
- Added a **Pack** button to the title bar. Packing no longer needs a terminal —
  the app writes `<workspace>/pack` through the workspace handle it already has,
  which is what makes the studio self-contained for a non-developer.
- Replaced the spelled-out install commands with `InstallGuide` links to the
  source port and its own documentation. Command lines differ per platform and
  rot in this repo; the port's docs do not.
- Verified the move by packing a real workspace and comparing all 939 PNGs
  against the previous implementation's output — byte-identical. Comparing
  against the workspace's *stored* `pack/` instead showed 40 differences, which
  turned out to be a stale baseline: it was built at 03:58 and those redraws
  changed between 04:37 and 05:29. Worth remembering that a workspace's `pack/`
  is only a valid baseline if nothing has been applied since.
- Hid the job toasts while the jobs popup is open: they dock in the same corner
  one layer above it, duplicating the list they cover.
- Shipped all of the above: `main` pushed, a fresh `gh-pages` build deployed at
  the new URL, and the sibling `adamcoulteroz.github.io` project-04 row, JSON-LD,
  keywords and sitemap moved with it. The old Pages URL now 404s by design —
  GitHub redirects renamed repos, not their Pages sites.

## 2026-08-08: Say So When the Browser Cannot Run It

- Added a capability gate. Everything the studio does is client-side, so on a
  browser without the File System Access API it was not degraded but dead — and
  the only symptom was a folder picker that looked cancelled. Now it says which
  APIs are missing, what each was for, and which browsers work.
- Probed for what the code actually calls rather than sniffing the user agent:
  detection cannot go stale the way "Safari doesn't support this" can.
- Split the concern the same way as everything else here — detection in
  `interop.js`, policy in C#. WebAssembly is not probed: the gate runs inside the
  Blazor app, so its own existence proves it.
- Learned the hard way that a **parameterless child component does not re-render
  when its parent calls `StateHasChanged`**. The gate sat frozen on its
  pre-check state through two attempted fixes before the cause was clear; both
  components now await one shared task in their own `OnInitializedAsync`.

## 2026-08-08: Separate Tile Identity From Tile Kind

- Split the two jobs `TileKind` was doing. Identity became an opaque game-minted
  id (`w22`, `s53`) that nothing outside the plugin parses; kind became `Full` /
  `Cutout`, the only tile distinction the pipelines are allowed to make.
- Deleted `TileRef`. "Wall" and "sprite" were a Blake Stone concept sitting in
  the middle of the app: 54 sites branched on them, and only about a third were
  really about *behaviour* — the rest were file names, chunk ranges and pairing
  rules that belonged to the game all along.
- Dropped the Walls/Sprites tabs from the Items panel. Kinds drive the pipeline,
  not browsing, so one list in the game's tile order with one flat category
  dropdown — docked under the panel title and sticky.
- Made `SheetCell` carry its kind so `SheetSlicer` branches without seeing an id,
  which is what keeps Core/Imaging free of any game dependency.
- Took enumeration order from `IGameArchive.Tiles` rather than a tile index, so
  "engine order" is something the game expresses by listing, not something the
  app computes.
- Kept workspace file names at their pre-plugin spelling (`w12` →
  `wall_00012.png`). An id scheme is not worth orphaning thousands of files for.
- Migrated persisted ids everywhere a project keys tiles by them — metadata,
  light-source links, items, group cells, seamless runs, revisions, the version
  index, archived job manifests and placements. Verified by packing the real
  workspace through the migration: 939 textures, byte-identical.
- Then deleted the migration, and `IGame.MigrateTileId` with it. Only two
  workspaces exist, so a compatibility layer for a scheme nobody else has ever
  written was pure carrying cost. Both were converted first — the author's by
  opening it, its tooling copy by refresh — and the three-day-old `.bak` files
  were converted too, since a backup that restores into ids matching no art
  reads as total data loss rather than as an old backup.
- The interface is the point: a game mints its ids and owns their spelling, so
  changing the scheme is a migration to plan, not a permanent seam.

## 2026-08-08: Stop Carrying Compatibility Code

- Deleted the remaining one-shot migrations now both workspaces are current: the
  whole-group `Seamless` → per-run conversion (and the field), the version-index
  backfill from group revisions, the style-prompt strip, the single legacy
  style-reference file, and the v1 layout string in localStorage.
- Dropped `Project.SourceFileName` — the open archive already knows its own name
  — along with the unused `Categories.Defaults` and the Pack CLI's `--game`
  alias.
- Renamed `ItemMigration` to `ItemLayerBuilder` and `EnsureItemsMigratedAsync` to
  `EnsureItemLayerAsync`. Neither was ever a migration: items are *derived* from
  the tiles, so a fresh import has none until it runs. Calling it a migration had
  it lumped in with code that was genuinely disposable.
- Found one `LastExport` manifest still carrying the old sheet-level seamless
  flag, which would have mis-cut a re-slice of that group had the fallback been
  removed blindly. The groups themselves had moved to runs years of edits ago —
  the migration had only ever rewritten live fields, never the archived snapshot.
  Converting that one manifest (three cells, sheet flag → per-cell flags, exactly
  what the fallback expanded it to) then let the whole sheet-level concept go:
  the fallback, `SheetManifest.Seamless`, and the seamless branch of `PlanLayout`.
  Worth remembering that "the model is migrated" and "the data is migrated" are
  different claims.
- Verified by re-packing: 965 textures, byte-identical to the run before the
  removals.

## 2026-08-08: Make It Installable

- Added a PWA manifest and service worker so the studio installs as an app and
  runs offline. A Blazor WASM app is nearly the ideal candidate — it is already
  static files running client-side — and the ~35 MB runtime is exactly the sort
  of payload worth caching once.
- Chose to **offer** updates rather than apply them. A service worker parks a new
  build in "waiting" until every tab on the old one closes, which for an
  installed app may be never; but taking over silently reloads the page, and the
  studio holds unsaved placement sessions and queued generations. Hence the
  yellow title-bar button, and a dismiss that lasts until the next build.
- Made the development worker wait as well. It caches nothing, but a worker that
  activated immediately would have made the update flow untestable until it was
  already in front of users.
- Generated the icon from a script instead of checking in binaries, so the tiny
  sizes are rendered directly rather than downsampled.
- Went through two icon designs. The first said "the same tile at increasing
  resolution" via quadrants subdivided 1/2x2/3x3/4x4 — meaningful, and unreadable
  below 48px. Replaced with a plain 2x2 checker: four squares, two colours, edge
  to edge. An app icon lives at 16-32px, so legibility there outranks cleverness,
  and a checker still says both "texture tile" and "transparency".
- Found and fixed a real bug on the way: the first-render setup guarded on
  `!Support.IsSupported`, which is also false *while the capability probe is
  still running*. On a supported browser that could skip every restore —
  including the workspace reconnect — depending on a race with the first render.

## 2026-08-08: The Update Button That Never Appeared

The update offer shipped, two builds were deployed, and the button never showed.
It was not the detection code — that was wired correctly all along.

- **The service worker had never successfully installed, on either deploy.** Its
  install caches every asset with the integrity hash recorded at publish time, and
  `cache.addAll` is all-or-nothing. The deploy rewrites `index.html`'s
  `<base href>` *after* publish, so that one file no longer matched its hash:
  install threw, the worker never reached "waiting", and there was nothing to
  offer. Offline had never worked either. Proved by hashing the live
  `index.html` (`sha256-MW1h1BLN…`) against what the manifest demanded
  (`sha256-58lXRxs8…`); of 7 sampled assets it was the only mismatch, and it is
  the only file the deploy edits.
- The failure mode is the problem as much as the bug: a worker whose install
  throws is indistinguishable, from the page, from a worker that is simply up to
  date. Nothing logs. So the fix is two-sided — `tools/deploy.sh` re-stamps the
  manifest and *verifies every asset*, aborting rather than pushing a tree that
  cannot install; and the page now logs a worker that goes `redundant`.
- Scripted the deploy at the same time. It had been a documented sequence of
  commands, which is precisely how a step gets left out.
- Closed two real gaps in detection while in there: nothing triggered an update
  check on load (it relied on the browser's own schedule), and `updatefound` can
  fire during `register()` — before the listener attaches — leaving a worker
  mid-install unnoticed until the next reload.
- **Corrected an earlier note.** This file and CONTEXT.md claimed service workers
  could not be verified in the embedded browser pane, which is why the flow was
  left unverified. That was wrong: the pane reports a genuine `waiting` worker,
  and the whole handover — Install → `SKIP_WAITING` → `controllerchange` → reload
  → new worker `activated` → offer cleared — was verified there. Believing the
  tooling was incapable is what let a broken deploy sit unnoticed.

## 2026-08-08: Window Controls Overlay

- Took over the title bar when installed, via
  `display_override: ["window-controls-overlay", "standalone"]`. The topbar now
  matches the OS title bar height exactly and pads itself clear of the window
  buttons, so the app reads as native rather than as a page inside a frame.
- The reserved rectangle is queried, not assumed. The buttons sit on the left on
  macOS and the right on Windows, so `interop.js` publishes both insets and the
  CSS keeps whichever side is occupied clear.
- Gated on `windowControlsOverlay.visible` rather than on the API existing —
  a supporting browser reports `false` in a normal tab, where the bar still needs
  its ordinary flow height.
- Dropped the "Retro Texture Studio" wordmark from the bar and moved the
  game/edition chip down beside the workspace it describes. With the OS buttons
  living in the bar there is less room, and both were saying something the window
  title and the status bar already say.
- Then fixed it properly against a real installed app, which is where the
  assumptions showed:
  - **The right inset was wrong.** There is only one rectangle to query — the
    usable strip — so the right inset is a subtraction against the window width.
    Doing that in JS against `innerWidth` mixed coordinate spaces with the rect.
    Both insets are now derived in CSS from `env(titlebar-area-*)`, where the terms
    share a source. Edge on macOS makes this visible in a way Windows does not: it
    has controls on *both* sides, its own `…` menu sitting opposite the traffic
    lights.
  - **The reserved strips clashed.** The browser paints them in the theme colour,
    which was one fixed dark value, so they read as black blocks either side of a
    light bar. Now scheme-scoped `theme-color` metas track `--panel` — and unlike
    the manifest's `theme_color` they apply on reload, where a manifest change needs
    a reinstall.
  - **The update offer no longer centred.** It had been centred in the *free space*
    between two spacer spans, which was near enough when the wordmark and chip
    filled the left. With those gone it drifted well left, so it is now positioned
    on the bar's centre and the trailing controls are pinned right by an auto
    margin — auto margins absorb free space before flex-grow, which is what let one
    rule serve both the offer-present and offer-absent cases.
  - **The divider stopped short at both ends.** The control strips are painted over
    the page for the full height of the title bar area — which is exactly the bar's
    height — so `border-bottom`, being the last pixel *inside* that height, was
    covered wherever a strip sat. The divider is now a `box-shadow` one pixel below
    the box, past where the strips reach, with the border kept transparent rather
    than removed so the box geometry does not shift.
  - **The overlay strips cannot be transparent, settled by experiment.** If they
    could, the page's own hairline would show through and none of the above would
    have been needed. `theme-color: transparent` is *accepted* rather than skipped
    — it is a valid CSS colour, so the fall-through to a later `<meta>` never
    happens — and Chromium then flattens the alpha: `rgba(0,0,0,0)` rendered as
    opaque black, giving black blocks at both ends. Transparency is real for
    `CoreWebView2WindowControlsOverlay.BackgroundColor` and UWP caption buttons,
    but those are native embedding APIs a PWA cannot reach. Reverted the same day;
    the tone stays.
- Two self-inflicted bugs worth recording, both caught only by checking:
  - A stray line left outside a `/* */` while editing a comment silently discarded
    the **entire** `.topbar` rule — CSS error recovery skips to the end of the next
    block. Height, both insets and `position: relative` all vanished, and the bar
    still looked plausible because the base rule's `padding: 6px 10px` remained.
  - The new "install failed" console diagnostic fired on every dev restart. A
    worker that installs fine and is then superseded also ends up `redundant`, so
    the check now requires reaching redundant *without* ever having been installed.
    A diagnostic that cries wolf is worse than the silence it replaced.

## 2026-08-10: Settle a Design System, and Move Progress Out of the Banner

- **Tokenised the whole surface.** Every colour now comes from `:root` with a
  light and a dark entry: surfaces, ink, control states, fields, and three
  semantic colours (CTA, destructive, warning). Before this, dark mode was a
  handful of overrides and most of the newer UI carried light-theme literals.
- **Split `--cta` from `--accent`.** They had been one value, which is why the
  dark Generate button looked washed out: white text on `#4f9dde` is 2.9:1, below
  even the large-text floor. A link wants a *light* blue to read as text on dark;
  a filled button wants a *deep* one to carry white. Two roles, two tokens.
- **Corners are `border-radius` + `corner-shape: superellipse(1.6)`.** Learned the
  hard way that a border follows `corner-shape` but a box-shadow's spread does
  not — an active ring drawn with `box-shadow: 0 0 0 1.5px` renders as a rounded
  rect around a squircle fill. Rings are transparent borders, coloured on state.
- **Settings became cards.** Each group is a heading outside a filled, bordered
  squircle card whose rows are divided by hairlines; label left, control right.
  A row is any child that is not a `.hint`, since a hint is the description
  belonging to the row above it.
- **One job card, two hosts.** `JobsPanel` and `JobToasts` had separate markup for
  the same object and drifted apart the moment either was restyled. Both now
  render `JobCard`; the toast adds only float and animation. Tabs took the same
  treatment as miniatures, sharing the status palette through `--job-ink`.
- **Errors are the only ad-hoc banner.** `SetStatus` used to write two things: a
  `Status` property read by nothing, and a `Banner` filtered by a category that
  74 of 84 call sites never passed — so the category was guessed from the message
  wording, priority-ordered, with "workspace" (a word half the app's messages use)
  tested before "generation". That is why what appeared felt random, and why the
  notification toggles never matched it. `ClassifyStatus` is gone. Progress now
  reports where the user is waiting: an overlay for a workspace load, an inline
  bar with a cancel for packing, job cards for generation.
- **Locked the edition once tiles are curated.** It keys the engine reference
  table every tile is named from and picks the pack's asset directory, so changing
  it after the fact re-labels curated work and re-targets the output. It stays
  editable while the workspace is empty, because detection can be wrong and
  correcting it costs nothing until something is indexed against it.
- **Dev server runs `dotnet watch`.** The old `dotnet run` meant every Razor change
  needed a manual restart. The trap that replaced it: running `dotnet build`
  alongside watch re-fingerprints the framework assets underneath the live server
  and the app stops booting. Separately, the Update button now refills the HTTP
  cache before reloading, because a plain reload re-serves stale CSS and JS.

## 2026-08-10: Give an Item Semantic Structure (Model Enrichment, Step 1)

Items were a flat, ordered bag of frames. Everything about *what the frames are
to each other* lived either in the group/sheet layer, which is a packing concern,
or in a single per-frame `Purpose` string. This step gives the item real
structure. **The generation pipeline deliberately does not read any of it yet** —
it still works from groups and `CharacterRefFile`. This is the model and the UI
only, so the shape can be lived with before anything depends on it.

- **`FrameSet` groups frames inside an item**, with a kind that says what they are
  to each other: `Action` (a motion or state sequence), `Variant` (alternative
  art, not a step in a motion), `Join` (panels of one continuous image). Naming
  took a few passes: "Action" was too narrow once variants appeared, "Group" was
  accurate but collides with `TileGroup` and is generic besides.
- **Kind is per frame set, never per item.** An item is a thing — a crate; it is
  not "a variant". The same crate can own a walk cycle and three mossy variants
  at once, so hanging a kind off the item would force a false choice and lose
  the distinction between the two rows.
- **Sets are semantic and independent of layout.** A `Join` says three frames
  form one picture. It does not say they will be packed butted together; that
  stays `SeamlessRuns`, which is about sheets.
- **A frame belongs to at most one set**, so membership is just the key's
  presence in one `TileKeys` list. An earlier `SetFrame` join type was deleted
  once that held — two places recording one fact is two places to disagree.
- **`TileMeta.Purpose` became `TileMeta.Label`.** It was already the frame's
  name in practice; "Purpose" invited prose about intent, and the field is
  edited on the frame and in the set row as one value.
- **Reference images moved to the item and became plural.** They are ordered and
  individually labelled, and they behave as a fixed first set — same row, same
  detail column, minus name/kind/description. `ItemReference.File` is always
  workspace-relative: **references are imported into the workspace on attach,
  never linked to a path elsewhere on disk**, so a workspace stays portable and
  cannot rot when a folder moves.
- **Frames move by drag, sets reorder by drag.** A frame goes to any set, to a
  position within one, or out to the unassigned row; a set moves within its item.
  The two drags share the same rows without a mode switch because they start from
  different places — a frame from its image, a set only from the handle Edit
  reveals — so what is in flight is always unambiguous.
- **`NormaliseItems` exists because hot reload poisons data.** Adding a field to
  a live object skips its initialiser, so it arrives `null` — and the auto-save
  then persists that null into `project.json`, where it outlives the session and
  crashes the next load. Every new field on the item model needs a line there.

## 2026-08-10: Make the Dev Loop Actually Deliver CSS

A session's worth of CSS edits never reached the running app, and nothing
reported an error. Razor deltas arrive over watch's websocket, so markup kept
updating and the loop looked healthy while every static asset — `app.css` and
`interop.js` alike — came from a cache in the installed app's profile, keyed by
exact URL.

- **The diagnostic that separates it from every other cause**: a `fetch` with a
  cache-busting query returns the new bytes while the `<link>` on the bare path
  returns old ones. Same file, same server, two answers.
- **The trap is that it hides its own fix.** The live-reload watcher added to
  `interop.js` could not run, because `interop.js` was itself being served from
  the cache it was written to defeat.
- **CSS now hot-swaps without a reload** — the watcher polls a cache-busted URL,
  hashes the body, and replaces the `<link>` on change. Reloading a Blazor app to
  see a colour costs the open workspace, the selection and the scroll position;
  now it costs nothing.
- **Two override bugs, one lesson.** A `.topbar` test rule was invisible in the
  installed window because `:root.wco .topbar` outranks it; naming the WCO
  selector fixed the specificity but the rule still lost, because it sat above
  the original and equal specificity is decided by source order. Both looked
  exactly like "the CSS is not being delivered", during a genuine delivery
  outage.
- **The title bar and `theme-color` are one setting in two files.** The browser
  paints the overlay strips in the theme colour and a page cannot read it back,
  so the bar names the same literal. They had drifted when the palette went
  neutral.

## 2026-08-10: Audit the UI, Then Act On It

A full sweep of every control, token, surface and layout, published as a design
sheet that renders through the app's own stylesheet rather than describing it —
so it cannot drift — and then the reconciliation the sheet argued for.

- **The control system was already the strong part.** One base button rule with
  palette swaps, a real token palette, a documented dark theme. What had drifted
  was everything around it: colour that never reached the palette, geometry that
  was never tokenised, and a file ordered by the week code was written.
- **Six things were broken rather than uneven.** `RegionStyle` interpolated
  doubles without `FormattableString.Invariant` while both its siblings in the
  same file used it, so every revision overlay vanished under a comma-decimal
  locale. `container-type` on `.group-pane` made it the containing block for its
  own `position: fixed` descendants, trapping two menu backdrops inside a
  scrolling pane so neither menu could be dismissed by clicking away.
  `.set-column` and `.set-frame-row.drop-indicator` had no rule at all. The
  light-mode `theme-color` matched neither the bar nor the manifest. `.wide` was
  applied 36 times and inert at 29 of them, because its only width rule was
  `.settings .wide` and nothing has ever carried `class="settings"`.
- **Bootstrap was 8.4 MB of nothing.** Zero of its classes were used; only the
  reboot was doing anything, invisibly. Removing it and removing the 115-line
  template block at the top of app.css are the same job, since the second existed
  to fight the first. One real collision had to be handled rather than
  discovered: `.badge` is both ours and Bootstrap's, and `.badge.frames` was
  being stretched between an inherited `top: -1px` and its own `bottom: 20px`.
- **The pills and the cards had disagreed for a while**, under a comment saying
  they matched. The tell is that `--accent` and `--cta` are the same hex in
  light and only diverge in dark — the drift was invisible in the scheme most
  likely to be reviewed in. The same trap had already caught the newest drop
  indicators, which reached for `--cta` where the older five used `--accent`.
- **Keyboard focus existed nowhere.** The reasoning for removing it was sound but
  too broad: `:focus-visible` really is "would keystrokes go here", so a clicked
  field matches it — but a clicked button does not, which is the case it was
  designed for. Buttons had given up their ring to a problem they never had, and
  they are most of the app's tab stops. Buttons use `:focus-visible`; fields gate
  on a `.kbd` class set at the first Tab and cleared on any pointerdown.
- **A computed-style probe over 87 control families in both schemes** was the
  safety net for all of it — run before and after each change, so every commit
  could state exactly what moved and what did not. Removing a CSS framework from
  under a live app is not a thing to do on screenshots.

## 2026-08-10: Rename a Job State, and Convert the Data

`JobState.AwaitingReview` became `Ready`. Small on the surface — one enum member,
sixteen call sites — and a format change underneath, because the state is
persisted by name.

- **The generated class renamed itself.** `state-@Job.State.ToString().ToLower()`
  builds the modifier, so renaming the member renamed `state-awaitingreview` to
  `state-ready` everywhere it is applied. Only the two rules in `app.css` matched
  on the old spelling literally. A class that is derived rather than written is
  one that cannot be left behind.
- **`Enum.TryParse` fails soft, which hides the cost.** An unknown state name
  falls back to `Interrupted`, so an unconverted job does not crash — it quietly
  comes back as the wrong state. That is worse than a hard failure for spotting
  it, and it is why the conversion is worth doing rather than shrugging at.
- **One record in one workspace, converted by targeted substitution** rather than
  a JSON round-trip, so the file's own formatting survived: the proof is that
  putting the old token back yields a byte-identical file. Per the standing rule,
  the migration is a one-shot edit and no compatibility code was added to read
  the old name.
- **`.pill-review` became `.pill-ready` and is now doing two jobs.** Home's jobs
  cluster uses it for the count in that state, which is what it means; GroupPane's
  Apply button borrows it purely for the amber. Worth splitting when that button
  is next touched — a colour reached for by a status name is how a rename stops
  being mechanical.

## 2026-08-11: The Tab Ring, the Set Row's Corner, and a Lightbox Header That Centres

Three changes that each pick one job for one mark.

- **A tab's outline is the pointer's, not the state's.** The open tab wore
  `--job-ink` at full strength and hover wore it at 45%, so the ring said two
  things at once — and it put the loudest mark in the bar on the tab that needs
  the least help being found. The active rule drops `border-color` entirely and
  keeps its 24% tint, heading ink, shadow and full-strength glyph; hover keeps
  the fine wash, on the open tab too. The base rule still declares the border
  transparent, so nothing reflows as it comes and goes.
- **`.set-row` is concentric with the button in its corner.** It sat on
  `--r-pill` 32px while the set button inside it draws 14 — the button asks for
  32 but is 28px tall, so its radius clamps. Now `calc(--r-row + --nest-set)` =
  23px, from a new `--nest-set: 9px` (8px padding + 1px border), which is the
  same derivation the popups and the settings card use. A clamped radius is not
  a known number, which is exactly why the sum has to start from `--r-row`.
- **The lightbox header became a three-track grid**, `1fr auto 1fr`, so the frame
  nav centres on the *box* rather than on whatever space the title and the ×
  leave over: equal side tracks put the middle one's midpoint at the header's
  midpoint whatever the title's length. Absolute positioning would centre it too,
  but out of flow — a long name would then run under the chevrons instead of
  being ellipsised by them.
- **`frame 2/6` became numbered chips.** A hint could report the position but not
  change it. They are the same control a group's revisions use, closed to 4px
  from 6px and set 8px in from each chevron, so the run reads as one object with
  a control on either end. The current one is a toggled button drawn as one —
  `button.active` supplies the `--btn-active` fill and the full-strength ink,
  the same as every other held-on control in the app, and only the outline is
  added locally. Re-specifying "selected" on the chip would have been a second
  definition of a thing the app already has one of. The `Hint` parameter went
  with it.
- **The chevrons were already in the app.** The two Fluent SVGs supplied for this
  were byte-identical to `IconChevron`'s `left` and `right` paths, so the buttons
  are `<IconChevron Dir="…" />` in a 28×28 `.icon-btn` — and the
  `.lightbox-nav button { padding: 0 8px }` that would have made them 44px wide
  is gone. Checking before adding a file cost one script and saved two.
- **A set's name truncates rather than wrapping.** The button is one control
  height, so the second line had nowhere to go — it rendered straight past the
  fill meant to contain it. The name went into a `.set-name-text` span, because
  `text-overflow` needs an element to clip and the label had been a bare text
  node sharing the button with its pills. The unlock is `min-width: 0` on the
  button itself: a flex item's automatic minimum is its content, so without it
  the button will not shrink at all and pushes its row's head out instead of
  ellipsising. The pills hold their width and the name gives way — a count is
  short, fixed, and the thing being counted, which is the same precedence a
  tab's label and the lightbox's title already use.
- **A tab's ordinal pill inherits the tab's ink.** `.job-num` pins `color:
  var(--ink)`, which is white in dark mode — so on an inactive tab the number
  was brighter than the name beside it, making the ordinal the loud part of a
  tab whose whole job is to sit back. `.main-tab .job-num { color: inherit }`
  ties it to the tab rather than to a second literal: `--ink-body` inactive,
  `--ink` once open, and nothing to keep in step by hand. Scoped to tabs, so the
  job cards and the references button keep the pinned value. It costs contrast
  in light mode — 3.79:1 on the composited fill against the label's 5.58:1 — and
  that is the trade the hierarchy was worth.
- **The textarea moved from `--r-md` to `--r-row`.** It had been grouped with the
  cells and thumbnails on the reasoning that a big corner eats into what a box
  holds — but a textarea holds text, not a picture, and it is a control, so it
  should draw the corner a control draws. It is also the one control tall enough
  that `--r-pill` never clamps: at 28px an input, a button and a dropdown all
  come out at 14 whatever they ask for, while a four-row textarea would take the
  full 32 and stop matching the field beside it. Stating `--r-row` is the only
  way to say 14 and mean it, which is the whole reason that token exists. Below
  28px it still clamps — the one-row revision-set prompt is 26px and draws 13.
- **Animation moved from a switch in the item's field column to an icon button
  in its title bar.** The field column records what an item *is* — its name, its
  category, its description. Cycling the frames changes what the *grid shows*,
  which is the same kind of thing as the zoom control already sitting in that
  title bar, so it belongs beside it rather than among the fields. Normal button
  semantics: no fill at rest, `--btn-active` and full-strength ink while on, and
  the fill is the whole of the state.
  Worth knowing: `ItemLayerBuilder` sets `IsAnimation` for every item with more
  than one frame at import, and the button only appears above one frame — so it
  is on by default almost everywhere it is visible, and its unfilled state is
  the rarer one.
- **Toggled-on grew its own ink, `--btn-fg-on`, and the Fluent icons grew a
  second face.** The toggled state had been sharing `--btn-fg-strong` with
  hover; those mean different things ("you are pointing at this" versus "this is
  on") and one value could not say both once one of them wanted a hue. It is an
  alias of `--update-fill-hover` rather than a copy of the hex, so the two cannot
  drift. Only the plain family takes it — Generate, Secondary, destructive and
  Update each re-point `--btn-fg-on` alongside the rest of their triad, which is
  the same palette-swap mechanism the base rule already documents.
  The icon swap is CSS, not a component parameter: both faces ship in the markup
  and `.ic-regular`/`.ic-filled` are chosen by `:hover, .active`. `:hover` has no
  component state to bind to, so a parameter would have meant a mouseover
  round-trip through the renderer for something the stylesheet already knows.
  Colour is untouched by the swap — both faces are `currentColor`.
  **Open:** `--update-fill-hover` is one value across both schemes. As a
  background under near-black ink on the Update pill that is fine; as a
  foreground on light `--btn-active` it measures 1.67:1. Dark is 5.86:1. The
  scheme split has to happen on that token or on `--btn-fg-on`, and the value is
  not mine to pick.
- **Light needed its own toggled yellow.** `--update-fill-hover` is a background
  on the Update pill, sitting under near-black ink; the same value as a
  *foreground* on light `--btn-active` measured 1.67:1. Dark keeps the alias;
  light states `#8a6400`, the same hue carried down to where it reads, and now
  measures 4.85:1.
- **The prompt-alias toggle was reading a different question from the field it
  toggles.** The field shows on `_aliasOpen.Contains(x) || alias has content`;
  the button was testing only the second half, so opening an empty alias showed
  the field with the button still off. Both now call `AliasVisible`, so there is
  one predicate and they cannot disagree.
- **Three inline SVGs became components with both faces**: arrow-import (which
  was already the genuine Fluent regular in the app — it was the *design sheet*
  that had a hand-drawn stroke arrow), settings, and add. Chevron gained filled
  faces in all four directions.
- **Toggled-on became `--accent` rather than the yellow.** That token is already
  themed, so it needs no second value and no dark override — the one place the
  accent is stated stays the one place it is decided. Measured 3.73:1 in dark and
  4.13:1 in light on `--btn-active`; both are under AA for normal text, and both
  are the accent's own numbers rather than anything this change introduced.
- **The prompt-alias toggle stopped being its own control.** It carried a private
  ruleset — padding, background, border, cursor, rest ink, hover ink — that added
  up to a button 4px shorter than its neighbours, unfilled on hover where they
  fill, lighting `--ink` where they light `--btn-fg-strong`. None of it was a
  decision; it predated the base rule. It is a plain `.icon-btn` now, its
  `.alias-toggle.active { color: var(--accent) }` is gone because the base rule
  says that already, and the class no longer exists.
- **The icon set got a named map, and half of it could be wired.** Ten of the
  twenty-two functions now have a complete regular/filled pair behind a
  component: add, arrow-import, the four chevrons, copy, info, play-circle-hint
  and settings. The other twelve have a filled face and no regular, and one —
  dismiss — has the reverse: the app draws it on the 12 grid and only a 16 filled
  exists, which is a different glyph weight rather than the same icon, so it
  cannot be paired by scaling. The gap is a list of files, not a design question.
- **The icon set is complete: twenty components, both faces, every one wired.**
  Each is Fluent on its native grid rather than scaled from a larger one, which
  matters because Fluent redraws per size — a 16 shown at 12 is a heavier stroke,
  not the same glyph smaller. That is why the close button stays on the 12 grid
  while everything else is 16, and why `dismiss_16_filled` could not stand in for
  `dismiss_12_filled`.
  Two of the supplied files were large-grid artwork mislabelled as 16:
  `info_16_regular` carried `viewBox="0 0 2048 2048"`, and `copy_16_regular`
  declared a 16 viewBox around 1920-grid path data. Both rendered far outside
  their box. The check that caught it is worth keeping: compare each path's
  maximum coordinate against its own viewBox, which is cheap and catches a class
  of error that looks fine in a file listing.
  `IconWarn` is gone — unused once `error_circle` took the warning role, a
  different icon from it, and with no filled face it could not have joined the
  hover swap anyway.
- **One Library switch replaced the per-column collapse.** The categories column
  could collapse to a 26px vertical strip: it gave back 26px of a 360px column,
  still cost a column of chrome to say so, and left the item and frame columns —
  the wide ones — standing. Library hides the whole left run instead, which is
  what that control was reaching for. Measured on an 800px window, the main pane
  goes 491px → 724px.
  The top bar now reads left to right as *what you are looking at* (Library,
  Preview) then *the app itself* (Update, Settings), and only the trailing group
  takes an auto margin.
  The stored layout went v2 → v3 because field 3 changed meaning — v2 held
  "sidebar collapsed", v3 holds "library open", its inverse. The restore reads
  both, so an existing layout survives the rename rather than resetting.
- **The Properties toggle went; the two column x's became one idea.** With
  Library covering "get out of my way", a per-column show/hide button was a third
  control for a job two already did. The Item column's x now closes the column
  and clears itself on the next selection change — so "close" means "not for this
  one" rather than a mode to remember and a second button to undo. First attempt
  had it deselect the item, matching the Frames x exactly; that also cleared the
  item in the category grid, which shut the column *and* the thing it described.
  Symmetry was the wrong goal there.
- **Empty states moved to the main pane, and Library and Preview turn off without
  data.** Both messages describe the whole app's condition, not the category
  list's — and with Library disabled until a workspace is open and its game data
  imported, the column they used to live in is not on screen to carry them.
  `_libraryOpen` stays the user's own preference underneath, so a closed
  workspace does not silently reset a choice that had nothing to do with it.
- **Getting in became a wizard, built on the browser gate's window.** The gate
  stays exactly as it was for browsers that cannot run the studio at all — it is
  fatal and wins over everything. The wizard borrows its shell (position,
  backdrop, radius, shadow, z-tier all inherited from `.gate` rather than
  restated) because it is the same kind of moment: the studio is not usable yet,
  and this says why and what to do. The difference is that it has controls and
  can be dismissed.
  It appears only once the startup reconnect has had its turn and come back
  empty, so a workspace that is about to open is never asked about. First page is
  a fork — reopen the last one, open another, or start new — and only "new" walks
  the three steps: folder, game, game data. Opening a folder that already holds a
  project skips straight past the questions it has already answered.
  The status bar lost Open and Reconnect: getting in is the wizard's job now.
  What stays is the chip for the workspace you are in and the x that closes it —
  the state, not the entry point. Closing a workspace re-arms the wizard, since
  otherwise a dismissal would outlive the only route back in.
  Nothing here reimplements the Game drawer; it is the same calls in the order a
  first-time user needs them, and the drawer stays the place to change any of it
  afterwards.
- **The wizard stopped being dismissable and became the state itself.** Without a
  workspace the studio can do nothing, so there is nothing behind that window
  worth revealing: the backdrop is opaque, the fork carries no close, and the
  empty pane behind it says nothing because nobody can read it. The x on a step
  page goes back to the fork rather than closing, since leaving mid-setup is a
  change of mind about the route, not a decision to work without a workspace.
- **The fork went from three choices to two.** "Reconnect" and "pick a folder"
  are one intention arriving by different routes, and offering them as siblings
  asked the user to know which one their situation was. Open reconnects when the
  browser still holds a handle and falls through to the picker when it does not,
  with a quiet second line for the case where the remembered folder is not the
  one meant. Two 24-grid icons rather than 16 enlarged, because on this page the
  icon is the subject rather than a button's glyph.
- **Recent projects, with the real handles.** The browser was already keeping one
  directory handle; it now keeps a list of them beside it, newest first, capped
  at eight. Handles survive structured clone, so these are reopenable rather than
  merely a list of names, and an existing install seeds its list from the single
  handle it already had. Deduplication is by `isSameEntry`, not by name: two
  folders can share a name and one folder can be reached by two paths.
  Opening one goes straight from the click to `requestPermission`, with the
  handles cached in a Map by id so nothing is awaited in between. That ordering
  is the whole reason reconnecting works, and it is the third place in this file
  that has had to say so.
- **The fork's left side became a panel rather than a button.** It holds a list
  of controls, and a button cannot contain buttons. That asymmetry is honest: the
  left is a set to choose from, the right is a single act.
- **Forgetting a project clears every place it lives.** The list, the in-memory
  handle cache, and the single-handle slot the silent load-time restore reads.
  Missing that last one would have left a forgotten project quietly reopening
  itself on the next page load. `wsForget` moved inside the module closure and
  became the one implementation of that delete, replacing a duplicate outside it
  that had no caller at all.
  It cannot revoke the browser's permission: `FileSystemHandle` has no
  `revokePermission` and `navigator.permissions.revoke` does not exist. Dropping
  the handle is the equivalent from here, since the app then has no route to that
  folder except the picker, and picking is itself a fresh grant. Whether the
  browser re-prompts afterwards is its call, not ours.
  Seeding the list from the legacy handle is flagged as done rather than inferred
  from the list being empty. Inferred, forgetting the last project put it
  straight back, which reads as a broken button.
- **The wizard owns when it closes.** It was rendered on `!Workspace.IsOpen`,
  which is fine for a window that only ever waits for a workspace and wrong for
  one that CREATES one: picking a folder at step one opened a workspace, the
  condition went false, and the window vanished two steps before the project was
  usable. It has its own flag now and raises OnFinished when there is nothing
  left to set up, which is either the last step's button or a folder that
  arrived already carrying its game data.
  Stepping back to the fork mid-setup used to strand an opened, half-configured
  folder among options that would all reopen something else, so the fork offers
  to continue when it finds one.
- **The import step asks for the file the chosen edition actually ships.** It
  recited all three regardless, so having just answered "Planet Strike" you were
  still asked for VSWAP.BS6 and VSWAP.BS1 as well. `GameEdition` carries its
  `ImportFile` now and `StudioState.ImportHint` picks: the one file once an
  edition is chosen, the full list on auto, where the edition is whatever the
  file turns out to be and every option genuinely still applies.
  The full list stays hand-written. Composing it from the editions produced
  "VSWAP.BS1 (Aliens of Gold (shareware))" — nested parentheses a reader has to
  unpick — and a sentence that reads well is worth keeping in step by hand.
- **The wizard was hiding its own search results.** Searching a folder wrote its
  outcome to the status bar, and the wizard covers the status bar opaquely. So a
  search that found two copies and a search that found none looked identical from
  inside it: a spinner that stopped. The results, the "nothing found" case with
  its reason, and the "hit its limit" caveat all render in the window now, taken
  from the same `FoundSources` the Game drawer already showed.
  It also had no way to change the folder once one was chosen, only Rescan, and
  the one thing rescanning the wrong folder reliably finds is nothing again. The
  folder is named, with the same x the drawer uses to stop searching it.
  A reminder for anything else that goes in front of the shell: feedback written
  to the status bar is invisible from there.
- **The import step was drawer furniture in a wizard.** A settings card with two
  setting rows, the results hanging off the bottom of one of them, so the thing
  the step exists to produce read as a side effect of configuring a search. It is
  four states now, one at a time — imported, searching, found, or nothing — and
  whichever applies is the whole of the page. Every way to change the answer
  (search elsewhere, rescan, pick the file) sits in one quiet line beneath, since
  none of them is ever the point of the step.
  Found copies became rows that ARE the choice rather than labels with an Import
  button on the end, which is the shape the recent projects already use on the
  fork: two lists of "one of these, please" that should not look like two
  different kinds of thing.
  Their paths drop the searched folder's name, which the line above already says.
  `DisplayPath` includes it because the drawer shows these with nothing else
  naming the root; here it was the one word on every row guaranteed not to tell
  you which copy you were looking at.
- **Choosing a found copy stopped importing it.** Clicking a result decoded the
  whole archive into the workspace on the spot, which made "which one?" an
  irreversible answer: no changing your mind, no going back a step. The click
  selects now and Start working commits, which is what that button already
  claimed to mean.
  The selection is validated against the results currently on screen rather than
  just held. Going back to change the game and returning keeps it, which is what
  going back is for; searching again replaces the list underneath it, and a
  selection pointing into a list nobody can see is a Start working that imports a
  surprise.
  It also turned up `--btn-fg-on` being blocked: `.found-choice-name strong` pins
  `--ink` for the resting state and was quietly beating `button.active`, so the
  chosen row had a fill and a filled icon but kept white text.
- **A pinned edition is an answer, not a preference.** The search returned every
  edition it found whatever the workspace was set to, so choosing Planet Strike
  on step two still offered Aliens of Gold on step three. Results are filtered to
  the pinned edition now, the file picker only offers that edition's extension,
  and a hand-picked file is opened and checked before it is committed — the
  extension only hints, so a renamed file has to be read to be told apart.
  Copies of other editions are counted rather than dropped silently, so the
  empty case can say "no Planet Strike here, though two copies of another edition
  are" instead of "nothing found", which would be true of the edition and a lie
  about the folder.
  On auto, choosing a found copy now pins that edition rather than leaving the
  workspace to re-derive it from the file every time it is asked.

## 2026-08-11: Set-up Became Two Wizards, and the Drawer Became a Report

- **A fourth step asks where your copy came from.** Steam, GOG or somewhere else
  is a question anyone can answer without knowing what a path is, and the answer
  plus the detected OS picks the folder to suggest. The paths are bstone's: its
  launcher finds installs by reading the Windows registry, Steam's library VDFs
  and GOG's Galaxy SQLite database, none of which a page can touch — so the same
  knowledge is spent telling the user which folder to grant instead. The step
  also offers Steam and GOG product links, because "I don't own it" is a real
  answer and the studio cannot work without a copy of the game.
- **Version verification moved to where the file arrives.** The import step says
  "Verified as Aliens of Gold v2.0–3.0" or warns that the file is unrecognised
  and shows its SHA-1. Doing it here rather than in a settings drawer means it is
  seen by everyone who imports, once, at the moment it means something.
- **The Game drawer became read-only.** Game and edition are decided when a
  project is created and cannot change under a workspace afterwards, so it
  reports them in disabled buttons rather than offering dropdowns that would have
  to refuse. The search, the picker, the found list and the limit caveat all left
  with the wizard that now owns them; what stays is the file that was imported
  and the tile count, ticked green when the file matched a known release.
- **Installing a pack became its own wizard.** It was one settings row with a
  paragraph under it covering four separate acts: build, get the port, point it
  at the folder, then turn on a video option the port's own mod documentation
  does not mention. Each is a page now, the one that takes time has the progress
  bar rather than a promise, and the drawer keeps a button that opens it.
- **The browser blocklist is per-browser, so the app stopped claiming to know it.**
  Chrome refuses `~/Library` and `/Applications` with "contains system files" and
  no prompt; the Claude browser grants both. Two guesses at that list were wrong,
  so the static hints now say some browsers refuse this rather than this is
  refused, and the thing that actually works needs no list at all: a folder pick
  that returns nothing explains what a refusal means and points at the file
  picker. `<input type="file">` predates the File System Access API and is not
  governed by it, so it reads a blocked path perfectly well.
- **The search list says which release each copy is.** Every candidate is hashed
  as the results come in, so a row carries "Aliens of Gold v2.0–3.0" with a tick
  rather than only a path. Two copies of one edition were otherwise tellable
  apart only by where they sat, which says nothing about which one is wanted. It
  costs one import's worth of reading per copy offered and is capped at eight,
  past which the reading outweighs the telling.
- **The main pane stopped carrying empty states.** "No game data imported yet"
  sat behind a window that covers it opaquely, so it could not be read; and a
  workspace with no game data is a setup that did not finish rather than a
  workspace to sit in. The wizard opens for that case too, landing on the step it
  stopped at instead of a fork whose every option is about choosing a folder it
  already has.
- **The Game drawer's read-only pairs became fact rows.** A setting row spreads
  its two halves to the card's edges, which is right for a control — you reach
  for the edge — and wrong for an answer, which ends up marooned across a gap
  from the word it answers.
- **Settings became a switch, and its five groups became tabs in the drawer.**
  The dropdown closed itself to open a drawer, so switching group meant going
  back to the top bar and reopening a menu, and the drawer then repeated as a
  title what the menu had just said. The button now opens and closes the drawer
  and stays lit while it is open, which it could not do before: the drawer was
  full-height and covered it.
  Holding the drawer below the bar was already the rule in window-controls-overlay
  mode, where the bar is the window's only drag handle. The same argument holds
  everywhere — the control that opened a panel should not be underneath it — so it
  is unconditional now, off a `--topbar-h` that interop measures and keeps current
  because the bar wraps on a narrow window.
  Switching tabs flushes the tab being left, the same as closing did. Without
  that, an edit the user had visibly finished with was relying on the autosave
  debounce, which is the bug the flush-on-close rule exists to prevent.
- **Drawer content got a top inset, and Description stopped sharing its row.**
  The body was inset 28px on the sides and 0 at the top, which was fine when a
  drawer opened onto its own title and wrong now that it opens onto a tab strip
  with its own fill and hairline: the first card sat welded to the tabs. A
  textarea also now stacks under its label instead of taking the right-hand
  track — that track is sized for a control one line tall, and the prose a
  description holds is the point of the row rather than an answer to it. Matched
  on `label:has(> textarea)`, so every multi-line field gets it without a class
  to remember.
- **Reference images stopped being a second, smaller size of button.** Its `＋`
  and Edit were pinned to 20px and 11px by rules that existed for that one
  header and nothing else in the app draws. They are an add and a mode toggle,
  the same two jobs a pane header does at full size. Its heading joined the
  settings-label list too, so it and Description read as the pair of labels they
  are.
- **The browser gate is shaped like the wizard's fork page.** Same opening — the
  app's name as an H1, no chrome around it — because it is the same moment from
  the other side: the studio is not usable yet and this is the first thing anyone
  sees. What it cannot share is a way forward, which is what makes the verdict an
  error block rather than a step. The verdict block's outcome is now a colour and
  nothing else (`--verdict`), so `.bad` is one declaration against `.ok` instead
  of a second rule overriding the first's hardcoded green.
- **The category field draws as the dropdown it is.** An `<input list>` is a
  select with one extra power and it was drawing as neither — the flat filled
  field, plus the UA's own triangle from no icon set at a size and colour nothing
  else uses. Same box, same chevron, same inset as `select` now, off a shared
  `--chevron-img` that also ended the duplicated data-URI. The chevron is painted
  on the input rather than handed to the picker indicator: Chromium draws that
  triangle as foreground content, so an author background sits under it even with
  `!important`, and `display:none` is the only thing that removes it — which
  takes the click target with it. The indicator stays as an invisible hit target
  laid over the painted chevron, so clicking it still opens the list.
- **`app.css` is ordered by what it styles rather than by when it was written.**
  The file had grown a round at a time, so a control's rules sat wherever that
  round landed and the same selector was redefined wherever the next one did —
  `.close-btn` in three places, `.side-section h5` in three, nine more twice. The
  cost was not tidiness: you could not tell what a rule did by reading it.
  `.close-btn` set `padding: 1px 7px` on line 900 and `padding: 0` on line 1876,
  and only the second had ever applied. Twenty sections now, every definition of
  a selector merged into one, and five never-reachable declarations deleted.
  The dark-scheme blocks are the trap and they are not tokens. The one that
  overrides `:root` belongs with the tokens; the three that repaint a control
  belong at the end of that control's section, because a media query carries no
  specificity to win with. The first attempt filed all four as tokens and took
  the fill off every dropdown in dark mode.
- **A reorder gets a checker, not a careful read.** `tools/css_equivalent.py`
  compares two stylesheets as cascades: no declaration lost, no order-critical
  pair flipped. It exists because reordering CSS is not a formatting change —
  equal-specificity rules are resolved by source order — and because the diff of
  a reordered file is unreadable, so the usual review cannot see the one line
  that mattered. It caught the dark-mode mistake above and one worse: both
  `textarea` rules had been filed under the reset, which let `input, textarea`'s
  `padding: 0 8px` beat the `6px 8px` a textarea is supposed to have.
- **The Generate drawer got its top padding back, and the checker learned why it
  lost it.** That drawer's body is the one element carrying both `.drawer-body`
  and `.dark-panel`, and `.dark-panel` set `padding-top: 0`. It had never applied
  — `.drawer-body`'s padding shorthand was written later and won — so ordering by
  component woke a dead declaration up and jammed "Sprite Size (px)" against the
  tab strip. The declarations are gone; the class stays, because its real job is
  scoping the label and heading rules under it.
  The checker missed this, and the miss is the interesting part. It only compared
  two rules when their selectors shared a class or a tag, on the assumption that
  nothing else could match one element. An element carrying two classes breaks
  that: `.drawer-body` and `.dark-panel` have nothing in common and sit on the
  same div. The overlap test now assumes two selectors may collide unless a tag
  mismatch proves otherwise, which is sound but generous — 7017 candidate pairs
  where the old test found 56. Deciding between them needs a DOM, so the pairs go
  to a file and a loaded page answers "does any element match both?". Against a
  real workspace, four of the 7017 co-matched, and all four were artifacts of the
  test's own approximations.
- **Job card shadows are no longer sliced off.** The jobs popup scrolls, and a
  scroll container clips at its padding edge — `overflow-y: auto` quietly makes
  `overflow-x` auto too — so at `padding: 0` and exactly one card wide, every
  card's shadow was cut flush on all four sides. It now carries padding equal to
  the shadow's own reach (`--e-2` is `0 6px 20px`, so 20 sideways, 14 above, 26
  below) and translates back by the same amount, so the cards do not move and the
  only thing that changed is where the clip falls.

## 2026-08-12: Frames Pair, and an Item's Own Frames Are a Grouping

Two model changes that came out of looking at real items: a wall called "Blue
Metal" hand-modelled as two seven-frame sets called Light and Dark, and a crate
whose three finishes had nowhere to go that was not either three sets of one
frame or one set duplicating the item's name.

- **`PairRole` is gone, replaced by variants.** Its five values were Wolf3D's
  taxonomy sitting in the shared model: that engine draws north/south wall faces
  from one texture and east/west from a darker one, so the format ships wall art
  in pairs. Doom fakes the same effect with sector light levels and has no pairs
  at all. The evidence it was in the wrong layer was already in the code — Core's
  pipelines never read `PairRole` once, only the model that defined it, `IGame`,
  the Blake Stone plugin and the UI.
- **Five values reduced to two facts.** Everything `PlanPack` did with roles was
  decide where a frame's pixels come from and what runs on them on the way out.
  That is now `VariantValue.DerivesFromBase` and `.Transform`, declared by the
  game. `Unique` was read by nothing while sitting on 665 tiles; `Unclassified`
  was a sentinel; `Light` only meant "something may point at me", which is now
  simply being pointed at.
- **A variant holds no position of its own.** It is in no ordered list, cannot be
  dragged or assigned, and renders stacked inside its base's cell. That is what
  makes "travels together" structural rather than a rule to remember — the two
  forms are one cell, one drag, one set membership. `LightSourceKey` is gone with
  it: the pairing *is* the link.
- **An item's own frames carry a kind and labels.** They needed a `FrameSet`
  around them purely to get those, which meant a name and description that
  repeated the item's. Naming is now what promotes a grouping to a set, and the
  crate is one item with three labelled frames.
- **The legacy role was an int, not a string.** No string enum converter was ever
  configured, so the migration reads numbers. Worth stating because a shim
  written against the enum's *name* would have bound nothing and silently dropped
  every pairing in the workspace — there is a test for exactly that.

## 2026-08-12: Add Stardew Valley, and Teach the Game Layer About Sheets

Blake Stone is one texture per file at both ends, so the plugin interface had
quietly assumed that everywhere. Stardew Valley is sheets at both ends, and
adding it meant spanning the axis rather than special-casing one game.

- **Wrote an XNB reader with its own LZX decompressor.** Stardew ships 3,550
  `.xnb` files and no PNGs, LZX-compressed under an XNA 4.0 header, so there was
  no way in without one. Written against the format description and libmspack's
  semantics (LGPL-2.1) and explicitly **not** MonoGame's `LzxDecoder.cs`, which
  is Ms-PL and GPL-incompatible — the obvious copy-paste is the wrong one, so the
  file says so at the top. Verified by decoding all 1,019 textures in a real
  install with zero failures; a wrong bit fails the format's own
  `dataSize == w×h×4` check, so a clean sweep of a thousand files is a real
  result rather than a smoke test.
- **Slice on import, stitch on pack.** An XNB holds one big sheet, and where one
  sprite ends is in the game's C#, not the file — so `StardewSheets` states the
  grids and `StardewArchive` cuts them up. Everything between the archive and
  `PlanPack` sees ordinary tiles and never learns a sheet existed. A test
  stitches a real sliced sheet back and demands the source bytes: the two have to
  be exact inverses, and an off-by-one row in a 14-row walk sheet would otherwise
  ship silently.
- **`OpenArchive` takes a list of files, and the game names them.** Core cannot
  read a filesystem, so `AssetPathsFor` returns paths and the caller fetches
  them. Blake Stone returns one and is unchanged.
- **A `PackEntry` became a file made of placements.** Each names a tile, which
  copy of it (redraw or original) and where it lands; one placement with no
  canvas is the old behaviour exactly. `PackComposer` renders either, so the CLI
  and the browser cannot drift.
- **Un-redrawn cells pack from the original, enlarged nearest-neighbour.** The
  engine replaces a sheet whole, so a missing cell is a transparent hole in game,
  not a gap that falls back. Bilinear would have blurred precisely the tiles
  nobody had got to yet — the tool smearing the game rather than marking a
  placeholder.
- **HD Sprites, not Content Patcher.** Content Patcher is the maintained,
  universal choice and cannot do this: Stardew indexes sheets by base-resolution
  rectangles, so a 2× sheet draws the wrong quarter of every sprite. Scaling that
  indexing is what HD Sprites is for. It is the weakest link here — the original
  is SMAPI 3.0-era and the 1.6 update is unofficial — and it is the one thing
  worth re-checking before anyone relies on a pack.
- **The terrain catalogue is deliberately partial.** All 77 of `Content/Maps`'
  tilesheets at 16×16 is ~87,000 tiles, and import decodes and mirrors every one.
  Eight named sheets keep the total near 18,700, which is still an order of
  magnitude past Blake Stone and the main thing to watch when the import is first
  run in a browser.
- **Nothing is claimed about Stardew versions.** `KnownAssetVersions` stays empty:
  hundreds of independently-moving files cannot be named by a digest the way one
  VSWAP can.

## 2026-08-12: Cell Size per Sheet, Sheets as Items, and a Choice About Import Size

Three follow-ups to the Stardew plugin, all of them the same underlying point:
a tile has to be a whole subject someone can redraw.

- **The cell became a property of the sheet, not the family.** There is no cell
  size worth sharing across a game — the greatest common divisor here is 1×1, and
  16×16 halves every villager frame and quarters every portrait. Families keep a
  default and `CellOverrides` names the sheets that differ. This was not
  cosmetic: `TileSheets/Craftables` is 16×32 and the family's 16×16 had been
  cutting all 368 big craftables into 736 half-objects.
- **The six skipped villagers came back.** Baby 22×16, Dwarf and Krobus 16×24,
  robot 35×42, Grandpa whole — each measured against the art rather than guessed,
  because Stardew keeps real sprite sizes in `Data/Characters` and a wrong height
  slices a sprite in half while looking plausible. Nothing is skipped now.
- **`TileSheets/furniture` was dropped instead.** Its pieces run from 16×16 to
  whole couches with the bounds in `Data/Furniture`, so no grid cuts it without
  splitting sprites. Leaving it out beats slicing it wrongly; reading
  `Data/Furniture` would need a non-texture XNB reader and is the obvious next
  step if furniture matters.
- **A sheet is one item.** `StardewMetadata` implements `IGameMetadata` with
  `ActorFamily` returning the sheet key, so Abigail's 56 frames arrive as one
  item named "Abigail" instead of 56 one-frame items — which is what makes them
  group and generate as a single subject. It ships no table: the ids already
  carry their sheet, so every answer is computed and `AssetPath` is empty, which
  the app now reads as "nothing to fetch" rather than failing a round trip.
- **Import is now a choice.** `IGame.ImportGroups` is empty for a game whose art
  arrives in one piece, so Blake Stone shows no picker; Stardew offers its four
  families with their tile counts, since the count is the thing being decided
  about. `Project.ImportGroups` empty means all — so unticking the last group is
  refused rather than stored, because empty cannot also mean none.

Net effect on a real 1.6 install: 15,573 tiles from 268 sheets with none
skipped, down from 18,764 with six skipped, and every slice/stitch round trip
still byte-identical.

## 2026-08-12: A Tile Carries Its Shape, and Resolution Becomes a Factor

Keeping sprites whole made tiles different shapes, and the pipeline was still
built for one square size. This is the other half of that change.

- **`GameTile.Units` is a tile's footprint on the game's own grid.**
  `IGame.UnitPixels` says what a unit is worth in source pixels — Blake Stone 64,
  Stardew 16 — so a villager frame is 1×2, a portrait 4×4, a barn 7×8, and every
  Blake Stone tile is 1×1. Measured against a real install: 10,341 tiles at 1×1,
  4,374 at 1×2, 716 at 4×4, and a long tail of buildings up to 17×27.
- **A footprint rounds up; the pixels do not.** A sprite that is not a whole
  number of units is centred in its box with the remainder as padding, in both
  the C# composer and `interop.js`. Stretching a 16×24 Dwarf to fill a 1×2 box
  would look fine on the sheet and wrong in the game, which is the worst kind of
  wrong.
- **Generation resolution became `UpscaleFactor`.** A pixel size cannot serve a
  sheet holding both a 16px tile and a 112px building; a multiplier can. A cell
  goes out at `UnitPixels × units × factor`, and slicing returns each tile at its
  own size times the same factor — so the round trip is 1:1 by construction and
  the separate slice-target setting is gone rather than moved. Blake Stone's 64px
  unit at the default 8 is exactly the 512px cell this project always used, and
  old workspaces migrate their `TilePx` to the factor that reproduces it.
- **Layout packs footprints, monotonically.** A tile is never placed earlier than
  the one before it: the prompt lists cells in order and asks the model to leave
  each where it is, so backfilling an earlier gap would renumber the sheet against
  its own instructions. First-fit did exactly that and a pre-existing layout test
  caught it. With every tile 1×1 the packer reproduces the old square grid, which
  that same test now pins.
- **The slicer stopped forcing squares.** `ToTargetTile` compares a crop's aspect
  to the *target's* rather than to square — treating a 1×2 tile's tall crop as
  skew would have matted away half of every villager.

One limit worth knowing, and it is not the one it first looked like. A large
cell is fine — it is a hi-res subject. What has to fit the model is the sheet,
and at 8× every group measured stays inside 4K, Stardew's biggest building
included (3904²). Sheets go over at 16×, and they do it for an ordinary 25-tile
Blake Stone group (5216²) before a barn, so the ceiling follows the factor and
the tile count rather than subject size. The cost large subjects *do* carry is
the square canvas: `houses` needs 17×27 units and gets 27×27, so 37% of the
sheet is empty and the model paints it anyway.

## 2026-08-12: One Resolution Input, and Models Told the Size to Return

A correction and a consolidation, both from the owner pushing back on the
previous entry.

- **The 4K warning was wrong.** Measuring instead of reasoning: at 8× every group
  fits, Stardew's largest building alone included (3904²). Sheets go over at 16×,
  and they do it for an ordinary 25-tile Blake Stone group (5216²) before a barn
  — so the ceiling follows the factor and the tile count, not subject size. A
  2176×3456 cell is just a hi-res farmhouse.
- **One resolution input, not two.** The old Generated/Target pair was designed
  before the factor idea and the factor subsumes it. `UpscaleFactor` is now the
  only input and means what the workspace should end up with; what a sheet is
  *generated* at is derived from what the model can return, and the slicer's
  resampling — which the pair already relied on — bridges the two. A group whose
  grid overruns the model's ceiling composes at a lower factor and is resampled
  up, rather than failing or being cropped.
- **Models are told a precise size where they take one.** `ModelOutputSizes` owns
  the per-provider rules: gpt-image-2 takes any 16px multiple up to a 3840 edge
  and is now asked for the sheet's real dimensions instead of the nearest round
  square; Gemini takes a tier plus one of ten aspect ratios and gets the nearest
  of those, with the aspect ratio now actually sent — without it a non-square
  sheet would come back square and every cell would land somewhere it was not
  asked to. `ModelOutputSize.Exact` reports whether the reply will match, so the
  slicer knows whether it is mapping or copying.
- Snapping rounds away from zero, because the default banker's rounding put a
  1000px sheet on 992 rather than 1008 — a surprising place to lose eight pixels.

Still open: the canvas is square, so `Buildings/houses` gets a 27×27 grid for a
17×27 subject and the model paints 37% empty. Non-square canvases are the fix and
the manifest already carries width and height separately.

## 2026-08-12: Gemini's Full Size Grid

The owner supplied the real capability list, which was larger than the docs
found: tiers of 512/1K/2K/4K and fourteen aspect ratios out to 8:1 and 1:8. Two
things were wrong as a result.

- **A tier is a pixel budget, not a cap on the long edge.** 1K is 1024×1024 at
  1:1, 1344×768 at 16:9, 1536×640 at 21:9 — all about a megapixel. Treating it as
  a long-edge limit under-asked by a third on wide sheets. Dimensions are now
  predicted by spreading the tier's area over the ratio, which lands within a few
  percent of Gemini's published numbers.
- **The ratio list was ten, not fourteen, and 512 was missing.** 56 reachable
  sizes instead of 30, and the extremes are the useful part: a 3-wide seamless
  mural strip now asks for 21:9 rather than being forced square.

Ratio is chosen before tier, because they fail differently — a wrong ratio
squashes every sprite on the sheet, a small tier only costs detail the slicer can
rescale. The upshot is that gpt-image-2 is now exact for most real sheets, where
before every one was rounded to a 1024/2048/3072 square.

## 2026-08-12: Blank Grid Slots Stop Becoming Tiles

The first real Stardew import turned up three portrait tiles that looked broken —
two flat white, one fully transparent. They decoded correctly: the source cells
are blank. Sheets are fixed grids and villagers do not all have the same number
of expressions, so the spares are simply empty, and `IGameArchive.Tiles` had been
promising "slots that actually hold art" without delivering it.

776 of 15,573 tiles on a full import (5.9%) are blank. Two signals, and the third
candidate was a trap:

- **Nothing visible at all.** Definitive in any family.
- **One flat colour, cutouts only.** A cutout is a subject on transparency, so a
  single opaque colour edge to edge has no subject in it. Most sit in a tail of
  three unused frames; a few are interior rows a sheet reserves.
- **Not flat `Full` tiles.** Measuring first paid for itself here: the flat
  terrain cells are translucent water (26 of one cyan alone), plain grass and
  solid voids — 145 genuine tiles that a blanket rule would have deleted from the
  pack, against 133 flat cutouts that are all padding.

Detecting this needs the pixels, so the archive now fully decodes each sheet at
construction instead of reading only its header. Measured at 2.4s for all 268
sheets, which is cheap next to the import it precedes.

One consequence to know: an unused slot has no original to stitch from, so a
packed sheet leaves it transparent rather than reproducing its filler colour.
Safe because nothing draws those slots, and stated here rather than discovered.

## 2026-08-12: The Item Layer Arrives Filed

The first real import produced 259 items, 258 of them Uncategorized — one flat
list with no way to narrow it, which the Items panel then tried to render all of
at once. The grouping was working; the filing did not exist.

- **`IGameMetadata.Hints` replaced `ActorFamily` as what the item layer reads.**
  A `TileHints` carries the family, the category and the frame set. All three are
  hints — the user's own `TileMeta` wins wherever it says anything — and a game
  that overrides nothing gets exactly the flat layer as before, which is what
  keeps Blake Stone unchanged.
- **`ItemLayerBuilder` gained the set layer.** Category → item → frame set, with
  hinted sets created as `Variant`: a season or a location is alternative art for
  one subject, not steps through a motion.
- **A villager is one item across every sheet they appear on.** The first slug
  segment names the subject and the rest names the variant, so `ch-abigail`,
  `ch-abigail-beach` and `po-abigail` merge into one Abigail — and her "beach"
  set is fed by the walk sheet and the portrait set alike, which is the merge at
  the set layer rather than only at the item.

Measured on a real characters+portraits+buildings import: 4,583 tiles to **102
items** across Buildings (35) and Characters (67), with 62 sets — beach, winter,
jojamart, hospital — falling straight out of the file names. Buildings stay one
item each and get no sets, so "Big Shed" does not become a "shed" set on "Big".

Note for existing workspaces: the layer is only built when a project has no items,
so a workspace imported before this keeps its old flat one until it is re-imported.

## 2026-08-12: Frames Get Their Own Names

Tile ids say where a frame sits and nothing about what it depicts, and "row 5 ·
step 1/4" is a poor thing to hand an image model. Stardew ships a table that does
say — and it turned out to be readable.

- **`XnbFile.ReadStringDictionary` reads the one shape worth reading.** A
  `Dictionary<string, string>` declares two type readers; the tables with real
  structure (`Data/Characters`, `Objects`, `Furniture`) use `ReflectiveReader`
  over typed models — `Data/Characters` alone declares 23 — which would mean
  replicating each C# class's field order against a specific game build. Two
  things behind that wall are still worth wanting: `Characters.Size` would replace
  the six frame sizes measured by eye, and `Furniture`'s bounding boxes would
  unblock the sheet left out for having no grid.
- **`Data/animationDescriptions` names 217 character frames** — flute, football,
  dishes, sleep, sit down. Only the animation's **loop** is labelled: its start and
  end are the transition in and out, and flute's are both frame 0, so labelling
  those would tell a model to draw an instrument into a neutral standing pose.
  Under-labelling costs a frame its name; over-labelling redraws it wrong.
- **Portrait indices carry the community's documented expression order** —
  neutral, happy, sad, unique, love, angry, then six more. This is convention, not
  data: the `$h`/`$s` tokens in dialogue name an emotion but the index they resolve
  to lives in the game's C#, so nothing in Content states it. Past the twelve the
  label says only where the frame is.

Two mistakes worth recording, both found by measuring rather than reasoning. The
type check for a string dictionary looked for `[[System.String` twice, but the
second type argument reads `],[System.String` — so every table failed the check.
And elements of a reference type are each preceded by a type-reader index, which
this did not read; the length prefix after it looks like a plausible length, so
the parse drifted a byte per string and died several entries later. A silent catch
around the load hid the first for a while, so failures are now recorded rather
than swallowed.

## 2026-08-12: A Cell Size That Is Merely Wrong Is Invisible

Asked how the odd frame sizes were arrived at — "aren't they just sprites you
deterministically cut out?" — the honest answer is that slicing is deterministic
and *choosing the cell* is not, and the follow-up found a real bug.

Nothing in a sheet says what its cell size is. Sprites are packed edge to edge
with no gutters or header, so 64×120 fits 16×24, 32×24 and 16×30 equally well.
The game sets it per entity in its own C#: `Data/Characters`'s `Size` for
villagers, hardcoded for everything else. So the overrides were read off rendered
art, and the docs now say so rather than calling it a method.

The consequence is sharper than the admission. The divisibility check rejects
sizes that are *impossible*, never ones that merely disagree with the art —
`Characters/Junimo` is 128×128 of 16×16 forest spirits, divides perfectly by the
family's 16×32, and every tile held two Junimos stacked with nothing complaining.
Found by scanning all 268 sheets for cells with a transparent band across their
middle; Junimo was the only hit, and it is now a 16×16 override.

That scan bounds the problem rather than closing it: it only catches the
stacked-with-a-gap case, so a cell that is too wide, or too tall over touching
sprites, would still pass. Closing it properly means `Data/Characters.Size`,
which is behind the reflective-reader wall — and even that covers only villagers.
Junimo, Crow and Bear have no data source anywhere in Content.

## 2026-08-14: Native Aspect Everywhere, and a Workbench for Adjust & Apply

Stardew made tiles non-square and the UI had not caught up: every view boxed art
into squares (some stretched outright — the inspector and set thumbs forced equal
width and height), and Adjust & Apply rendered one full editor card per frame,
which at Stardew scale meant dozens of stages and no way to treat a walk cycle as
one thing.

- **`AspectStyle(key)` pins every sprite view to the tile's native ratio** — item
  grid, frame strips, inspector hero, set rows, approved thumbs, run cells, and
  the placement editor. Strips hold height constant and let width follow, so rows
  stay even. Before originals decode it falls back to the grid footprint, which
  is the same ratio or close.
- **Adjust & Apply became a workbench.** One large editor for the focused frame;
  a thumbnail picker beside it that owns selection (click, ctrl/cmd, shift-range,
  All/One). Every edit applies to every selected frame — drag moves each from its
  own start by the same delta, scale and rotation set the same value with per-
  frame pivots, aligns and match and reset run per frame, and the include toggle
  batches. Tab walks the selection when it holds several frames, all frames
  otherwise. The stage takes the tile's own shape, with pointer maths per axis.
- **The (c) and (m) alignment icons were swapped** — center-horizontally wore the
  horizontal-centreline glyph (which depicts vertical centering) and vice versa,
  on the buttons and in the help row. Swapped both.

Verified to compile and boot; the editor itself sits behind the File System
Access grant, so exercising it end-to-end is a workspace-holder's test.

## 2026-08-14: Sprite Loading Stops Fighting the Single Thread

Importing Stardew made the tab hang and sometimes die. Three compounding causes,
all in the display-URL path, none in the import itself:

- **One interop call per rendered cell.** Every cache miss fired an unbounded
  fire-and-forget encode; a terrain platter renders 1,975 cells, so one render
  pass launched ~2,000 concurrent canvas encodes, each marshalling raw pixels,
  each completion queuing on the same WASM thread the UI runs on. Now a miss
  enqueues and a single pump drains sequentially, notifying every 16 tiles with
  a yield — a big grid fills visibly while the app stays interactive.
- **The cache cleared itself into a thrash loop.** Past 1,600 entries the whole
  URL cache was wiped — and one platter exceeds that alone, so every fill
  crossed the cap, wiped what was on screen, re-missed, and refilled forever.
  Eviction is now oldest-half at 6,000, which leaves the current screen alone.
- **Every image was a base64 data URL** — the encoded PNG marshalled back into
  .NET, turned into a giant string, and diffed into a DOM attribute; thousands
  of tiles is hundreds of MB of attribute strings. Tile art is now blob object
  URLs: pixels cross interop once and stay browser-side. The price is lifetime
  management, so eviction, invalidation and the resets all revoke.

Plus the browser-native halves: `loading="lazy" decoding="async"` on grid and
strip images, and `content-visibility: auto` on item cells, placement thumbs and
platter cells — offscreen art costs neither decode nor paint.

## 2026-08-14: The Import Tested Live, and Writes Learned to Batch

First end-to-end run against a real install, driven through the user's own
Chrome (the built-in pane cannot persist folder grants; real Chrome can, which
is what makes reload-and-retest possible). The wizard, the import picker, the
locator descending into the app bundle, the categorised item layer, the merged
villagers with their beach/winter sets, and the aspect-correct grids all worked
first try. What did not was the import's write speed.

- **Per-file workspace writes measured at ~1 original/second** — four hours for
  one import. Each write is ~100ms of File System Access ceremony, paid 15k
  times sequentially, with a second interop call per tile to encode its PNG
  first. `wsWriteFiles`/`wsWriteTiles` now take a batch per interop call,
  resolve the directory once, encode JS-side and run 16 writers in parallel:
  measured ~40 tiles/s with the tab visible — the same import in ~6 minutes.
- **Chrome's occlusion throttling masqueraded as a pipeline bug.** Covered by
  other windows, the batched import crawled at 9/s in stall-burst patterns;
  fronting the window took it straight to 40/s. Documented rather than fought.
- Everything else verified live at full scale: 14,829 tiles imported, 102-item
  filed library, Abigail's beach set holding walk frames and portraits together,
  a 1,869-frame terrain item opening instantly with thumbnails streaming in.

## 2026-08-14: Generate From a Set, and the First Real Stardew Generation

Asked mid-test: "I want to be able to generate from a frame set too, without
building a layout manually in the grid." Every set row (and the spare row) now
carries a generate button that materialises a group named for the item and set,
refreshes its keys from the set, makes it active and starts the sheet — one
click. The group is reused by name on re-runs, so the set stays the source of
truth and its group is a disposable vehicle.

Then it was used for the studio's first real Stardew generation, live in Chrome:
Abigail's beach set — 29 mixed frames, 1×2 walk cells beside 4×4 portraits, the
unit-aware layout's first composite in production. Gemini returned the sheet
with the grid fully respected; slicing keyed all 29 cleanly (the purple hair
against the magenta matte — the exact case the comparison-based despill was
built for — came back with no fringe); the Adjust & Apply workbench did its
first real work (focus switching between a 1×2 stage and a square one,
shift-range selection, batch include dropping Apply 29 → 26 in one click); and
Apply landed 29 redraws in the workspace, rendering in Preview everywhere.

Also learned, the hard way, twice: never CLI-build while the dotnet watch server
is serving — it re-fingerprints the framework assets underneath it, and every
reload after that fetches a module that no longer exists. And stacked hot-reload
patches can crash Mono's metadata outright. Edit, let the watcher apply, restart
the server when in doubt.

## 2026-08-14: The Metadata Reaches the Prompt, and Delete Clears a Range

Asked where the extracted frame metadata was — "I can't see much if any of it in
the UI" — and the answer was one field short of everywhere. The extraction all
lands in `CanonicalTile.FrameLabel` ("flute", "happy", "down · step 1/4"), but
`FrameLabelPlaceholder` returned the *Constant* ("ch-abigail-beach #7"). That
placeholder is both the UI's grey fallback AND the frame's description in every
generation prompt — so the model was being told cell ids, not contents, and the
whole animation-table and portrait-expression harvest never crossed the last
seam. It now prefers the FrameLabel; set strips read happy · sad · unique
instead of beach 1 · 2 · 3; and a compact canonical line (kind · in-game label
· slot) shows wherever a single frame is edited.

Also asked for: removing a range of selected cells from a sheet. The platter
already had shift-range and ctrl-multi selection; it gained RemoveSelected, a
focus-carrying wrapper, and the macOS delete key (Backspace, plus forward
Delete) — verified live taking Abigail · beach from 29 to 25 in one press.

Dev-loop fact learned from the owner: after every server restart the page runs
the OLD build until the yellow Update button is pressed — the dev service worker
waits on purpose. "My change isn't showing" starts there.

## 2026-08-14: Sheets Belong to Their Sets, and the Inset Undoes Itself

Three owner requests in quick succession, all landed live against the running
test workspace.

- **"I don't want to continue using the redraw sheet as named groups."** The
  generate-from-set flow had materialised groups named "Abigail · beach" into the
  group dropdown. Sheets are still `TileGroup`s underneath — the whole pipeline
  runs on groups — but a group with `OwnerKey` set is its set's panel: hidden
  from the dropdown, shown as a closable chip, keys refreshed from the owner on
  every open, and the set's button now opens the panel rather than firing a
  generation. Legacy named sheets are adopted by name so no twins linger.
- **"Unassigned should also open into the frameset column."** The spare row was
  the one row that could not open in the set column; now it does, with frame
  labels editable and no set chrome, because it is not a set.
- **"I want the inverse scaling applied automatically in Adjust & Apply."** The
  inset (pad = max(4, W/10) per side) is undone implicitly by content matching —
  except when the original fills >85% of its cell, where ComputePlacement
  declines and identity left full-cell sprites at the inset size: a 16px-wide
  walk frame arrived at two thirds. The auto placement now defaults to the
  analytic inverse — scale (W+2·pad)/W with offsets cancelling the pad and the
  vertical centring — so sprites land at native size and Reset returns there,
  not to the undersized identity.

## 2026-08-14: The Group Dropdown Goes Away Entirely

Follow-through on the same thread: **"I don't want to keep named redraw sheet
'Groups' at all"**, then **"the layout view just becomes step 1 in the 3 step
workflow."**

- The header's group `<select>` and the create-group "+" menu are gone, and with
  them `NamedGroups()`/`AddGroup()`. A redraw sheet opens from its frame set (or
  the spare row) and the header only ever shows that one open sheet — a closable
  chip when open, a hint pointing at the item column when not. `TileGroup` stays
  as the engine underneath; it just has no user-facing existence of its own.
- Ownerless groups with no tiles and no revisions are swept on workspace load.
  Ones still holding revisions are kept invisible so adoption-by-name can claim
  them when their sheet next opens — verified live: Abigail · beach reopened
  with its applied revision intact ("revisions: 1").
- The three bars now name their place in the one workflow: "Layout · step 1 of
  3" beside the chip, "step 2 of 3" in Review & Revise, "step 3 of 3" in Adjust
  & Apply. Steps 2 and 3 only render while a job is in Ready/Placing state —
  the labels sit inside those pre-existing branches.

## 2026-08-14: The Restore That Copied the Workspace Into Itself

"It is loading incredibly slow." Measured before touching anything — a
sampler polling the loading overlay's step text through a live reload — and
the modal itself turned out to be ~10s. The minutes people actually sat
through were three different things stacked up: a wedged dev server that
could not serve the module graph at all, the one-time originals backfill
after the first import was interrupted, and two genuine per-boot wastes:

- **Every restore re-wrote all 269 source XNBs into `source/`** — the very
  folder they had just been read from. "Copying game data into the
  workspace…" on a pure reload was the tell.
- **The decode-all pass ran on every load** even when there was nothing to
  persist, grinding 14,829 tile slices through the single WASM thread in
  200-tile bursts exactly when the URL pump was trying to fill first thumbs.

The data now remembers where it came from: `GameDataRoute.Workspace` marks a
restore, which skips the mirror write, and a complete `originals/` skips the
eager decode — tiles decode lazily on first sight (the archive's one-sheet
cache keeps that cheap per sheet). An incomplete mirror still falls through
and heals, which is what an interrupted import needs. Restore measured after:
"already up to date" at 671ms past WASM boot, overlay down at ~4s, platter
and thumbs filling on demand.

## 2026-08-14: The Unassigned Grid, and Why a Drop Took Ten Seconds

Three complaints in one message: the Unassigned row still did not open the set
column, filing frames into sets needed to be easier than one-at-a-time drags,
and drag-and-drop was "very laggy... like 10 seconds after dropping for it to
actually resolve."

- **The column never opened because of one missing condition.** `SelectSpare()`
  set its flag and cleared `SelectedSet` — and Home.razor's column gate checked
  `SelectedSet` and `ReferencesSelected` only, so the column closed instead.
  The SetPane branch behind it had been right all along.
- **The ten seconds was the dragover flood.** Every dragover event — they fire
  continuously under the cursor — marshalled into interpreted WASM and most
  re-rendered a large pane for a highlight class. The events queued faster than
  they drained, so the drop sat behind hundreds of stale dragovers. All
  dragover handling moved to a JS delegate (allow-drop + highlight at native
  speed, `data-dnd` marks our drags); Blazor keeps dragstart and drop only. A
  drop now resolves in about a second on the 14.8k-tile workspace, and that
  measurement was taken with a polling loop competing for the same thread.
- **Filing became a grid with a selection.** The spare frames render as a
  selectable grid (click / ⇧ range / ⌘ toggle). The selection moves as one
  payload: dragged onto a set row, "Create set from N frames" (lands in the set
  column ready to name), or "Move to" any existing set — all through new
  batch-shaped `AssignFrames`/`CreateSetFromFrames`, one notify per move.
  Proven live: four flute-labelled frames became a named "Flute" set in two
  clicks; two frames dropped into it and back out through the real handlers.
- **Lazy decode met its access pattern.** The restore fast path made first
  sight decode a tile's sheet on demand — but on-demand arrives interleaved
  across sheets, and the archive's single-slot texture cache re-paid a full LZX
  decode per flip. It now keeps the last four decoded sheets; the per-tile
  cache above it takes over from there. 130/130 tests still green.

Also relearned the hard way: two stacked hot-reload patches orphaned an
in-flight JS interop promise and the URL pump awaited it forever — every thumb
empty, thread idle. A patched page is suspect; reload before diagnosing.

## 2026-08-14: Every Set Gets the Grid

"I like that unassigned grid view... can you make all the actual framesets have
the same behaviour?" The spare view's grid became THE frame view: one
`FrameGrid` render fragment serves the spare frames and every named set —
same selection (click / ⇧ range / ⌘ toggle), same multi-frame drag payload,
same right-click menu. The menu got owner-aware: "Move to" lists every set
except the one showing, plus "Unassigned" when a set is open.

Order needed a new home once the handle rows died: a set's grid cells are drop
targets (drop the selection on a cell to insert there) and a "move to end"
tail appears while a drag is live. Verified live on the owner's own Flute set:
last frame dropped onto the first cell landed at the front, dropped onto the
tail went back — original order restored exactly. Frame edit mode is gone with
the rows; only references still have an Edit toggle, and the set column's Edit
button now shows only for them.

## 2026-08-14: A New Space for Identity — the Primary Frame

New worktree (claude/primary-frame-refs, port 5613) for three asks, all about
generations knowing WHO they are drawing:

- **A primary frame per item.** Right-click in the frame grid → "Make primary
  frame". It gets a ★, fronts the item card instead of frame zero, and rides
  along with every generation.
- **The prompt now carries the author's words.** Item descriptions land in the
  sheet map as "About this subject:", and every frame set with cells on the
  sheet gets a line — name, kind spelled as intent, its cells by coordinate,
  and its description. TileItem.References had a comment promising they would
  replace the group-level character ref "until that migration" — this is that
  migration arriving: primary frame plus references attach per item, after the
  style refs, with ItemsOn/PrimaryFrameOf as the one walk both the prompt text
  and the attachment list share.

Dev-loop note: the 5613 launch entry lives twice — committed here with a
relative path, and uncommitted in the stardew worktree with an absolute
project path, because the preview runner reads launch.json from the session's
launch directory. Also: a fresh page load can trip Mono's hot_reload
component (hot_reload.c:847) when the server has stacked deltas from a rapid
edit run — restart the server, not just the page.

## 2026-08-15: "Revision failed: Out of memory"

First real-workspace session on 5613 hit it. The csproj says 1GB initial /
4GB max heap — but Emcc* settings only bind when the native runtime is
relinked (publish/AOT); `dotnet watch` serves the prebuilt runtime, which
starts small and grows to its own ~2GB default. A live probe of the runtime
heap read 67MB on a fresh page: the ceiling was never ours. The revise path
then stacked full-canvas buffers: annotated PNG + attachments held across the
call, two decodes, a defensive clone inside CompositeRegions, the re-encode —
while every Ready job from the session pinned its full-resolution RawPng
forever, tab open or not.

Three cuts, no behaviour change:
- CompositeRegions blends in place (single caller owned both buffers; the
  clone bought nothing). 130/130 tests unmoved.
- ReviseJobAsync drops the attachment list and annotated sheet before the
  pixel work, releases the revised decode before the encode, and no longer
  pins the composite on job.Sheet — slicing re-decodes from RawPng on demand.
- CloseJobTab retires Sheet/RawPng for Ready jobs whose sheet is archived;
  OpenJob already reloads from SheetFile, and the apply path already did this.

## 2026-08-15: The Pixel Budget gpt-image-2 Never Mentioned

A real generation came back "Invalid size '592x592'. Requested resolution is
below the current minimum pixel budget." The resolver knew gpt-image-2's two
published shape rules (16px multiples, ≤3840 per edge) but not its budget:
width×height must sit inside 655,360–8,294,400. That window cuts both ways —
the 592² sheet was under the floor, and 3840×3840 (each edge legal, and what
the planner treated as the ceiling) is over the top; the largest legal square
is 2880². One uniform scale now lands any sheet inside the window — small
sheets are asked for LARGER and the slicer maps the reply back, the same
contract a Gemini tier has always had — and MaxEdge reports the square
ceiling the pixel budget actually allows, so canvases are planned inside it.
One pre-existing test had encoded the bug as a feature (2464×3840 "asked for
verbatim" — 9.46M pixels, the API would refuse it); now 134/134.

## 2026-08-15: The Slicer Learns to Cut Where the Edges Actually Are

The owner brought a generated Alex portrait sheet the slicer had ruined: "it
cut this one where it 'should've' been, but not where its edges actually
were." Measured against the plan, the model had kept the columns almost
exactly and let the rows wander — heights of 404–472px against a planned
~384, one row 30% oversized and 35% off-centre, bottom edges disagreeing
within a single row. The old detector searched half a gutter from the plan
and abandoned detection at 8% disagreement, so precisely the sheets that
needed adapting got the blind proportional cut.

Detection now works in runs: bright spans in the projection profile, split on
the dark gutters the model was told to keep (only single-pixel gaps mend —
two dark columns is a gutter, even one squeezed to a sliver), the run
overlapping the plan most wins, and rows are profiled only inside the chosen
columns so a diagonal neighbour cannot vote. Matte-backed cutouts search
±half a cell and accept 45% size / 40% centre disagreement — a merged pair of
cells reads ~110% oversized, so the gate still catches the one failure it
exists for. Walls keep the old half-gutter window and 8% gate.

Rescue proven on the actual file: a harness ran alex.png through the real
slicer — 11 of 11 portraits cut clean on their own matte, the only fallback
the genuinely empty twelfth cell. 137/137 tests, three new: a drifted cell
followed, a neighbour not swallowed across a 2px gutter remnant, a wall
still strict.

## 2026-08-15: Joined Cells Compose as One Sprite

The Bear's walk sheet came out with a band of magenta straight through every
bear. Bear frames are really 32px wide, so the ch- family default slices each
into two 16x32 halves; the owner joined the halves in the platter — which
rendered whole bears — and then the composer matted and inset each HALF into
its own cell, splitting on the sheet what the join had put together. The
compose path never consulted Seamless at all.

Composing now regroups the manifest's cells (SheetComposer.ComposeGroups):
each butted seamless run is one group, stitched on a shared baseline
(StitchRun) and matted/inset once across the run's full rectangle. Nothing
downstream changes: the run slices proportionally as before, and a member's
crop lands ~80% full — under the 85% identity gate — so content matching
places it without any new inverse-inset arithmetic.

Deliberately NOT fixed here: a Bear CellOverride (32x32) would slice whole
bears at import, but changing the grid re-mints tile ids on the next restore
and orphans everything filed against the halves. That override should land
together with a re-import the owner chooses to do, not silently under a
workspace that has work in it. 139/139 tests.

## 2026-08-15: The Wide Beasts Become Whole

"Yeah fix the bear imports to be full bears." Bear frames are 32x32; the ch-
family's 16-wide grid halved every one, and neither existing safeguard could
see it — the sheet divides cleanly, and the Junimo gap scan finds empty
half-cells, not butted ones. A boundary-crossing audit over every character
sheet settled it with real evidence: on Bear, art crosses the 16px column
lines for 41% of edge pixels and the 32px lines never (0.0%, both axes).

Five sheets met the strict rule (≈0% crossing at 32 on BOTH axes) and got
32x32 overrides: Bear, IslandParrot, raccoon, mrs_raccoon,
SeaMonsterKrobus. Three more read 32 wide but have no quiet height line —
Gourmand, TrashBear, the shadow-figure sheet — so they stay on the family
grid, where joining halves now composes correctly anyway. Clint gets flagged
by width alone but genuinely mixes 16-wide walk frames with wide forge
frames in one sheet; a uniform grid cannot hold both, so he keeps 16x32.

Changing a grid re-mints those sheets' tile ids on the next load, which
found a landmine in the restore fast path: the originals-completeness check
was COUNT equality, so the old half-tiles' leftover PNGs would have read as
"incomplete" and forced a full 15k-file rewrite on every boot forever. It is
containment now — every needed file present, extras ignored. 144/144.

## 2026-08-15: Adjustments That Never Expire

Three quality-of-life asks:

- **Applying no longer ends the session.** The keyed frames were already
  archived under jobs/<id>/ — apply now snapshots the transforms too
  (PendingPlacements survives on the Done job), and clicking an applied job in
  the rail reopens it straight into Adjust & Apply. Tweak, apply again, get a
  fresh revision — small per-frame corrections stay possible at any later
  time. The history sync and apply share one PlacementRecordsOf.
- **A trim slider joins the workbench.** 0-24px erased (never cropped —
  cropping would shift every transform's frame of reference) from each edge
  of the keyed art, for ghosted box edges the keyer leaves behind. Batch like
  every other control; preview updates on release; persists per frame.
- **The approved-frames ref is opt-in per frame now.** It attached every
  approved frame unless each was clicked off — with a big library that meant
  25 stale references on every generation. ApprovedRefIncluded starts empty.

## 2026-08-15: Cut It Yourself — Manual Slice Mode

The counterpart to the adaptive slicer: when no automation can read a sheet,
the owner asked to "place the slice lines and mark the background segments to
key out... and mark which cells map to which frames."

"Manual" on any Ready sheet opens the cut editor. Lines seed at the planned
cell edges and drag onto the real ones (+ col / + row adds a line in the
widest gap, alt-click removes one); an eyedropper samples extra key colours
off the sheet itself — magenta starts present, and the grey box the model
sometimes draws around the matte was the motivating second colour; every grid
cell carries a dropdown naming its frame, seeded row-major from the manifest,
and unmapped cells (the gutter slivers a line grid honestly produces) are
simply not cut. Slice cuts along the lines, keys through KeyManual — full
matte key for magenta-family colours, then a border flood that matches any
named colour and traverses already-keyed pixels, so a box inside the matte
falls too, while same-grey art in the interior survives — and hands ordinary
placements to Adjust & Apply. The auto and manual paths share one
BuildPlacementAsync, so from the workbench on nothing knows who cut.

146/146 tests, including the two keying geometries: grey box around the
matte (box keyed, interior grey art kept) and box inside the matte (flood
crosses the keyed ring).

## 2026-08-15: The Library Goes Still, and the Pump Goes Wide

A batch from live use:

- **Two more beasts import whole.** Gourmand and TrashBear dodged the
  boundary audit — their fat frames touch the 32px lines — so the sheets were
  rendered and looked at: both are clean 32x32 grids, both now overridden.
  KrobusRaven (a junk drawer with a banner), the shadow-figure sheet (two
  bands of DIFFERENT heights), and Clint rows 5-11 (wide forge frames on a
  standard walk sheet) were confirmed by eye as un-griddable: their wide
  sprites are platter joins, which compose whole since the run fix.
- **The library and item preview are still images now.** The grid's 450ms
  animation timer re-rendered the whole library and demanded a fresh URL per
  animated item per tick — the single biggest source of "really laggy" — and
  the inspector's 150ms cycler did the same to its pane. Both show one frame:
  the primary when chosen, else frame zero. The one animation left lives at
  the top of the set column, cycling only while an Action set is open.
- **Cards consume their sprite's footprint.** A 4x4 portrait spans 4x4
  library cells (dense grid flow backfills the holes) instead of squishing
  into a single cell; width caps at the column count, height at 6.
- **The URL pump batches.** One interop call now builds 24 tile URLs (8-wide
  concurrent encodes browser-side) where each URL used to pay its own
  marshal-and-hop — several hundred per screenful, and that overhead, not the
  encoding, was most of the pump's time.

## 2026-08-15: Row Bands — the Un-griddable Sheets Get Honest Rows

"Did you at least adjust the cutouts of the shadow figure so I can join them
in app?" No — and the question exposed that the earlier "joins still work
there" claim was wrong. On the family's 16x32 grid, the shadow sheet's
walkers' feet and the big forms' heads land in the SAME grid row: single
tiles hold pieces of two different sprites, and horizontal joins can never
reassemble parts stacked vertically.

The fix is rows with their own heights. Measured from the art's own empty
gaps (row alpha profiles): the shadow sheet is a 48px walk band over an 80px
band with a clean gap at 48-52; KrobusRaven is [32, 32, 40, 56] — ravens,
watermelon-hat Krobus, witches with shadows, then the banner row — verified
by rendering both sheets with the proposed lines drawn on. RowBandOverrides
in the catalogue, band-aware slicing in the archive (each row's own height,
units from its own band), and SheetLayout.RowBands carried through TargetOf
so the pack rebuilds the same rows. Every figure now slices into side-by-side
halves within ONE row — exactly the shape the platter's joins put back
together, and the banner is an eight-half run.

152/152, including a banded fixture round trip. The fixture's first draft
died to the flat-cutout blank rule — uniform bands read as padding — which
is the rule working.

## 2026-08-15: The Sheet Moves Into the Set Column; the Main Window Is Jobs

The owner's restructure, in one move:

- **Sets became cards.** The item column's set rows — name bar plus a frame
  strip each — are now still cards on a grid, the library's own grammar: one
  first-frame image at its footprint (capped 2×2), pills in the corner, drop
  target for frames dragged from the set column's grid. The spare card is the
  drop that unassigns. The strips, and the per-row sheet buttons, are gone.
- **The redraw sheet lives with its set.** A [Frames | Sheet] segmented
  control tops the set column; Sheet renders the whole Layout step — platter,
  joins, character ref, approved frames, prompt, Effort, Generate, revisions —
  through a new SheetPanel component, extracted verbatim (markup and code)
  from the main window. The main window is now only for jobs, with an
  empty-state hint when none is open, and its Grid tab is gone.
- **Zooms zoom grids, nothing else.** Column 2's − / + resize set-card cells,
  column 3's new − / + resize the frame grid; the item hero pinned at 144px
  (the old zoom's minimum), the Action preview at its 96px.

152/152 tests; the app boots clean. The extraction left Pct behind for the
job side's region maths and took everything platter with it.

## 2026-08-15: Joins Move to the Frames, and Grow a Second Axis

The owner's refinement pass over the restructure, in one sweep:

- **Joins are authored at the frames level, in both directions.** FrameJoin
  lives on the FrameSet (right-click a contiguous selection in the frames
  grid: "Join left/right" or "Join above/below"; un-join from inside one) and
  mirrors onto the owned sheet on every open. The whole pipeline learned the
  vertical case: the packer stacks a vertical run (butted, no gutter,
  SeamlessVertical on the cells), StitchRun stacks members for composing, the
  slicer cuts the butted axis proportionally and detects the free one, and
  the prompt writes a vertical-strip CRITICAL clause. Joined cells wear an
  ↔ / ↕ mark. Old persisted SeamlessRuns migrate on load.
- **The sheet view slimmed to its platter.** The chip, step label, character
  ref, Effort slider, Join button and group prompt are gone (prompt context
  is the item/frameset metadata now); Sort, Copy, Download, Import and
  Generate live in the set column's title bar while Sheet is showing.
- **Sheet order writes through to the set.** Reordering platter cells (or
  sorting) reorders the owning set's frames — the sheet refreshes from the
  set on open, so an order that lived only on the sheet would have reverted.
- **Titles name their subject.** "Item: {name}" and "{Kind}: {Name}"; the
  Item panel lost Edit and Animate (cards drag to reorder directly, nothing
  in the library cycles), and the platter's cell size follows the set
  column's zoom, so − / + resizes both faces.

154/154, including the vertical join's packing, stacking and regrouping.

## 2026-08-15: Flip to the Input, and the Prompts Say Upscale

Review & Revise gains an **Input** button: the pending canvas flips between
the generated result and the composed sheet it was asked to upscale, for
judging alignment against the original art and the expected layout. The
input archives beside the result (generations/input-*), rides the job
record, and its preview builds on first flip — jobs restored from history
read the archived copy.

Seven owner-directed prompt updates landed verbatim: the task is "Upscale
this sprite sheet" now (not redraw-to-be-upscaled); registration lines hold
in BOTH axes at relative size; cell edges are continuation-compatible on
every side; the primary frame guides general appearance while composition,
framing and layout come from the sprites being upscaled; approved frames
ask for consistency rather than exact match; the magenta fill must reach
each cell's bounding-box edge; and the front-facing re-positioning
paragraph is gone entirely.

## 2026-08-15: Joins Behave Like Joins

The Baby's throw sheet told on three gaps at once: only the pairs that
happened to sit adjacent in the set actually stitched on the composed sheet
(the join menu's contiguity gate silently blocked the rest), the platter
showed a rounding hairline between vertical members, and the frames grid
did not show joins at all.

- **Any selection joins.** A join demands adjacency, so joining IS an
  ordering statement: the members pull together at the first member's slot
  in their current relative order, and the join lands validated. The
  contiguity gate is gone.
- **The frames grid renders a join as one merged cell** — members butted
  row or column with zero gap, dashed accent border, one label, the ↔/↕
  mark. Clicking or dragging any member selects and carries the whole join.
- **Vertical runs on the platter are one strip now** — a flex column like
  the horizontal strips have always been, so no per-cell percentage
  rounding can open a hairline between stacked members.

## 2026-08-15: A Join Is One Virtual Sprite

The Baby's throw sheet caught the deepest bug of the join work: the composed
input LOOKED right (no gutters) but each member was inset and aspect-fit
into its own half — the hat sat at the bottom of the top half instead of the
pair being one stitched image. Root cause: ComposeGroups sorted cells by
CellIndex, and a VERTICAL run's indexes are a whole row apart — other cells
sorted in between and silently broke the group. The platter iterates list
order, which is why it looked correct. ComposeGroups and the prompt's strip
clause now follow list order (the packer emits members consecutively), with
a test that interleaves indexes on purpose.

And joins became the virtual single sprite the owner asked for:
- One stitched image (built by the URL pump, redraw-aware) stands for a join
  everywhere: the frames grid's merged cell, the Action animation preview
  (which now steps by units — a join is one step), the item hero, the set
  cards and the library cards.
- Joins survive refiling: a join whose members all travel moves WITH them to
  the target set, and every selection gesture — click, drag, right-click —
  expands to whole joins first.
- The "click selects · ⇧ range · ⌘ toggle" help line is gone; the gestures
  are idiomatic.

## 2026-08-15: Joins Align as One, Split at the Bake

Step 3 was splitting joined pairs back into member tiles at slice time — but
the parts need aligning TOGETHER first, as the owner put it. The slice now
iterates compose groups: a joined run cuts as ONE box spanning the run,
keys once, and aligns against the stitched originals (its own ghost URL);
JoinKeys/JoinVertical ride the placement and its persisted record. Only at
apply does SplitJoinedBake cut the baked image back into member tiles —
sequential crops at each member's native footprint, matching StitchRun's
own geometry — with per-member redraws, versions and baselines. The Baby's
16 split thumbs become 8 whole ones.

Two flips joined the family: **Original** in the step-3 editor header swaps
the focused frame between its redraw and the original art, and step 2's
input flip was renamed Original to match.

## 2026-08-15: The Editor Takes the Join's Shape

The joined placements arrived whole but the editor stage and the picker
thumbs still sized themselves from the LEAD member's aspect — a 22x16 half
— squeezing the stitched 22x32 baby into the wrong box. The placement's
true shape is its own KEYED art: stage, wall stage, thumbs and the drag
maths (StageHeightPx) all read the keyed dimensions now, so a joined
placement gets the joined aspect, and singles are unchanged by identity.

## 2026-08-15: Approved Frames Speak in Virtual Units Too

The approved-frames strip still showed hat halves and body halves as
separate thumbs. It now lists VIRTUAL units: a join whose members all have
redraws is one stitched thumb, toggling every member together, and the
attached reference grid stitches each included join from its members'
in-memory redraws — the model never sees the halves.

## 2026-08-15: The Prompt Learns to Say Less

The owner pasted a compiled prompt and the noise was undeniable: the subject
name repeated on sixteen cell lines, the composition rule stated three ways,
two overlapping magenta paragraphs, an items section restating the cell list
— and sixteen degenerate "cells (1,1) through (1,1)" CRITICAL clauses from a
strip-grouping loop that still tested horizontal adjacency on vertical
joins.

The rewrite is five labelled sections: STYLE, SUBJECT, IMAGES, SHEET RULES,
CELLS. The deep change is CELLS: one numbered line per VISUAL cell in
reading order (sorted by top edge then left), where a joined run is simply
one cell — exactly what the composed sheet shows the model. The join, the
grid, the unit sizes and the coordinates are all internal bookkeeping the
model never needed; each rule now appears exactly once; the strip clauses
are deleted outright because there is nothing left to warn about. Roughly
2,900 characters became ~1,300 on the sheet that prompted it.

## 2026-08-15: The Lightbox Becomes a Column

The frame lightbox — a modal over everything, with its own label, role and
version fields — is gone. In its place: a FOURTH column that appears when a
frame is selected in the frames grid, showing just the sprite, large. No
title, no fields; columns two and three are still open and already say what
it is. Joins show whole, as ever. Clicking frames in column three switches
the preview; the arrow keys walk the grid like a d-pad (left/right wrap
line to line and around the ends; up/down go by real cell geometry, since
merged join cells break any columns-count arithmetic); Esc or the × closes.

The column's one button is Edit: it reopens the job that baked the frame
straight into Adjust & Apply, landed on that very frame — the newest
placement session holding the key, joins matching through their members.

The shell also learned who owns the width: the library tree's columns never
squash. The jobs workspace takes whatever is left, and below a usable
width it hides outright (a container query on the main pane) — the tree
covers it, and past the viewport the tree itself scrolls. The lightbox
survives only for style references. Casualties, noted: the per-frame Role
select and version chips lived only in the dead lightbox; single-frame
items keep theirs in column two.

## 2026-08-15: The Preview Toggle Comes Back to Life

The Preview button looked dead: item hero, set cards and frame grids kept
whatever art they had. Two cache truths behind one symptom. The URL pump
read the LIVE toggle while building "|r"-keyed entries — so entries still
queued when the user toggled Preview off (the natural second click when the
first showed nothing) drained as originals cached under redraw keys,
poisoned until eviction. And the join composites carried no toggle in their
keys at all: one shared "join|…" entry froze every joined frame at whatever
state pumped first.

The cure is one principle: a pumped image is a pure function of its cache
key. GetDisplay split — the toggle stays at the door, the redrawn-form body
(RedrawnDisplay) feeds the pump. GetJoinUrl picks its key at request time
like GetUrl always has, reusing the ghost's stitched-originals entry when
Preview is off. Invalidation now sweeps composite join keys by membership,
so an apply reaches joined frames too. The approved strip gets its own
"joinr|" raw-redraw stitch — approved art should never follow a display
toggle.

## 2026-08-15: The Double Join

Horizontally joined pieces needed to join vertically — a banner is rows of
runs, and a flat member list with one orientation cannot say that. So every
join became a grid: FrameJoin.Columns makes Keys row-major (0 keeps the old
flat meaning), and a horizontal run is just one row, a vertical run one
column.

The packer places grid members at prefix sums of column widths and row
heights, butted on both axes — and stamps each run member with its lead key,
because grouping by geometry cannot survive a grid: the second row starts
below-left of the first row's end, exactly where an unrelated flush
neighbour might sit. ComposeGroups follows the stamp on new manifests and
keeps the old walk for stored ones. StitchGrid assembles rows then stacks
them; the bake split inverts it, row bands off the top then columns out of
each band; join URL keys carry their column count.

Authoring is the same two menu items: selecting equal-width horizontal runs
and joining above/below stacks them into a grid (equal-height vertical runs
butt side by side the same way); the merged cell wears ⊞. Un-join dissolves
the whole grid back to singles.

## 2026-08-15: The Magenta Is Optional

Manual slice seeded #FF00FF as its first key colour and a guard kept the
list from ever going below one — so the default could be swapped but never
simply removed. The guard is gone: any swatch clicks away, magenta
included, and an empty list is a valid session meaning "key nothing" — the
cut frames keep their pixels untouched, which is exactly right for a sheet
with no matte. The eyedropper re-adds any colour, magenta included, by
sampling it.

## 2026-08-15: Reach — the Fray Eater

An accurately sampled key colour still left a frayed halo: the anti-aliased
edge pixels sit NEAR the background colour, outside the flood's fixed ±45
per-channel tolerance. The tolerance is now the session's own — a "reach"
slider in the manual toolbar (0–120) — and the whole iterate loop closed
with it: the manual session no longer clears at slice time, so the
workbench's Back drops straight back into the editor with lines, colours,
mapping and reach intact. See fray, Back, raise reach, Slice again.

## 2026-08-15: The Ghost Job

Placeholder names pasted into the data ("<ItemName>") surfaced a restore
hole: a Ready job whose sheet was never archived restored as Ready with no
pixels to show — and the review pane needs pixels, so NO pane rendered.
A tab with nothing in it and no Dismiss anywhere: unclearable by design,
accidentally. Ready-with-no-SheetFile now restores as Interrupted, whose
card has always had a Dismiss button. The owner's stuck workspace was
cleaned by hand (ghost record out of JobHistory, the stranded group
renamed from the placeholder), with a timestamped backup beside it.

## 2026-09-11: Variants Replace PairRole, on the Grid

Two branches had grown two models of the same fact. `frame-pairing` (August 12)
deleted `PairRole` and `LightSourceKey` in favour of game-declared variants —
a frame is a form of another frame, holds no position of its own, and renders
stacked in its base's cell. The month of work after it (fifty-one commits:
joins, the grid, the fourth column, the prompt rewrite) was built on the model
it deleted. Git saw five files in conflict; the truth was a port.

The decision was the August argument's: `PairRole` was Wolf3D's taxonomy in the
shared model, and variants are the game's to name. So the merge keeps the
variant model whole — Core, the state API, the one-shot migration — and
re-expresses the pairing gestures in the grid the later work built: a paired
form stacks under its base in the frames grid cell; a lone frame in flight
shows a ⇵ badge on every cell it could pair with, and a drop there opens the
form chooser inline above the grid (or pairs at once when the axis has one
form); the right-click menu pairs the other selected frame to the base and
unpairs what hangs off it. The fourth column stacks base and forms at one size.
Sheets treat the two forms as the old roles did: derived stays off, own-art
rides beside its base lightened, and the prompt's CELLS line still says "match
its lighting". Stardew declares no axis, so none of it appears there.

The row-based pane the August branch drew its chooser and paired rows into no
longer exists, so those parts were not merged but redrawn. Verified against the
real workspaces before committing: `Role` is an int on disk everywhere and
`LightSourceKey` a string, which is exactly what the shim reads.

## 2026-10-01: GPT Image 2.5 Joins the Roster

OpenAI's GPT Image 2.5 (8 September 2026) ships as two API models:
`gpt-image-2.5-sunburst`, positioned for editing precision — the closest fit
for an upscale that must keep every cell in place — and `gpt-image-2.5-flare`,
the faster default. Both are in the picker. OpenAI documents them with
gpt-image-2's exact size rules, so the existing `gpt-image-2` prefix already
routed them through the precise-size path; a test now pins that, since a prefix
change that dropped them would have passed everything else. They add two
quality tiers, `xhigh` and `max`, offered for the 2.5 ids only. Google shipped
nothing new since Nano Banana 2; `gemini-2.5-flash-image`, now deprecated,
left the picker.

Measured: build clean, 163 tests passing. Not yet measured: whether either 2.5
model beats Nano Banana Pro on real sprite sheets, which only a generation run
will show. Documented but untried here: transparent backgrounds on 2.5, which
could one day replace the magenta matte.

## 2026-10-01: Refusals Stop Being Silent

Pressing Generate with Sunburst selected did nothing. The cause was older than
the model: `SetStatus` only raises the banner for messages it classifies as
errors (a leading ⚠, or "failed"/"Could not"), and Generate's guard messages —
missing API key, no group with tiles — matched neither, so a refused Generate
changed nothing on screen. Switching to an OpenAI model is exactly what trips
the key guard, since only one workspace (sdv-test) holds an OpenAI key. The
same flaw hid Revise's two guards, the frame preview's Edit refusal and manual
Slice with no mapped cells; all six are now ⚠ warnings. Inferred, not
observed: which guard fired for the owner — the Chrome extension was
disconnected, so their console could not be read.

## 2026-10-01: No Client Deadline on Paid Requests

A Sunburst generation sat on its spinner for over six minutes. The app's
`HttpClient` carried .NET's default 100-second timeout, shorter than a large
high-quality OpenAI generation takes; the timeout surfaced as a
`TaskCanceledException`, which `IsTransientApiError` counted as transient, so
the whole paid request was re-sent up to three more times — about 7¾ minutes
and four billed generations for no image, since the provider finishes and bills
an abandoned request. The retry notice was hidden by the same status rule as
the refusals. Now: every paid request has an explicit five-minute limit (the
owner's floor) and fails loudly when it passes, never retried; the running card
shows when it will give up. Retries remain only for replies the provider does
not bill (429, 5xx), each written on the running card as well as the banner —
never silent, even with banner errors hidden. Inferred,
not observed: that this run hit the timeout rather than a genuinely slow reply —
the timeline fits, but the owner's console was not readable.

## 2026-10-01: Next Is Never Silent

Next did nothing on a second Summer Portrait sheet while the first sat in
Adjust & Apply. Measured: both result PNGs are sound (2320×2320 RGB, same
manifest of 11 cells), the first job sliced fine, and every tab route reloads
a sheet's bytes. Not determined: which of Next's three silent outcomes fired —
a guard returning without a word, progress reported through a status the
banner hides, or an exception mid-slice (the likeliest candidate being browser
memory, with the other job's full-size placements resident). Rather than guess,
Next now shows progress on the button itself ("Slicing 3/11…", disabled while
running), explains each refusal as a ⚠ warning, and turns any failure into a
⚠ warning naming the cause — with a specific note when it is out-of-memory —
plus the full exception in the console. The job stays in review either way.

## 2026-10-03: Sign in with ChatGPT

OpenAI opened plan usage to third-party apps at DevDay (29 September): a
Plus/Pro user authorises an app to run requests against their plan, under a
weekly per-app cap. Added as an alternative to the OpenAI key, at the owner's
direction, knowing image generation is excluded today — the target is the text
assists for organising and naming sprites.

Shape decided by two protocol facts. The callback must be exactly
`http://127.0.0.1:{port}/auth/callback`, so sign-in is shown only on a studio
served from 127.0.0.1 (the owner chose this over a paste-the-URL fallback for
other hosts). The callback opens a fresh app instance with no workspace, so it
hands the URL to the studio tab through localStorage and closes.

Measured: OpenAI's token endpoint and `/v1/responses` both allow cross-origin
browser calls (preflight from a 127.0.0.1 origin), so no backend is needed; a
real browser sent the generated authorize request straight to OpenAI's sign-in
page, not an error, so the client, redirect, scope and PKCE parameters are
accepted. Not yet observed: a completed sign-in, token refresh, or a plan
response — those need the owner's account. Tested offline: PKCE against RFC
7636's own vector, the 127.0.0.1 gate, callback/state validation, ID-token
claim checks, refresh carry-over, the SSE reader and the usage-cap error.

## 2026-10-03: A Desktop Shell, Because the Plan Backend Forgot a Header

Sign in with ChatGPT completed in a browser, then the plan Test failed with
"TypeError: Failed to fetch". Measured with the owner's real token: plan calls
succeed (200) but OpenAI's successful plan responses carry no
`Access-Control-Allow-Origin` — error responses and API-key responses do — so
Chromium withholds them from any web page. OpenAI's gap; the browser build
cannot work around it.

Two routes were weighed. Electron wraps the unchanged web build (it ships the
Chromium the studio depends on) and fixes the header in its main process;
Blazor Hybrid would run the C# natively, removing the WebAssembly memory and
single-thread limits as well, but needs a native workspace layer and a Safari
fallback on macOS. The owner chose Electron now and Hybrid later.

The shell serves the build on a fixed 127.0.0.1 port — a web origin, so stored
workspace handles and the ChatGPT host id survive relaunches, and the existing
127.0.0.1-only sign-in rule holds unchanged. Measured in the running app over the
DevTools protocol: it boots, File System Access is present, and the plan models
call that failed in the browser returns 200 with the plan's six models. Not yet
observed: the sign-in child window and a completed Test inside the desktop app,
and packaging/signing, which are untried.

## 2026-10-03: Passkeys Live in the Browser

Inside the desktop app, OpenAI's sign-in found the owner's passkey but no prompt
appeared. macOS offers iCloud Keychain passkeys only to apps Apple entitles as
web browsers (or apps associated with the relying party's domain); an Electron
app is neither, and code signing does not change it. So the sign-in now opens in
the default browser, where passkeys work, and the shell's own 127.0.0.1 server —
which is the redirect target anyway — receives the callback, answers the browser
and hands the URL into the studio window. Measured on a packaged build with a
separate profile: the callback page answers and the studio's handler is
registered and invoked without error; the resulting message was not visible
because that profile had no workspace (the banner renders in the jobs pane).

Packaging gained hardened runtime and Electron's three entitlements. The owner's
keychain holds Apple Development and Apple Distribution identities but no
Developer ID Application, which outside-the-store distribution requires.

Open: on its first packaged launch the app closed right after the owner picked a
workspace. No crash report or dump exists, so it quit cleanly (its last window
closed); it did not recur on relaunch under a recorder, and the cause is unknown.

## 2026-10-04: Test Reports on Its Own Card

Pressing Test in the desktop app "did nothing". Its success message went through
`SetStatus`, which raises the banner only for warnings — a third instance of the
hidden-status rule, this time on the happy path — and the button gave no sign of
work in flight. Test now shows its step on the card ("Listing your plan's
models…", "Asking … for a reply…") and leaves the outcome there: ✓ with the reply
and the model list, or ⚠ with the provider's reason. Inferred, not observed: that
the owner's press had succeeded silently rather than hung.

Observed 2026-10-04 in the packaged desktop app: browser sign-in with a passkey,
callback handed into the studio, and Test passed — GPT-6-Astra replied "ready";
the plan lists six models (GPT-6-Astra, GPT-5.6-Sol, GPT-5.6-Terra,
GPT-5.6-Luna, Daybreak Blue, GPT-5.5). The full ChatGPT-plan path is proven.

## 2026-10-04: Signed With a Developer ID

Created the Developer ID Application certificate in Xcode's account settings
(team 8S8KDFR38A) and pointed packaging at it, bundle
`au.adamcoulter.texturestudio`. Measured on a packaged build: `codesign
--verify --deep --strict` passes, the signature names the Developer ID
authority with hardened runtime, and Gatekeeper rejects it only as
"Unnotarized Developer ID". Notarisation waits on the owner storing a
notarytool credential (an app-specific password, entered by them).

Notarised 2026-10-04: Apple accepted the app (submission 6c9e2502) and the DMG
(39a6ed56); both are stapled and Gatekeeper reports "accepted, Notarized
Developer ID". electron-builder signs and notarises the .app but not the .dmg
around it, so `dist:mac` now finishes with `notarize-dmg.sh`.

## 2026-12-21: Merge the Join-Contracts and Sprite-Regressions Worktrees

- Merged two uncommitted worktrees: safer revisions, workspace close/open/save guards,
  status-based retries and alpha-weighted resampling from one; exact quarter-turn
  coefficients from the other. Scope and open items: `tools/REVIEW-AND-VALIDATION.md`.
- The two disagreed only in their tests. Each pinned a detail the other changed on
  purpose, so the merged tests expect both: exact coefficients at quarter turns, and
  colour weighted by alpha at rotated edges.
- Measured after the merge: Core 1603, App workflow 88, wizard 17 and interop 26 tests
  pass; provider 81 and pack 9 checks pass; placement has no failures. The six
  `JoinLayoutContractCheck` failures remain the documented open join-layout question.
  Not checked: a real browser session or a live provider call.
