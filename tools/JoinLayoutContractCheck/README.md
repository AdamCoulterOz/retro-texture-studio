# JoinLayoutContractCheck

## Status

- **Measured, historical:** the native supervisor ran the *previous* version of this harness offline with
  .NET SDK 10.0.403. Result: **PASS 17, FAIL 3, INFO 29**. All **95** hand-derived intermediates agreed
  (0 DERIV), and it exited **1**. Those counts matched the pre-run hand expectation. That run did not include
  anything listed under "added since" below.
- **Measured, current (2026-11-09 UTC):** the native supervisor restored offline, built and ran the
  expanded harness with .NET SDK 10.0.403. Result: **PASS 19, FAIL 6, INFO 50**, all **142** hand-derived
  intermediates agreed (0 DERIV), exit **1**. This confirms the predicted diagnostic mismatches in
  `C1.manifest`, `C1.pixels`, `C1-MIRROR.manifest`, `C1-MIRROR.pixels`, `C2.pixels` and `C2-MIXH.pixels`.
  No existing assertion was removed or relabelled, and no production layout fix was made.

**What this is:** limited linked-source diagnostic evidence. It is **not app validation.** It compiles nine real
files from `src/TextureStudio.Core` into a separate net10.0 console. The console uses no packages and has no
network access. Those files then run against tiny synthetic solid-colour fixtures. The production projects
target net11.0. The harness does not run `StudioState`, the browser canvas (`interop.js`), any game plugin, any
game art or any packaging. Where this README says how the app composes images, that description comes from
reading the source (file:line given) and was never executed.

## Reproduce

Run it from the tool's own folder so that its `global.json` (.NET 10 SDK, `latestFeature`) and `NuGet.Config`
(all sources cleared) apply:

```sh
cd tools/JoinLayoutContractCheck
dotnet run -c Release
echo "exit=$?"
```

If restore or build asks for a package or a different SDK, report it. Do not add a source or retarget.

## Exit codes and tags

| Exit | Meaning |
|---|---|
| 0 | Every documented contract checked held for these fixtures |
| 1 | At least one contract **FAIL**. Diagnostic only: nothing is fixed |
| 2 | **DERIV**: the harness's own hand arithmetic disagrees with the code. Treat every PASS/FAIL as unconfirmed. Overrides 1 |
| 3 | Unhandled exception |

- **PASS / FAIL**: a cited documented contract held or did not hold.
- **INFO**: an observation, a current-source prediction, a four-edge verdict, a hypothetical-risk illustration
  or a policy note. INFO never affects the exit code. Disputed manifest geometry is only ever reported, never
  asserted as correct.
- **DERIV**: printed only when a hand-derived intermediate disagrees. If source changes, re-derive the
  fixtures.

## Cases

The hand derivations sit as comments beside each fixture in `Program.cs`.

### C1 and controls: horizontal join with mixed heights (`a`=1x2, `b`=1x1, unit 64, gutter 8)

- **Contract:** StitchRun's doc says "Mixed footprints sit on the bottom/left edge, **matching how the layout
  places cells**" (`SheetComposer.cs:149-151`).
- **Manifest:** a (8,8) 64x136 has bottom 144. b (72,8) 64x64 has bottom 72. So `C1.manifest` is a FAIL.
- **Pixels:** the composed art is green (72,76) 64x64. 0 of b's 4096 pixels land in b's cell. The offsets
  (dLeft, dBottom) are a(0,-4) and b(0,+68). So `C1.pixels` is a FAIL.
- **Controls:** `C1-H`, `C1-V` and `C1-VMIX` are expected to PASS.
- **Measured status:** this case and its controls were in the measured run.

### C1-MIRROR (measured in the current run): the same members, with the short member leading (`b`=1x1, then `a`=1x2)

The hand-derived positions:

| | manifest cell | stitched (32x32) | composed art | own px in cell |
|---|---|---|---|---|
| b (lead, green) | (8,8) 64x64 | (0,16) 16x16 | (8,76) 64x64 | 0 / 4096 |
| a (red) | (72,8) 64x136 | (16,0) 16x32 | (72,12) 64x128 | 8192 / 8192 |

- **Composition:** the union is (8,8) 128x136 with 2 columns. FitInto scales x4 with offset (0,4).
- **Pixel offsets:** b(0,+68) and a(0,-4). The join order changes nothing relative today.
- **Expected:** `C1-MIRROR.manifest` and `C1-MIRROR.pixels` are both FAIL.

### C2 and C2-U: grid with unequal per-row widths

- **C2:** the planner aligns columns and leaves holes. StitchGrid packs each row separately. p, r and s land
  +8px from their cells and q lands -8px. `C2.pixels` is a FAIL.
- **C2-U:** a uniform 2x2 control, expected to PASS.
- **Measured status:** both were in the measured run.

### C2-MIXH (measured in the current run): mixed heights in one grid row

The rows are `[p=1x2, q=1x1] / [r=1x1, s=1x1]`, with Columns 2, unit 16, gutter 8. Each member has its own
opaque colour (red, green, blue, yellow).

| | manifest cell | stitched (32x48) | composed art | own px in cell |
|---|---|---|---|---|
| p (lead, red) | (8,8) 16x32 | (0,0) 16x32 | (8,8) 16x32 | 512 / 512 |
| q (green) | (24,8) 16x16 | (16,16) 16x16 | (24,24) 16x16 | 0 / 256 |
| r (blue) | (8,40) 16x16 | (0,32) 16x16 | (8,40) 16x16 | 256 / 256 |
| s (yellow) | (24,40) 16x16 | (16,32) 16x16 | (24,40) 16x16 | 256 / 256 |

