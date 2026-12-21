# PlacementContractCheck

> **Updated 2026-12-21, on merge with the alpha-weighted resampling change.** Rotated placement now
> weights colour by alpha, so the F2 straight-alpha fringe described below is gone. I02 and G04 expect
> the weighted bytes: I02's fringe is `(90,90,90,127)`, and G04's hand values are `(220,30,40,127)` and
> `(126,73,126,191)`. Text and run results below that give straight-alpha bytes predate the merge.

A small, deterministic, synthetic contract harness for
`SpriteFootprint.ApplyPlacement` (`src/TextureStudio.Core/Imaging/SpriteFootprint.cs`).
The original part covers **scale-1 placements only**: integer translation, clipping, fully
off-canvas placements, whole quarter turns about the placed rect's centre
(positive, negative and multi-turn), one half-pixel snapping probe, and one
strict off-lattice quarter-turn probe. Four guards complete it:

- three (G01–G03) for angles the exact-quarter path must **not** catch;
- one (G04) for a full turn, which the repair **does** touch. G04 checks that a
  full turn keeps bilinear sampling rather than becoming a snapped translation.

A later addition, **19 scaled cases (D01–D09, U01–U10) and one oracle
cross-check (O01)**, covers a bounded subset of `Scale ≠ 1`. It was measured
natively in the 73-check run of 2026-11-08 UTC. See [Scaled cases](#scaled-cases)
and [73-check native run](#73-check-native-run-2026-11-08-utc).

The newest addition, **U11 and D10**, pins exact interior bilinear bytes at ×2
and ×½ on a single-pixel fixture. It was measured natively in the 75-check run,
including two disposable sampling mutations. See
[Sampling regressions U11 and D10](#sampling-regressions-u11-and-d10) and
[75-check native run](#75-check-native-run).

## Status

There are six separate records here. Keep them apart.

1. **Historical baseline (retained, measured natively).** The original 31-case
   harness ran offline against baseline commit `380c7be`. It exited **2**:
   19 PASS, 11 FINDING, 0 FAIL, 1 INFO. That record is reproduced at the end of
   this file. The snapshot it came from is retained, unchanged, outside this
   repository.
2. **Final regression run (measured natively).** The same final `Program.cs`
   ran against the **repaired** source and against the **baseline** source. The
   repaired run built and ran in this worktree's `tools/PlacementContractCheck`;
   the baseline run used a copy of the same harness against a separate clean
   source mirror. The repaired source exited **0**; the baseline exited **1**. Details are under
   [Final native regression run](#final-native-regression-run).
3. **Code review (read-only, not a run).** A later pass read the repair and the
   harness. It ran nothing: no build, no harness and no tests. Its notes are
   under [Review notes](#review-notes-read-only). Everything there is reasoning,
   not measurement.
4. **Scaled cases (added after records 1–3; measured in record 5).** D01–D09,
   U01–U10 and O01 were added to `Program.cs` after records 1–3. Nothing was
   built or run when they were added; their expected values are hand-derived
   and their result was first only predicted. Records 1–3 were measured on the
   earlier `Program.cs` (53 checks) and say nothing about these cases. Record 5
   measured them. Details are under [Scaled cases](#scaled-cases).
5. **73-check native run (measured, 2026-11-08 UTC).** The native supervisor
   restored, built and ran the 73-check `Program.cs` offline on .NET 10. The
   repaired source gave PASS 71, FINDING 0, FAIL 0, INFO 2, exit **0**. The same
   73-check harness against an isolated baseline source mirror gave PASS 44,
   FINDING 25, FAIL 2, INFO 2, exit **1**. Details are under
   [73-check native run](#73-check-native-run-2026-11-08-utc).
6. **75-check native run (measured).** Two strict sampling regressions, U11
   and D10, were added after record 5; nothing in records 1–5 says anything
   about them. The supervisor then ran the 75-check `Program.cs` offline on
   .NET 10 (SDK 10.0.403). The repaired source gave PASS 73, FINDING 0, FAIL 0,
   INFO 2, exit **0**. Two disposable sampling mutations each failed exactly the
   expected checks. No baseline mirror was run with this harness. Details are
   under [75-check native run](#75-check-native-run).

## The repair

**Scope: findings F1 and F3 only.** F1 is the numeric residue at whole
right-angle and full-turn rotations. F3 is the asymmetric half-pixel edge
inclusion that the residue caused. F2, the straight-alpha fringe, is **current
policy** and is left exactly as it is.

**What changed.** The only change is in `ApplyPlacement`'s rotated path, where
the `cos`/`sin` of −Rotation were computed. That code now calls a new private
helper, `InverseRotation(degrees)`:

- **Whole multiples of 90°** get exact coefficients. This means any finite
  `Rotation` with `Rotation % 90 == 0`, including negatives (−90, −270, −540)
  and multiple turns (450, −720, 1080). The coefficients are `(1, 0)`,
  `(0, −1)`, `(−1, 0)` or `(0, 1)` for 0°, 90°, 180° or 270° clockwise.
  - The test is exact. `%` on doubles is exact (IEEE `fmod`), so the quarter
    index is an integer from −3 to 3 with no rounding. There is no tolerance.
    89.99°, 90 + 1e−12° and 45° are not multiples, so they keep library trig.
- **Every other angle** uses `Math.Cos(−rad)` and `Math.Sin(−rad)` as before.
- **Non-finite angles** (NaN, ±∞) fail `double.IsFinite` and take the library
  path, as before. The repair does not change what they produce.

**What did not change:**

- the bilinear sampler and its truncating `(byte)` cast;
- straight-alpha interpolation against `(0,0,0,0)` outside the source;
- the closed edge test (`srcX`/`srcY` against −0.5 and size − 0.5);
- the placed-rect centre, the result dimensions and clipping;
- the translation path, `IsIdentity`, and all public APIs and signatures;
- `RgbaImage.cs`, which was not edited. Its hash was the same in the final run
  and in the historical baseline.

**Full turns are not normalised into translation.** A 360° (or −720°)
placement still runs the rotated, bilinear path.

- With a fractional offset, that differs from the translation path. Translation
  snaps to whole pixels (ties-to-even, I01), while bilinear interpolation
  blends. Guard G04 pins this.
- With exact coefficients, a scale-1 full turn at whole-pixel offsets
  reproduces the source bytes exactly. R05, N06, N11, N12 and N17 measured
  this.
- A full turn still returns a new canvas, never the input instance.

**Why this is enough for the cases covered.** This is reasoning, and the final
run agrees with it for every case exercised. Take coefficients of exactly 0/±1,
scale 1, and offsets where `OffsetX·W` and `OffsetY·H` come back exactly to
whole pixels. Then every intermediate value is a small multiple of ½, so it is
exact in double precision.

- On the pixel lattice, `srcX`/`srcY` land exactly on source centres. Then
  `fx = fy = 0`, the neighbour weights are exactly 0, and the sample is the
  source byte with nothing to truncate. That resolves F1.
- On the half-pixel grid (I02), both fringe columns land at exactly −0.5 or
  size − 0.5. The closed edge test then includes them symmetrically. That
  resolves F3 without changing the edge rule.

**Not claimed.**

- **Scale ≠ 1, and quarter turns with fractional offsets.** These placements
  also get the exact coefficients now, so their bytes can differ from the
  baseline's. G04 is the only measured example: 15 pixels differed from the
  oracle on the baseline, and none did on the repaired source. The 53-check
  run checked no `Scale ≠ 1` placement. The 73-check run measured only the
  bounded D/U subset (whole-pixel offsets, k ∈ {½, ⅓, 2, 3}). Every D/U case
  also passed on the baseline, so that run shows no scaled byte change from
  the repair. U11 and D10 passed in the 75-check run on the repaired source;
  they were not run on the baseline. Real placements usually have scale ≠ 1:
  the auto placement's scale is `(W+2·pad)/W`, and dragging gives fractional
  offsets. So the byte-exact results cover only small whole-pixel subsets of
  what the app produces.
- **Offsets that do not round-trip in binary** (`OffsetX·W ≠ dx`) still leave
  residue in the placed origin. The repair does not touch that, and no case
  exercises it. The offsets in the N cases were chosen to avoid it.
- **Premultiplied alpha.** No premultiplied-alpha fix is made or promised.
- **Non-quarter angles** are unchanged, including their truncation. No case
  compares general-angle bytes between baseline and repair. G01–G03 check
  coverage and one fixed point only.
- **Angles the app does not produce.** The workbench sets `Rotation` from a
  whole-number input or ±1/±15 steps, clamped to −180..180
  (`GroupPane.razor`). So the only quarter turns the app can produce are
  exactly ±90 and ±180. Multi-turn and |angle| > 180 coverage protects the
  helper's contract; it does not reflect current app use.

## Final native regression run

Native measurements, as reported by the run. This review did not reproduce them.
They were taken on the 53-check `Program.cs` that preceded the scaled cases.
The 73-check version that followed is a separate measurement, recorded under
[73-check native run](#73-check-native-run-2026-11-08-utc), and the 75-check
version under [75-check native run](#75-check-native-run).

### Conditions

| Item | Value |
| --- | --- |
| Harness | One final `Program.cs`, SHA-256 `0a03976f17d475359d27ef0eff1a4f928856535ee7752e158b7163785ba6da5c`, the same for both runs. This review did not hash the copy in this folder. |
| Baseline commit | `380c7bed6b1ea20a9c7dba321e53852a4fa080a3` |
| `SpriteFootprint.cs` SHA-256, baseline | `7f57f0b7506e0f6e143c4ac2d2a0e6ffd0535212d88de909e31afea18886da63` |
| `SpriteFootprint.cs` SHA-256, repaired | `c0bda1cb0fbf6478fbef306badd232b5ca14ba418826320309c88900de1e67a8`, measured **before** a later comment-only edit to the `InverseRotation` doc comment. The file's current hash differs and is not recorded here. |
| `RgbaImage.cs` SHA-256, both runs | `b4b0e91c0b1bbba49182b0c5eea87a2ce58a908c368303314386f16d666f653b` (unchanged) |
| SDK | 10.0.403 |
| Runtime (as printed) | `.NET 10.0.14 \| macOS 27.2.0 \| Arm64` |
| Target framework | net10.0, with linked copies of the two source files. This is not the net11 production assembly. |
| Locations | Repaired: this worktree's `tools/PlacementContractCheck`. Baseline: a copy of the same harness against a separate clean source mirror. The original `main` checkout stayed clean. |
| Restore and build | Both offline. Both exited 0, with 0 warnings and 0 errors. |
| Peak memory | 378,560 KiB, the largest aggregate owned-tree memory during a native build. No guard stop. |
| Environment | Every `dotnet` call set `DOTNET_GENERATE_ASPNET_CERTIFICATE=false`, `DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1` and `DOTNET_CLI_TELEMETRY_OPTOUT=1`. Nothing was downloaded. |
| Not done | No commit, push or deploy. The net11 production build, the full Core test suite, the browser and the CSS preview were **not run**. |

### Results

| Source compiled | Checks | PASS | FINDING | FAIL | INFO | Exit |
| --- | --- | --- | --- | --- | --- | --- |
| Repaired (`c0bda1cb…`) | 53 | 51 | 0 | 0 | 2 | **0** |
| Baseline (`7f57f0b7…`), same 53 checks | 53 | 24 | 25 | 2 | 2 | **1** |

The baseline's two FAILs:

- **I02.** Column 1 had zero clear pixels and column 6 had two. Two pixels
  differed from the independent half-pixel oracle. This matches the historical
  record, where column 6 was clear in rows 0–1.
- **G04.** 15 pixels differed from the half-pixel integer average.

The verdict sets below follow from the case definitions and the totals. They
are **derived** from the totals; the reported summary did not include a per-case
list.

- **Repaired source.** The 51 PASS are T01–T19, R01–R10, N01–N17, I02 and
  G01–G04. The 2 INFO are I01 and I03.
- **Baseline source.**
  - T01–T19, I02 and G01–G04 can only PASS or FAIL. Only I02 and G04 failed,
    so T01–T19 and G01–G03 passed: 22 PASS.
  - The remaining 2 PASS and all 25 FINDINGs fall among the 27 lattice
    rotations, R01–R10 and N01–N17. Which two N or R cases passed is not
    recorded here.

The earlier hand prediction was "repaired: 53 checks, 51 PASS, 2 INFO, exit 0"
and "baseline: non-zero (1), I02 FAILs". The native run agrees with it. The
baseline N and G04 verdicts were not predicted; they are now measured, in
aggregate only.

**Distinct from the historical record.** The baseline run above (53 checks,
exit 1) used the expanded harness. The historical record at the end of this
file (31 checks, exit 2) used the original harness. They are different
measurements of the same baseline source.

## 73-check native run (2026-11-08 UTC)

These are native measurements by the supervisor, as reported. This pass did not
reproduce them. They cover the 73-check `Program.cs`: the 53 earlier checks
plus O01, D01–D09 and U01–U10. They do **not** cover U11 or D10, which were
added after this run.

### Conditions

| Item | Value |
| --- | --- |
| Date | 2026-11-08 UTC |
| Harness | The 73-check `Program.cs`, SHA-256 `cbab151465316f0d6832f682fabdb179655d6e5f3d651ba947af931dc72b767b`, used for both runs. The current `Program.cs` adds U11 and D10, so its hash differs. |
| `SpriteFootprint.cs` SHA-256, repaired snapshot | `e6fac3ab396df6c47ddf80771ef5d2a0b1e5b1aa4b297c9ae29d2f9d2eba5326`. This is not `c0bda1cb…`, which the 53-check run measured before the comment-only `InverseRotation` doc edit. |
| `RgbaImage.cs` SHA-256, repaired snapshot | `b4b0e91c0b1bbba49182b0c5eea87a2ce58a908c368303314386f16d666f653b`, the same as in records 1 and 2 |
| Baseline | The same 73-check harness, compiled against an isolated baseline source mirror. The mirror's file hashes were not reported with this run. |
| Toolchain | Offline .NET 10 restore, build and run. The exact SDK, runtime and peak-memory figures were not reported with this run. |
| Not done | No net11 production build and no full-app validation: the Core test suite, the app, the browser and the CSS preview were not run. |

### Results

| Source compiled | Checks | PASS | FINDING | FAIL | INFO | Exit |
| --- | --- | --- | --- | --- | --- | --- |
| Repaired (`e6fac3ab…`) | 73 | 71 | 0 | 0 | 2 | **0** |
| Baseline mirror, same 73 checks | 73 | 44 | 25 | 2 | 2 | **1** |

- **Baseline FAILs.** The two FAILs were the old I02 and G04, as in the 53-check
  run. Every new D and U check passed on the baseline.
- **Derived from the totals** (the summary had no per-case list):
  - Repaired: 71 PASS = the 51 of the 53-check run, plus O01, plus the 19 D/U
    cases. The 2 INFO are I01 and I03.
  - Baseline: 44 PASS = the 24 of the 53-check baseline run, plus the 20 new
    checks. That includes O01, which calls no production code. FINDING 25 and
    FAIL 2 are unchanged from the 53-check baseline run.
- **Prediction against measurement.** When the scaled cases were added, the
  predicted result was "all 20 new checks pass; 73 checks, exit 0". The
  repaired run matches it. No baseline prediction was made; the baseline result
  is a measurement.
- **What the scaled cases did not show.** On the baseline the D/U cases passed
  as well, so they do not tell repaired from baseline. Their exactness rules
  only claim uniform supports and bounds. That gap is why U11 and D10 were
  added.

## 75-check native run

These are native measurements by the supervisor, as reported. This pass did not
reproduce them. They cover the 75-check `Program.cs`: the 73 earlier checks
plus U11 and D10.

### Conditions

| Item | Value |
| --- | --- |
| `Program.cs` SHA-256, pre-closure | `9ff9875fc77e3ffeee25ba7263ee7965763ad0cb7c442e98fc290857f945e5e4`. This is the measured source **before** a later comments-only edit that replaced the UNRUN comments. The current file's hash therefore differs and is not recorded here. |
| `SpriteFootprint.cs` SHA-256, repaired | `e6fac3ab396df6c47ddf80771ef5d2a0b1e5b1aa4b297c9ae29d2f9d2eba5326`, the same as the 73-check repaired snapshot |
| `RgbaImage.cs` SHA-256, repaired | `b4b0e91c0b1bbba49182b0c5eea87a2ce58a908c368303314386f16d666f653b`, the same as in every earlier record |
| SDK | 10.0.403, from the `dotnet --version` log. The runtime version was not reported, so it is not inferred here. |
| Toolchain | Offline .NET 10 restore, build and run. Builds were serial; the peak observed build memory was under 400 MiB. |
| Mutation runs | Each built against a disposable source mirror. Every mutation build succeeded. No production file in the repository was altered. |
| Not done | No baseline-mirror run of the 75-check harness. No net11 production build and no full-app validation: the Core test suite, the app, the browser, the CSS preview and real assets were not run. |

### Results

| Source compiled | Checks | PASS | FINDING | FAIL | INFO | Exit | Failed |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Repaired (`e6fac3ab…`, `b4b0e91c…`) | 75 | 73 | 0 | 0 | 2 | **0** | — |
| Mutation M1: `RgbaImage` mirror, `BilinearSample((x+0.5)*xRatio-0.5, (y+0.5)*yRatio-0.5)` → `BilinearSample(x*xRatio, y*yRatio)` | 75 | 72 | 0 | 1 | 2 | **1** | U11 only |
| Mutation M2: `SpriteFootprint` mirror, the −0.5 moved before the division by scale on `srcX` and `srcY` | 75 | 71 | 0 | 2 | 2 | **1** | U08 and D10 |

- **Prediction against measurement.** When U11 and D10 were added, the
  predicted repaired result was "75 checks: PASS 73, FINDING 0, FAIL 0, INFO 2,
  exit 0". The repaired run matches it.
- **Mutation sensitivity.** M1 and M2 are the two regressions described under
  [Sampling regressions U11 and D10](#sampling-regressions-u11-and-d10). Each
  was caught. M1 failed U11 alone, so the 73 earlier checks did not detect it.
  M2 failed D10 and also U08 (×3, +90, centre hits), one of the 73 earlier
  checks. So the earlier expectation that M2 would pass all 73 checks was
  wrong for U08. These runs show that the checks respond to these two specific
  mutations. They do **not** prove full coverage of the sampler or of
  `ApplyPlacement`.
- **Derived from the totals:** the 2 INFO in every run are I01 and I03.

## Review notes (read-only)

This pass read `SpriteFootprint.cs`, `RgbaImage.cs` and this project's
`Program.cs` and `.csproj`. It executed nothing, and it did not diff against
the baseline source; the baseline file's contents were known only through its
hash and the earlier records.

- **Angle selection.** The quarter index `((int)(d % 360 / 90) % 4 + 4) % 4`
  is right for every whole multiple of 90.
  - `d % 360` is exact and is itself a multiple of 90 in (−360, 360).
  - Dividing by 90 is exact, so the cast sees an integer from −3 to 3. It
    cannot overflow, even for very large finite `d`.
  - −0.0 gives quarter 0. (The rotated path is never reached at 0 anyway,
    because `IsIdentity` takes it first.)
- **Sign convention.** The four tuples equal the limits of
  `(cos(−θ), sin(−θ))` at θ = 0, 90, 180 and 270. For example, at 90 the
  library values are about `(6e−17, −1)` and the helper returns `(0, −1)`.
  They match the inverse map the rotated path already used, and the harness's
  forward map `(x, y) → (−y, x)`.
- **General-angle fallback.** Any finite non-multiple, and any non-finite
  value, reaches the same `Math.Cos(−rad)` / `Math.Sin(−rad)` expression as
  before. G02/G03 would fail if 89.99° or 90.01° were snapped. The hand
  derivations below were re-checked in this pass.
- **Oracle independence.** The lattice oracle is a forward map in doubled
  integers, and the I02 and G04 oracles are integer averages. They use no trig
  and call no production routine. Each case's hand-written landings or
  rectangles are checked against its oracle before production runs. The I02
  oracle does encode the current straight-alpha, truncating policy. That is
  deliberate: it pins F2.
- **Old expectations preserved.** T01–T19, R01–R10 and I01 keep their
  fixtures, offsets, angles and classification. Lattice-rotation ONE-BELOW
  pixels are still a FINDING, so the exit is non-zero. The only expectation
  that changed is I02, and it got **stricter**:
  - **Before:** asymmetric fringe coverage was a FINDING (exit 2).
  - **Now:** every byte must equal the half-pixel oracle, and fringe coverage
    must be symmetric. Any deviation is a FAIL (exit 1).
  - The straight-alpha observation that used to sit inside I02 is now its own
    **INFO, I03**. Changing the alpha policy would still FAIL I02.
- **Doc-comment overclaim in the source (since corrected, comment only).** The
  comment on `InverseRotation` ended: "so fractional offsets and scale behave as
  before". That is true of the **formulas** and alpha policy but not of the
  **bytes**. At quarter turns, fractional-offset and scale ≠ 1 placements lose
  the residue, so their results can change; G04 measured 15 pixels changing.
  - The comment now says the formulas and alpha policy are unchanged but output
    bytes can change. It promises no one-unit bound, because edge inclusion can
    change too.
  - This was a wording issue, not a correctness bug.
- No correctness bug was found in the repair or the harness.

## What this evidence is, and what it is not

- **Limited to linked source.** The console project compiles *linked copies*
  of exactly two production files for **net10.0**. It does **not** reference
  `TextureStudio.Core`. It is therefore **not** evidence that the net11
  production assembly behaves the same:
  - **Translation path.** Scale-1 translation uses `Math.Round` on a double
    product, then copies integers. I expect it to be runtime-independent, but
    that is reasoning, not something a run measured.
  - **Rotated path.** At whole quarter turns, the repair removes any dependence
    on `Math.Cos`/`Math.Sin`. At other angles, the result still depends on
    their last bits, which *could* differ by runtime, OS or CPU.
- **Not the Core test suite.** It is not a run of, or a substitute for,
  `tests/TextureStudio.Core.Tests`. The net11 production suite and the browser
  remain **unrun** for this repair.
- **Synthetic images only.** It does **not** validate assets, game data, packs,
  the UI, the CSS preview, the browser or `interop.js`. Every image is a
  synthetic canvas of at most 12×8 pixels, built in code. No files are read and
  nothing touches the network.
- **Out of scope:** `Scale != 1` outside the bounded subsets in
  [Scaled cases](#scaled-cases) and
  [Sampling regressions U11 and D10](#sampling-regressions-u11-and-d10),
  `ComputePlacement`, `PlacementIntoBox`, `Normalize`, and `RgbaImage.Resample`
  and `RgbaImage.Paste` as such. (The scaled translation cases reach `Resample`
  through `ApplyPlacement`, and only its output there is asserted. U11 pins
  that output byte for byte at ×2, still only through `ApplyPlacement`.)

## Files

| File | Purpose |
| --- | --- |
| `PlacementContractCheck.csproj` | net10.0 console app. No `PackageReference`s. Links the two source files under `Linked/`. No apphost, NuGet audit off. Unchanged by the repair. |
| `Program.cs` | Fixtures, the forward-map oracles, the cases, the guards, the scaled cases with their back-map oracle, the U11/D10 sampling regressions, and the report. |
| `NuGet.Config` | Clears package sources, fallback folders and audit sources, so restore is offline by construction. |
| `global.json` | Pins SDK resolution to a stable 10.0 SDK (`10.0.100`, `rollForward: latestFeature`). Applies when `dotnet` runs from this directory. |
| `Directory.Build.props` / `.targets` | Isolation stubs. They stop MSBuild's upward search for shared props and targets at this folder. Their only setting turns off the `Directory.Packages.props` import. |

`bin/` and `obj/` in this folder came from the 53-check final run against the
**repaired** source, which built and ran here, before the later comment-only
edit to `SpriteFootprint.cs`. That baseline run built elsewhere, in its
separate clean source mirror. Where the 73- and 75-check runs built is not recorded
here, and this pass did not check whether they replaced these folders. Do not
read these folders as evidence of any particular run. The repository's
`.gitignore` excludes both folders.

## How to run (offline, one job, no download fallback)

Run every command from this directory, so that `global.json` and `NuGet.Config`
apply. Each `dotnet` invocation carries the three environment variables. Do not
add a package source or retry online if a step fails. Report the failure
instead.

```sh
cd tools/PlacementContractCheck

DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  dotnet --version

DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  dotnet restore PlacementContractCheck.csproj --configfile NuGet.Config --disable-parallel -m:1 -nodeReuse:false

DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  dotnet build PlacementContractCheck.csproj --no-restore -c Release -m:1 -nodeReuse:false \
  --disable-build-servers -p:UseSharedCompilation=false

DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  dotnet bin/Release/net10.0/PlacementContractCheck.dll; echo "exit=$?"
```

There is nothing to download. The net10.0 targeting pack ships inside the SDK.
If restore reports a missing package, that is a dependency or scope problem, and
the run should stop there.

### Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Every lattice case is byte-exact; I02, G01–G04, O01 and every scaled case (D, U) are met; and there are no findings. INFO verdicts (I01, I03) are observations and do not affect the exit code. |
| 2 | There are no contract failures, but at least one `FINDING` needs a human decision. This is **not a clean result.** Findings are not rounded away. |
| 1 | At least one `FAIL`. That means one of: wrong geometry or bytes; non-clear uncovered pixels; a mutated input; wrong dimensions; non-determinism; a guard violation; or a harness inconsistency. |

## Oracle design

- **Lattice oracle, independent of production.** Production's rotated path
  inverse-maps every destination pixel and samples bilinearly.
  - The oracle instead forward-maps every *source* pixel in **doubled integer
    coordinates**. Pixel centres become odd integers. The placed-rect centre
    becomes `2·offset + size`.
  - A clockwise quarter turn on a y-down screen is `(x, y) → (−y, x)`. The
    quarter count is `((degrees/90) mod 4 + 4) mod 4`, so −270, 450 and 90 are
    the same map.
  - The mapping uses integer arithmetic only. It uses no trig and no production
    code.
  - A destination is on the pixel lattice exactly when both doubled coordinates
    are odd. If two source pixels land on one destination, the oracle throws.
- **Half-pixel oracle (I02).** On C8x5 at +90°, every source centre lands on a
  pixel *corner* (both doubled coordinates even), and the harness asserts that
  it does. Each destination centre then sits between four corners.
  - The current policy gives each channel
    `floor((sum of the colours landed on those four corners) / 4)`, with a corner
    nothing landed on counting as `(0,0,0,0)`. That policy is straight-alpha
    bilinear, reads outside the source as clear, uses the closed edge test and
    truncates.
  - The oracle computes this in integers.
- **G04 oracle.** Each channel is `floor((S(x−1,y) + S(x,y)) / 2)`, with
  `S(−1,y) = (0,0,0,0)`, computed in integers.
- **U11 and D10 oracles.** These follow the I02/G04 pattern: integer
  bilinear weights derived by hand. U11 uses `floor((9a + 3b + 3c + d) / 16)`
  and D10 uses `floor((p00 + p10 + p01 + p11) / 4)`. See
  [Sampling regressions U11 and D10](#sampling-regressions-u11-and-d10).
- **G01–G03 use hand-derived literals only** (derivations below). There is no
  general-angle oracle, by design.
- **Hand-written cross-checks.** Every lattice case gives its marker landings
  and covered rectangle as hand-derived literals. I02 gives its covered
  rectangle and fringe bytes, and G04 gives two pixel values. The oracle must
  reproduce all of them before production is called, or the case is
  `FAIL … HARNESS:`. Expected colours elsewhere come from the oracles alone.
- **Fixture bytes are written directly.** The harness writes fixture pixels
  straight into `RgbaImage.Pixels` and reads results by index. It uses only the
  constructor and the `Width`, `Height` and `Pixels` members.
- **Colours are separated.** Every pair of fixture colours, background
  included, differs by **more than 1 in at least one channel**. A one-unit
  shortfall therefore cannot make one colour read as another.

## Cases

| Fixture | Size | Background | Markers (x,y) |
| --- | --- | --- | --- |
| A | 7×5 | opaque grey | R(0,0) G(5,1) M(3,2, α128, centre) B(2,3) Y(4,4) |
| B | 9×7 | opaque slate | R(1,0) G(8,1) O(2,2) C(4,3, α100, centre) B(0,5) W(6,6) |
| C | 8×5 | opaque grey (90,90,90,255) | R(1,1) G(6,2) B(3,3). Even×odd; rows 0 and 4 plain background. |
| D | 6×4 | opaque brown | R(0,0) G(5,0) M(3,1, α128) Y(2,2) C(4,2, α100) B(1,3). Even×even, non-square. |
| E | 5×3 | **transparent** (0,0,0,0) | R(0,0) H(4,0, `(200,100,50,0)`: α0 with hidden RGB) M(2,1, α128) T(1,2, α1) O(3,2) |

Every lattice case (T, R, N) checks:

- result dimensions;
- that the input bytes are unchanged after two calls;
- that the result is not the input instance or the input's buffer (identity is
  reported, not failed);
- that two calls give the same bytes;
- every pixel against the oracle;
- each marker's landing, or its absence when clipped;
- that every uncovered pixel is exactly `(0,0,0,0)`.

G01–G04 apply the same dimension, input, instance and determinism checks.

### Original cases (unchanged)

| Id | What | Requirement |
| --- | --- | --- |
| T01 | A, `SpritePlacement.Identity` | byte-exact |
| T02, T03 | A, +2,+1 and −3,−2 | byte-exact |
| T04–T07 | A, clip at left, right, top and bottom edges | byte-exact |
| T08 | A, +6: a one-column sliver | byte-exact |
| T09, T10 | A, off-canvas by exactly one width or one height | all clear |
| T11–T13 | B, +1,+3 / −2,−1 / +3,−2 | byte-exact |
| T14–T17 | B, clip at the four edges | byte-exact |
| T18, T19 | B, off-canvas diagonally and far away | all clear |
| R01, R02 | A, rotated +90° and −90° | exact geometry; a −1 deviation is a FINDING |
| R03 | A, rotated 180° | same |
| R04 | A, translated −2,+1 then rotated 180° about the placed centre | same |
| R05 | A, rotated 360°. Rotated code path, identity geometry. | same |
| R06, R08 | B, rotated +90° and 180° | same |
| R07 | B, translated +1,−1 then rotated +90°. Rotating about the canvas centre instead would put markers 2 rows lower: `(I−R)·(1,−1) = (0,−2)`. | same |
| R09 | C, rotated 180°. A half turn stays on the lattice. | same |
| R10 | B, translated −1,+2 then rotated −90° | same |
| I01 | A, offsets of ±0.5, +1.5, +2.5 and −1.5 px | INFO. Must snap byte-exactly to one integer neighbour; which one is reported. |

### Added with the repair

Each N case uses the same oracle and classification as R01–R10. Offsets are
restricted to fractions known to round-trip exactly, so any deviation comes
from the rotation. Those fractions are power-of-two sizes (2/8, 1/4), ±1/5 of
5 (R04 already showed this to be exact), or the exact fractions R04 and R07
used.

| Id | What |
| --- | --- |
| N01, N02, N03 | D at +90°, −270° and +450°: one geometry, three spellings |
| N04 | D at −90° |
| N05 | D at 180° |
| N06 | D at −720°: two full turns, identity geometry |
| N07 | D translated 0,+1 then −90° about the placed centre |
| N08 | C translated +2,−1 then −180° |
| N09 | C at 540° (same geometry as R09) |
| N10 | A translated −2,+1 then −540° (same geometry as R04) |
| N11, N12 | A at −360° and 1080° |
| N13 | B translated +1,−1 then −270° (same geometry as R07) |
| N14, N15 | E at +90° and −90° on a transparent background |
| N16 | E at 180°: the α0 hidden-RGB pixel and the α1 pixel must land verbatim |
| N17 | E at 360° |

| Id | What | Requirement |
| --- | --- | --- |
| I02 | C at +90°. Every sample is on a half pixel. | **Strengthened: now strict (was FINDING).** Columns 0 and 7 clear. Columns 1 and 6 are covered in all 5 rows, i.e. symmetric, and are `(45,45,45,127)`. Every byte equals the half-pixel oracle. Any deviation is FAIL. Measured: PASS on the repaired source, FAIL on the baseline. |
| I03 | The same output as I02 | **INFO, retained as an observation.** Reports the fringe under the straight-alpha policy: RGB scaled by alpha, stored as straight alpha. It is not a repair target. I02's byte expectation pins the policy, so changing the policy would FAIL I02. |
| G01 | A at 45° (general path) | The centre marker M is byte-exact at (3,2): `relX = relY = 0`, so this holds with any coefficients. Corners (0,0), (6,0), (0,4) and (6,4) are clear. |
| G02 | C at 89.99° | (1,0), (1,1), (6,3) and (6,4) covered; (1,3), (1,4), (6,0) and (6,1) clear; columns 0 and 7 clear. |
| G03 | C at 90.01° | The mirror of G02: (1,3), (1,4), (6,0) and (6,1) covered; (1,0), (1,1), (6,3) and (6,4) clear. |
| G04 | A, OffsetX = 0.5/7 (+0.5 px), 360° | Every byte equals the half-pixel horizontal average, and the output must not equal the input. Translation would snap +0.5 to 0 (I01) and reproduce the input. Measured: PASS on the repaired source; on the baseline, FAIL with 15 pixels differing. |

**Hand derivations for the guards.** These use production's inverse map with
library trig. All margins are far above double-precision noise.

- **G01.** Pixel (0,0): `rel = (−3, −2)`, and
  `ux = 3.5 − 3·cos45° − 2·sin45° = −0.036`. So `srcX = −0.536 < −0.5`,
  which is outside. (6,4) is outside by the same 0.036, by point symmetry.
  (6,0) and (0,4) are outside by about 1.04 (for example,
  `srcY = 2.5 − 5·sin45° − 0.5 = −1.536` at (6,0)).
- **G02** (θ = 90° − ε, ε = 0.01°, `sin ε ≈ 1.745e−4`).
  - Column 1: `srcY = 4.5 − 3.8e−8 + relY·sin ε`. Rows 0–1 (relY < 0) are
    inside and rows 3–4 are outside.
  - Column 6: `srcY = −0.5 + 3.8e−8 + relY·sin ε`. Rows 0–1 are outside and
    rows 3–4 are inside.
  - Row 2 sits 3.8e−8 px from the edge and is not asserted.
- **G03** (θ = 90° + ε). The `relY` term changes sign, so the rows swap.
- If an exact-quarter path ever caught 89.99° or 90.01°, both fringe columns
  would be fully covered, as in I02, and the "clear" literals would fail.

### Classification rules

- In a translation case, any deviation is a `FAIL`.
- In a lattice rotation case (R, N), consider a pixel whose expected value is
  non-clear. If every channel is equal or exactly 1 *below* expected, the pixel
  is `ONE-BELOW`. Any ONE-BELOW pixel makes the case a `FINDING`, as in the
  baseline run, and so a non-zero exit.
- Any other deviation, including any value *above* expected, is a `MISMATCH`
  and makes the case a `FAIL`.
- I02 and G01–G04 are strict: any deviation is a `FAIL`.

## Scaled cases

**Status: measured in the [73-check native run](#73-check-native-run-2026-11-08-utc).**
Nothing was built or executed when these cases were added. Every expected value
is hand-derived and self-checked by the harness against its own oracle before
production is called. The prediction made then was that all 20 new checks
would pass, giving 73 checks and exit 0. The native run measured that on the
repaired source: PASS 71, INFO 2, exit 0. On the isolated baseline mirror,
every D and U case also passed (reported), and so did O01 (derived from the
totals). This section describes D01–D09, U01–U10 and O01 only. U11 and D10 have
[their own section](#sampling-regressions-u11-and-d10).

**Scope.** Same as the rest of this harness: the net10 build of linked copies of
the two source files. It is not the net11 build, the Core tests, the browser
or any assets. Real app placements are still mostly outside it. Auto-placement
uses a non-integer scale `(W+2·pad)/W`, and dragging gives fractional offsets.
Neither is exercised here.

### Geometry contract and oracle

- **Contract**, taken from the `SpritePlacement` doc comment, not from the
  sampler code. The image is scaled by k about its top-left and placed at a
  whole-pixel offset (dx, dy), so it fills P = [dx, dx+kW] × [dy, dy+kH]. It is
  then turned q quarter turns clockwise (y down) about the centre of P. The
  canvas stays W×H. A canvas pixel is **covered** when its centre maps back
  strictly inside the source rectangle (0,W)×(0,H).
- **Back-map oracle.** For each canvas pixel centre p, the oracle computes
  s = (C + R₋q(p − C) − (dx,dy)) / k exactly, as integer numerators over
  2·kn (k = kn/kd). It uses no doubles, no trig and no production code.
- **Quarter count.** This is `((degrees/90) mod 4 + 4) mod 4`, the same helper
  the lattice cases use:
  - 90, −270 and 450 are one quarter;
  - 180 and −540 are two;
  - 360 and −360 are zero.
- **No ties.** A pixel centre that maps exactly onto the rectangle's edge is a
  harness failure. For odd turns that needs k·(W+H) to be even (F at ½: 6;
  U at 2: 40; U at 3: 60).
- **Support.** On each axis, the support is the source pixels whose centres
  lie **strictly** within r = max(1, m/2) of s, where k = 1/m. Nearest,
  bilinear, box and tent samplers stay inside it. Strict, because a bilinear
  neighbour at distance exactly r has weight 0. This is the only assumption
  made about the sampler; the harness does not reimplement it.
- **O01** checks the back-map against the existing forward map. It runs at
  k = 1 on all 46 T/R/N cases and compares coverage and source pixel per
  canvas pixel. It calls no production code.

### What each pixel is held to

| Class | When | Assertion |
| --- | --- | --- |
| Exact | The support is inside the source and all one RGBA colour, and the arithmetic is exact. That means k ∈ {2, ½}; k = ⅓ on the translation path (box ratio exactly 3); or k = 3 on the rotated path where s is exactly a source pixel centre. | that colour, byte for byte |
| Bounded | The support is inside the source but mixes colours, and k is dyadic. | α within the support's [min, max]. RGB likewise, but **only** if every support pixel has the same α, so straight vs premultiplied alpha doesn't matter. |
| Edge | The support pokes outside the source. Translation clamps there; the rotated path reads zero. | α > 0 only |
| α>0 | Covered, but the value isn't claimed (k = 3 off centre; U09) | α > 0 only |
| Unchecked | An edge or mixed pixel on a fixture that has clear pixels (Ut) | nothing |
| Clear | Uncovered | exactly (0,0,0,0) |

"All one colour" means the colour, not the cell. A seam pixel whose support
straddles two cells of the **same** colour (two `g` cells, or two clear cells
in Ut) is Exact.

Every case also gets the common checks: a W×H result, a new instance and
buffer, unchanged input after two calls, and identical bytes from both calls.
Any deviation is a FAIL. ONE-BELOW and FINDING don't apply here, because the
exactness rules leave out every pixel where rounding residue is possible.

Before production is called, the self-check also verifies the preconditions in
harness-side arithmetic:

- rotated offsets reproduce dx exactly in binary;
- translation offsets round to dx;
- on the translation path, k·W and k·H are whole and the scaled size rounds to
  them.

### Fixtures

Each fixture is a logical grid drawn as b×b blocks. The colours are those of
fixtures A–E, plus P (120,40,160,255), K (20,90,100,255), `g` grey
(90,90,90,255) and `.` clear. The separation rule is the same as for fixtures
A–E.

| Fixture | Size | b | Rows |
| --- | --- | --- | --- |
| F | 8×4 | 2 | `R g G M` / `Y C g B` |
| J | 9×6 | 3 | `R g M` / `Y C B` |
| U | 12×8 | 2 | `R g M g g g` / `g Y W g g g` / `g O P G g g` / `g g C g K B` |
| Ut | 12×8 | 2 | U's layout with every `g` replaced by `.` (clear) |
| D | 6×4 | 1 | the existing D, viewed read-only |

### Matrix

Rectangles are inclusive canvas pixels. Counts are exact / bounded / edge /
α>0 / unchecked / clear, and must equal the oracle's.

| Id | Fixture | k | Turn | Offset | Path | Covered | Hand-written expectations | Counts |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| D01 | F | ½ | 0 | 0,0 | translate | (0,0)-(3,1) | R(0,0) g(1,0) G(2,0) M(3,0) Y(0,1) C(1,1) g(2,1) B(3,1) | 8/0/0/0/0/24 |
| D02 | F | ½ | 0 | +5,+3 | translate | (5,3)-(7,3) | R(5,3) g(6,3) G(7,3) | 3/0/0/0/0/29 |
| D03 | F | ½ | −360 | 0,0 | rotated | as D01 | as D01 | as D01 |
| D04 | F | ½ | +90 | 0,0 | rotated | (1,0)-(2,2) | s = (2y+3, 5−2x). C(1,0) g(1,1) B(1,2) g(2,0) G(2,1) M(2,2) | 6/0/0/0/0/26 |
| D05 | F | ½ | +450 | 0,0 | rotated | as D04 | as D04 | as D04 |
| D06 | F | ½ | 180 | +2,+1 | rotated | (2,1)-(5,2) | s = (11−2x, 5−2y). B g C Y on row 1, M G g R on row 2 (x = 2..5) | 8/0/0/0/0/24 |
| D07 | F | ½ | −90 | +4,0 | rotated | (5,0)-(6,2) | s = (5−2y, 2x−9). G(5,0) g(5,1) R(5,2) g(6,0) C(6,1) Y(6,2) | 6/0/0/0/0/26 |
| D08 | J | ⅓ | 0 | 0,0 | translate (box) | (0,0)-(2,1) | R g M / Y C B | 6/0/0/0/0/48 |
| D09 | J | ⅓ | 0 | +7,−1 | translate | (7,0)-(8,0) | Y(7,0) C(8,0) | 2/0/0/0/0/52 |
| U01 | U | 2 | 0 | 0,0 | translate | all | R(1-2,1-2) g(5-6,1-2) M(9-10,1-2) g(1-2,5-7) Y(5-6,5-6) W(9-10,5-6); edge at x=0 or y=0 | 26/51/19/0/0/0 |
| U02 | U | 2 | 0 | −12,−8 | translate | all | G(1-2,1-2) g(5-10,0-2) g(1-2,5-6) K(5-6,5-6) B(9-10,5-6); edge at x=11 or y=7 | 34/43/19/0/0/0 |
| U03 | U | 2 | 360 | 0,0 | rotated | all | as U01 | as U01 |
| U04 | U | 2 | +90 | 0,0 | rotated | (4,0)-(11,7) | s = ((2y+9)/4, (39−2x)/4). g(5-6,0-2) C(5-6,5-6) O(9-10,1-2) P(9-10,5-6); edge at x=4 | 18/38/8/0/0/32 |
| U05 | U | 2 | −270 | 0,0 | rotated | as U04 | as U04 | as U04 |
| U06 | U | 2 | 180 | −12,−8 | rotated | all | s = ((23−2x)/4, (15−2y)/4). W(1-2,1-2) Y(5-6,1-2) g(9-10,0-2) M(1-2,5-6) g(5-6,5-6) R(9-10,5-6); edge at x=11 or y=7 | 26/51/19/0/0/0 |
| U07 | U | 2 | −540 | −12,−8 | rotated | as U06 | as U06 | as U06 |
| U08 | U | 3 | +90 | −12,−8 | rotated | all | s = ((2y+29)/6, (35−2x)/6). Centre hits: P(1,2) P(4,2) W(7,2) W(10,2) G(1,5) G(4,5) g(7,5) g(10,5) | 8/0/0/88/0/0 |
| U09 | D | 3 | 0 | +4,+2 | translate | (4,2)-(5,3) | geometry only (the ⅓ resample ratio is inexact) | 0/0/0/4/0/20 |
| U10 | Ut | 2 | +90 | 0,0 | rotated | as U04 | clear(5-6,0-2) C(5-6,5-6) O(9-10,1-2) P(9-10,5-6) | 18/0/0/0/46/32 |
| O01 | — | 1 | — | — | none | — | back-map agrees with `Forward` on all 46 T/R/N cases | — |

**Notes on the matrix.**

- **U03.** It makes the same claims as U01. Its edge pixels are held to α > 0,
  not to U01's bytes, because clamping and zero-outside differ there. No case
  compares the bytes of two spellings of one turn, or of 0° against 360°;
  that would be production checking production.
- **Seam pixels.** The first design counted only pixels inside one 2×2 output
  block as exact (24, 16 and 24 for U01, U04 and U06). Its own rule ("all one
  colour") also makes same-colour seams exact. The counts above are the
  recount: U01/U03 +2, U02 +10, U04/U05 +2, U06/U07 +2, U10 +2.
- **Precision.** The rotated offsets are 0, ±1, 2/8, 1/4 and 4/8, all exact in
  binary. The translation offsets (5/8, 3/4, 7/9, −1/6, −1, 4/6, 2/4) go
  through `Math.Round`.

**Not claimed:**

- any value at k = 3 or ⅓ that would leave a rounding residue;
- any rotated case at ⅓;
- downscales where W or H isn't divisible by m;
- α-0 pixels with hidden RGB under scaling;
- the RGB of edge pixels, and of pixels that mix different alphas;
- any round-trip claim (for example ×2 then ×½).

## Sampling regressions U11 and D10

**Status: measured in the [75-check native run](#75-check-native-run).** Both
passed on the repaired source (75 checks, PASS 73, INFO 2, exit 0), matching the
prediction made when they were added. They were not run on a baseline mirror.
These two checks were added after the
[73-check native run](#73-check-native-run-2026-11-08-utc), without building or
executing anything. Every number below is hand-derived. The harness re-derives
each one in integers and compares it with the hand-written literals before it
calls production. If they disagree, the check is `FAIL … HARNESS:`. No
production routine is used as an oracle.

**Why they exist.** An independent review found no production bug, but it found
two gaps in oracle coverage. The D/U cases claim exact bytes only on uniform
supports, and mixed supports only within bounds. So two plausible half-pixel
regressions were expected to pass all 73 checks. (Measured: the first did; the
second was also caught by U08.)

- in `RgbaImage.Resample`, replacing `(x + 0.5) * xRatio − 0.5` with
  `x * xRatio`;
- in `ApplyPlacement`'s rotated path, subtracting the 0.5 before dividing by
  the scale: `(ux − x0 − 0.5) / Scale` instead of `(ux − x0) / Scale − 0.5`,
  and likewise for `srcY`.

Neither regression was made in production; production code is unchanged. In the
75-check run each was applied only to a disposable source mirror (M1 and M2).
M1 failed U11 only, and M2 failed D10 and U08. See
[75-check native run](#75-check-native-run).

### Fixture Q4x4

The fixture is new: 4×4, every pixel opaque (α 255), and each pixel is its own
colour (block size 1). The background is grey `g` = (90,90,90,255). It has no
mirror or transpose symmetry.

| y \ x | 0 | 1 | 2 | 3 |
| --- | --- | --- | --- | --- |
| 0 | R (220,30,40) | G (30,200,60) | g | g |
| 1 | B (40,60,230) | Y (240,220,30) | O (250,140,20) | g |
| 2 | g | K (20,90,100) | g | g |
| 3 | g | g | g | W (250,250,250) |

All alphas are 255. Every weighted sum therefore keeps α = 255, and straight-
and premultiplied-alpha interpolation give the same bytes. Neither check
depends on the alpha policy.

### U11: ×2, no rotation, offset −1,−1 px (translation path)

- **Placement:** `Scale = 2`, `OffsetX = OffsetY = −1/4` (exactly −0.25), and
  `Rotation = 0`. The scaled image is 8×8. Canvas pixel `i` shows scaled pixel
  `s = i + 1` on each axis.
- **Sample point.** The documented geometry puts the centre of scaled pixel `s`
  at `(s + ½) / 2 − ½ = (2s − 1) / 4` source pixels, with pixel `j` centred at
  `j`. In quarters that is `q = 2s − 1 = 2i + 1`:

  | canvas i | q | taps (weight in quarters) | near / far |
  | --- | --- | --- | --- |
  | 0 | 1 | 0: 3, 1: 1 | 0 / 1 |
  | 1 | 3 | 0: 1, 1: 3 | 1 / 0 |
  | 2 | 5 | 1: 3, 2: 1 | 1 / 2 |
  | 3 | 7 | 1: 1, 2: 3 | 2 / 1 |

  Every tap is in 0..2, so all 16 canvas pixels are interior. None of them
  reaches `Resample`'s edge clamp, so U11 makes no claim about edges.
- **Value.** Each channel is `floor((9a + 3b + 3c + d) / 16)`. Here `a` is the
  near pixel on both axes, `b` the far column, `c` the far row and `d` the
  diagonal. In doubles every product and sum is a small dyadic rational, so
  production computes it exactly before the truncating `(byte)` cast. The
  harness checks this formula against a second, generic quarter-tap
  derivation.
- **Hand-written bytes:**
  - (1,1): a = Y, b = B, c = G, d = R.
    - R: (2160 + 120 + 90 + 220) / 16 = 2590/16 = 161.875 → **161**
    - G: (1980 + 180 + 600 + 30) / 16 = 2790/16 = 174.375 → **174**
    - B: (270 + 690 + 180 + 40) / 16 = 1180/16 = 73.75 → **73**
    - A: 4080/16 = **255**
    - Result: **(161,174,73,255)**
  - (2,1): a = Y, b = O, c = G, d = g.
    - R: 3090/16 = 193.125 → **193**
    - G: (1980 + 420 + 600 + 90) / 16 = 3090/16 → **193**
    - B: (270 + 60 + 180 + 90) / 16 = 600/16 = 37.5 → **37**
    - Result: **(193,193,37,255)**
- **Regression sensitivity.** With `x * xRatio`, scaled pixel `s` samples `s/2`,
  i.e. `q = 2s`.
  - (1,1) would read exactly source (1,1), Y (240,220,30,255). The harness also
    checks this literal.
  - With only the x axis changed, (1,1) would be (187,215,37,255). With only
    the y axis changed, it would be (190,180,80,255). Both are hand-derived
    here and are not asserted.
  - The harness counts how many of the 16 pixels the regression would change,
    and requires at least one.

### D10: ×½, rotate +90, offset +1,+2 px (rotated path)

- **Placement:** `Scale = 0.5`, `OffsetX = 1/4`, `OffsetY = 2/4`, and
  `Rotation = 90`. The offsets reproduce +1 and +2 px exactly. The placed rect
  is [1,3]×[2,4] and its centre is (2,3).
- **Inverse geometry**, in continuous source coordinates (pixel j spans
  [j, j+1]): `s = (2y − 3, 5 − 2x)`. Production's `srcX` and `srcY` are
  `s − ½`, i.e. `2y − 3.5` and `4.5 − 2x`.
  - The harness gets `s` from the exact rational back-map. It then checks each
    covered pixel with an independent forward map in quarter pixels:
    `u = d + s/2`, `p = C + R(u − C)` with `R(a,b) = (−b,a)`. The corner must
    land on `(4x+2, 4y+2)`.
- **Coverage.** A pixel is covered when 0 < s < 4 on both axes, i.e. canvas
  x ∈ {1,2} and y ∈ {2,3}. For the uncovered rows and columns, s is −3, −1, 5
  or −1, which misses the source by at least 1 px. No pixel is an edge tie.
  The other 12 pixels must be exactly (0,0,0,0).
- **Value.** Every covered `s` is a source pixel corner. So `fx = fy = ½`
  exactly, and each channel is `floor((p00 + p10 + p01 + p11) / 4)` of the 2×2
  quad around `s`. A +90 (clockwise) turn sends the source's top-left quad to
  the top-right of the rotated rect.

  | canvas | s | quad (top-left) | pixels | expected |
  | --- | --- | --- | --- | --- |
  | (2,2) | (1,1) | (0,0) | R G B Y | R 530/4 = 132.5 → 132, G 510/4 = 127.5 → 127, B 360/4 = 90: **(132,127,90,255)** |
  | (2,3) | (3,1) | (2,0) | g g O g | R 520/4 = 130, G 410/4 = 102.5 → 102, B 290/4 = 72.5 → 72: **(130,102,72,255)** |
  | (1,2) | (1,3) | (0,2) | g K g g | R 290/4 = 72.5 → 72, G 360/4 = 90, B 370/4 = 92.5 → 92: **(72,90,92,255)** |
  | (1,3) | (3,3) | (2,2) | g g g W | 520/4 = 130 per channel: **(130,130,130,255)** |

- **Regression sensitivity.** Subtracting ½ before the division gives
  `srcX = s − 1`, an integer, so each covered pixel would read its quad's
  top-left pixel alone: R, g, g, g. All four differ from the averages, and
  coverage is unchanged. The harness checks the hand-written count (4) and
  (2,2) → R (220,30,40,255).
- **Why the existing D cases miss it.** D04–D07 sit on 2×2 blocks of one
  colour. There, the quad average and the quad's top-left pixel are the same
  colour.

### What both checks assert

Each check is strict: any deviation is a FAIL.

- Common checks (`CheckCommon`, through `ApplyChecked`): a 4×4 result, a new
  instance and a new pixel buffer (no input aliasing), the same bytes from two
  calls, and input bytes unchanged after both calls.
- Every one of the 16 canvas pixels must equal its expected value byte for
  byte. There is no tolerance, bound or epsilon.
- When a check fails, it reports how many of the mismatched pixels equal the
  regression's sampling. That count is a diagnostic only.

### Contract points these checks pin, and do not invent

- **Half-pixel geometry is the contract.** The `SpritePlacement` doc comment
  says "scale about the top-left". With pixel centres at `j + ½`, that means
  canvas centre `x + ½` samples source point `(x + ½)/k`. The D/U back-map
  already uses this reading. Both regressions break it, so neither is merely a
  policy change.
- **Kernel and rounding are current behaviour, not documented contract.** As
  in I02 and G04, the expected bytes encode today's choices: bilinear
  interpolation (`Resample` is "bilinear when growing"; the rotated path
  samples bilinearly) and the truncating `(byte)` cast.
  - Rounding to nearest would FAIL both checks. U11 (1,1) would become
    (162,174,74,255). D10 (2,2) would become (133,128,90,255) with halves
    rounded up, or (132,128,90,255) with ties-to-even.
  - Replacing the upscale kernel (nearest, bicubic, …) would FAIL U11.
  - Any such change would be a policy decision. It would need these literals
    revisited deliberately, not loosened.
  - A 2×2 box filter for rotated downscales would give the same D10 bytes,
    because each sample sits exactly on a quad corner.
- **Edges are not claimed.** U11's offset keeps every tap inside the source, and
  D10's coverage has no ties. Neither check says anything about `Resample`'s
  edge clamp, the rotated path's zero-outside reads, or the closed edge test.

### Not claimed

- Any baseline result: the 75-check harness was not run on a baseline mirror.
- Full sampler coverage. M1 and M2 show sensitivity to two specific mutations,
  not to every possible sampling change.
- Translucent or α-0 pixels under scaling.
- Scales other than ×2 and ×½, fractional offsets, other turns, and the app's
  `(W+2·pad)/W` scale.
- The optional shared-result alias probe was deliberately not added in this
  pass.

---

## Historical baseline record (retained; original 31-case harness, before the repair)

Everything in this section was measured natively **before** the repair, with
the original harness. It is kept as the reference the repair is judged
against. The console text it quotes comes from that earlier harness version.
The final regression run above is a separate measurement and does not replace
this one.

### Validation record (native, offline)

| Item | Value |
| --- | --- |
| Baseline commit | `380c7bed6b1ea20a9c7dba321e53852a4fa080a3`. Native validation reported no production changes at that time. |
| `SpriteFootprint.cs` SHA-256 (baseline) | `7f57f0b7506e0f6e143c4ac2d2a0e6ffd0535212d88de909e31afea18886da63`. The repaired file's hash, `c0bda1cb…`, was measured later, in the final run, before the comment-only edit. |
| `RgbaImage.cs` SHA-256 | `b4b0e91c0b1bbba49182b0c5eea87a2ce58a908c368303314386f16d666f653b` (not edited by the repair) |
| SDK | 10.0.403 |
| Runtime (as printed) | `.NET 10.0.14 \| macOS 27.2.0 \| Arm64` |
| Target framework | net10.0, with linked copies of the two files above. This is not the net11 production assembly. |
| restore / build / run exit codes | 0 / 0 / **2** |
| Aggregate peak memory | 324,592 KiB. No guard stop. |
| Run conditions | Every `dotnet` call set the certificate, telemetry and first-run environment variables. Package sources were cleared (offline). One job (`-m:1`). |

```
SUMMARY: 31 checks — PASS 19, FINDING 11, FAIL 0, INFO 1
EXIT 2: no contract failures, but FINDINGs need a human decision (see README).
```

"31 checks" means 31 case-level verdicts, not an assertion count: 29 lattice
cases (T01–T19, R01–R10), plus I01 and I02.

### Translation and identity: T01–T19, PASS 19

- All 19 cases were byte-exact, with 0 one-below and 0 mismatched pixels.
- Every uncovered pixel was `(0,0,0,0)`.
- Inputs were unchanged and results were deterministic across two calls.
- Clipped markers were absent from the output.
- T01 also printed an INFO note inside its PASS: identity returns the **input
  instance**, as `if (placement.IsIdentity) return redraw;` says.

### Lattice rotations: R01–R10, FINDING 10

Geometry was exact in every case and every uncovered pixel was clear. Every
deviation was **exactly −1** in one or more channels.

| Case | One-below pixels | Of which alpha 255→254 | Markers that read one below |
| --- | --- | --- | --- |
| R01 A +90 | 3 / 35 | 1 | G |
| R02 A −90 | 2 / 35 | 1 | G |
| R03 A 180 | 7 / 35 | 4 | R, G |
| R04 A −2,+1, 180 | 3 / 35 | 2 | — |
| R05 A 360 | 15 / 35 | 7 | R, G, B, Y |
| R06 B +90 | 3 / 63 | 2 | R |
| R07 B +1,−1, +90 | 4 / 63 | 2 | G |
| R08 B 180 | 12 / 63 | 6 | R, G, O, B |
| R09 C 180 | 9 / 40 | 4 | R, G |
| R10 B −1,+2, −90 | 2 / 63 | 1 | G |
| **Total** | **60** | **30** | |

- The translucent markers M (α128) and C (α100) were byte-exact wherever they
  landed.
- Representative lines:
  - R03: `(6,4) <- src (0,0) [R]: expected (220,30,40,255) got (219,30,39,254)`.
  - R05: `(0,0) <- src (0,0) [R]: expected (220,30,40,255) got (219,29,39,254)`.

### I01: half-pixel snapping, INFO

+0.5 → 0, +1.5 → +2, +2.5 → +2, −0.5 → 0, −1.5 → −2. Every probe was
byte-exact. This is ties-to-even, `Math.Round`'s default. `OffsetX·W`
reproduced the half value exactly in all five probes. The repair does not
touch this path.

### I02: even×odd +90°, FINDING (two findings in one check)

In the original harness, I02 was a FINDING. The final harness makes the same
geometry a strict FAIL (see I02 above).

- Columns 0 and 7 were clear.
- Column 1 held `(45,45,45,127)` in all 5 rows.
- Column 6 was **clear in rows 0–1** and held `(45,45,45,127)` in rows 2–4.
- In the interior, 12 pixels held exact source colours and 8 were blends.

### Baseline findings and their status

| Finding | Baseline observation | Status |
| --- | --- | --- |
| **F1.** The rotated path truncates near-integer sums (R01–R10). | 60 one-below pixels in 10 lattice rotations, 30 of them with alpha 254. A 360° rotation did not reproduce its input. | **Repaired.** In the final native run, R01–R10 and N01–N17 were byte-exact on the repaired source (scale 1, whole-pixel offsets only). The library trig residue (`cos(−π/2) = 6.123e−17`, `sin(−π) = −1.225e−16`, `sin(−2π) = 2.449e−16`) had put `srcX`/`srcY` a few ulps off source centres, and the truncating cast turned 255 into 254. Exact coefficients put them on the centres. The truncating cast itself is unchanged. |
| **F2.** Straight-alpha bilinear blends against transparent black (I02). | Fringe `(45,45,45,127)` from background `(90,90,90,255)`. | **Unchanged: current policy.** It is now pinned as bytes by I02 and reported as INFO by I03. Premultiplied interpolation would keep RGB at 90; that is arithmetic, not a measured or planned result. No fix is made or promised. |
| **F3.** Fringe inclusion was decided by trig residue (I02). | Column 6 rows 0–1 excluded because `srcY = −0.5 − 1.1e−16`, while column 1 was included in full. | **Repaired.** In the final native run, I02 passed on the repaired source, with both fringe columns fully covered and byte-exact. The baseline source failed it. With exact coefficients both fringe columns sit at exactly −0.5 / size − 0.5, and the unchanged closed edge test includes both. |

### Design notes (not defects, unchanged)

- **Identity aliasing (T01).** An identity placement returns the caller's
  instance. Whether any caller mutates the result was not checked.
- **Ties-to-even snapping (I01).** Half-pixel offsets snap in alternating
  directions. Whether the CSS preview agrees was not measured.
- **`RgbaImage.Paste` with a negative `dx`** would write into the previous row's
  tail, or throw on row 0. Within the linked files its only caller clamps to
  ≥ 0. This is not tested.
- **`IsIdentity` uses a 1e−9 tolerance.** Rotations below that take the
  aliasing identity branch. Not probed.

## Limitations

- **Narrow coverage.** Linked net10.0 copies of the source.
  - The 31- and 53-check runs used five synthetic fixtures of at most 9×7
    pixels, at scale 1 only.
  - The 73-check run added four block fixtures of at most 12×8, with
    k ∈ {½, ⅓, 2, 3}.
  - The 75-check run added U11 and D10: one 4×4 single-pixel fixture at ×2
    and ×½.
  - The 31- and 53-check runs used one runtime, OS and architecture (.NET 10.0.14,
    macOS 27.2.0, Arm64). The 73-check run is recorded only as offline .NET 10.
    The 75-check run is recorded with SDK 10.0.403; neither run's exact runtime
    was reported.
- **Most real placements are outside the byte-exact subset.** The app's
  placements usually have `Scale ≠ 1` and fractional offsets. At quarter turns
  those now take exact coefficients. Apart from G04's single explicit probe
  (scale 1, +0.5 px, 360°), general fractional offsets are untested.
  - The 73-check run measured `Scale ≠ 1` only through the D/U cases:
    whole-pixel offsets and the four scales above, never the app's
    `(W+2·pad)/W`.
  - U11 and D10 stay inside the same restrictions. Their mutation runs show
    sensitivity to two specific sampling changes, not full coverage.
- **General angles are guarded, not verified.** G01–G03 assert a handful of
  hand-derived pixels. There is no general-angle oracle, and no general-angle
  byte comparison between baseline and repair.
- **Determinism is in-process only.** It is checked within one process (two
  calls), not across runs or machines.
- **Unrun.** The net11 production build, `tests/TextureStudio.Core.Tests`, the
  full app, the browser, the CSS preview and real assets were not run for this
  repair. The 75-check harness was not run on a baseline mirror.
- **Who measured what.**
  - Native measurements: the historical record (31 checks),
    [Final native regression run](#final-native-regression-run) (53 checks),
    [73-check native run](#73-check-native-run-2026-11-08-utc) and
    [75-check native run](#75-check-native-run) (repaired source plus mutations
    M1 and M2).
  - Reasoning, not measurement: the [Review notes](#review-notes-read-only) and
    every "derived" statement. They come from reading the code and the
    reported totals. Nothing was executed during the review.
  - Pre-closure hashes: the 75-check record's `Program.cs` hash predates the
    comments-only edit that replaced its UNRUN comments. The supervisor's
    re-run of the final comments-only file is not recorded here.