- **Composition:** the union is (8,8) 32x48 with 2 columns. FitInto is 1:1 with offset (0,0). The manifest
  puts q at the top of its two-unit row. StitchGrid puts q at the bottom, so q's art falls in no manifest cell
  at all.
- **Expected:** `C2-MIXH.pixels` FAILs with offsets p(0,0), q(0,+16), r(0,0) and s(0,0).
- **No manifest contract is asserted.** None of the documents read states the grid planner's in-row
  alignment.
- **Assumptions carried from C2/C1 without re-reading the source:** grid cells butt on both axes, and a short
  member sits at the top of its band. If either is wrong, DERIV fires.

### Four-edge verdicts (new, UNRUN, INFO only)

Each member line now lists all four edge deltas (art minus cell) and the size delta. Each run then gets one
verdict:

- **EXACT:** every member's art box matches its cell exactly.
- **UNIFORM RUN-WIDE PADDING:** all four edge deltas are the same for every member.
- **FOOTPRINT/ART-SIZE DIFFERENCE:** one edge on each axis shares a run-wide delta, so no member is displaced.
  The other edges differ only because the art and cell sizes differ. A note flags when the size difference
  equals the `Span()` gutters.
- **PER-MEMBER MISMATCH:** on some axis, neither edge shares a delta.

A verdict never changes a `.pixels` result. It also shows where a selected-edge PASS hides a difference.
`C1-VMIX` passes at left & top, but a's art is 8px narrower than its Span cell and b overhangs its cell by 4px
on the right. Letterboxing is reported, not judged.

Expected verdicts:

| Fixture | Verdict |
|---|---|
| C1-H, C1-V, C2-U | EXACT |
| C1-VMIX | FOOTPRINT |
| C1, C1-MIRROR | PER-MEMBER on y, plus a footprint dH -8 |
| C2 | PER-MEMBER on x |
| C2-MIXH | PER-MEMBER on y |

### C3: PackComposer lookup contract (unchanged, not app end-to-end)

- **Controls:** `C3.decode`, `C3.warm`, `C3.empty` and `C3.inputs` are expected to PASS.
- **INFO:** a cache-only lookup on a cold cache leaves a 64/64 transparent hole in a non-null sheet. This
  reproduces the `StudioState` lookup *pattern* at commit `380c7be`.
- **Local StudioState fix:** a guarded local source fix for StudioState's cold-original Pack lookup exists
  separately in the working tree. It is **not compiled, not browser-tested and not executed by this
  harness**, and C3 does not exercise it. StudioState line numbers cited here may not match the edited file.

## Source-traced consumer hazards (why there is no safe planner-only fix)

The C1-MIRROR and C2-MIXH sections bottom-align the observed cells inside the harness. That builds a
*hypothetical* manifest. They then apply the app's transcribed rules to it, plus the linked StitchGrid. No
production code changes and `StudioState` does not run.

The app has two relevant rules:

- **Column inference:** the column count is the number of cells that share the lead's Y
  (`StudioState.cs:2865`).
- **Union origin:** the union starts at the lead's (X,Y) (`StudioState.cs:2880-2882`). The slicer then cuts by
  that union (`StudioState.cs:3208-3219`).

What those rules give on the hypothetical manifest:

| Hypothetical | Columns | StitchGrid | Union | Cell px outside union |
|---|---|---|---|---|
| C1 order: b → (72,80) | 2 → 1 | 16x48 (was 32x32) | (8,8) 128x136 | none |
| Mirror: b (lead) → (8,80) | 2 → 1 | 16x48 | (8,80) 128x64 | a: 4608 / 8704 |
| C2-MIXH: q → (24,24) | 2 → 1 | 16x80 (was 32x48) | (8,8) 32x48 | none |

- **Grouping breaks in every case.** The C1 order hides the crop. The mirror order exposes it: the lead's Y
  becomes the union top, so the taller member's top is cut off.
- **False confidence:** both C1 hypotheticals would make `*.manifest` PASS while the app path breaks.
- **Platter segments** read the manifest (`SheetComposer.cs:24-25`). An independent consumer review reported
  that they also break under this change. This harness does not model the platter.

## Deferred owner decisions (no fix attempted)

1. **Flat-run cross-axis:** should a cell include `Span()` gutters that whole-unit art does not cover? Or
   should the art or the cell be padded differently?
2. **Grids:** column-aligned with holes (planner) or row-packed (StitchGrid / `SplitJoinedBake`)? That applies
   to mixed widths. For mixed heights, which edge do members align to within a row?
3. **Coupled changes:** any alignment change must move the planner, the app's column inference, the
   lead-origin union, the slicer and the platter together.

## Isolation and limitations

- **Isolation:** `Directory.Build.props`/`.targets` block settings inherited from parent folders, and
  `NuGet.Config` clears every package source. There are no PackageReferences.
- **Linked files:** nine files are linked. `ModelOutputSizes.cs` and `OpenAiImageClient.cs` are needed only
  because `ProjectModel.cs:357` depends on them. The HTTP code is never called.
- **Not modelled:**
  - Only synthetic `TileKind.Full` fixtures are used. Cutout matte and inset are not modelled.
  - `RgbaImage.Paste` copies alpha-0 bytes instead of compositing them.
  - The browser placement is a C# transcription of `interop.js:770-773`, and only integer scales are used.
- **Pinned source:** fixture geometry is pinned to commit `380c7be`. The new fixtures reuse C1/C2 planner rules
  without re-reading the source.
- **Scope:** no production code was changed. Nothing is auto-fixed. The App is **not** shown fixed or
  validated by anything here.
