# PackArchiveContractCheck

**Status: MEASURED (2026-11-09 UTC).** The native supervisor restored offline, built and ran this
with .NET SDK 10.0.403: **9 PASS, 0 FAIL, exit 0**. The observed results matched the hand-derived predictions.

**What this is:** limited, linked-source diagnostic evidence about the assumptions behind the guarded local
`PackAsync` change (`src/TextureStudio.App/Services/StudioState.cs:246-254`, uncommitted in this worktree). It
runs the **actual** `StardewArchive`, `StardewGame.PlanPack` and `PackComposer` against one tiny synthetic sheet.

**What this is not:** it does **not** compile, run or browser-test the App fix. The App targets **net11.0** and
is neither built nor executed. `StudioState`'s lambda is not copied or reproduced. All Core source is compiled
here for **net10.0**, so a PASS is evidence about the net10 build of that source, not about the shipped build.

## Run

From the worktree root:

```sh
cd tools/PackArchiveContractCheck
dotnet run -c Release
echo "exit=$?"
```

Run it from this folder so its `global.json` (.NET 10 SDK, `latestFeature`) and `NuGet.Config` (every package
source cleared) apply. If restore asks for a package, or the build hits a net11-only API in a linked Core file,
report that. Do not add a source, a package, a stub or retarget anything.

**No external calls.** The harness makes no network calls and reads no files, game installs or art. The fixture
is built in memory. `OpenAiImageClient`, `GeminiImageClient` and the ChatGPT plan client are compiled because the
whole of Core is linked, but they are never called.

## Exit codes and output

| Exit | Meaning |
|---|---|
| 0 | Every check PASSed |
| 1 | At least one check FAILed. The line explains the diagnostic. Nothing is auto-fixed |
| 2 | Setup (fixture, `OpenArchive` or `PlanPack`) threw before any check could run |

Each line is either `PASS <name>: <detail>` or `FAIL <name>: <diagnostic>`. A pixel FAIL reports how many pixels
differ and the first `(x,y)` with the expected and actual RGBA. A byte FAIL reports the first changed index. One
`INFO` line states the scope. The run ends with `SUMMARY`.

**Hand-derived expectation, confirmed by the native run:** 9 PASS, 0 FAIL, exit 0.

## Fixture

The colours are independent closed forms written in `Program.cs` (`Fixture`). No Core code is used to derive them.
`Content/Characters/SyntheticFixture.xnb` is a recognised Characters path with the default 16x32 cell, and its key
is `ch-syntheticfixture`. It holds a 48x32 sheet of three cells, and every pixel is opaque, so premultiplication
is the identity:

| Cell | Tile id | Pixel (x,y) |
|---|---|---|
| 0, art A | `.0000` | (16+8x, 8+4y, 40, 255) |
| 1, art B | `.0001` | (220, 12x, 200−5y, 255) |
| 2, padding | `.0002` | (255, 255, 255, 255), flat |

The redraw for `.0000` is 32x64: (3+7x, 250−3y, x XOR y, x==0 ? 128 : 255).

A second, empty file `Content/Data/Inert.xnb` is passed in because `OpenArchive` refuses a single file
(`StardewGame.cs:138-144`). This mirrors `StardewTests.OpenOneSheet`.

The XNB writer and `Premultiplied` are ported **verbatim** from `tests/TextureStudio.Core.Tests/StardewTests.cs`
(:1568-1580, :1632-1671). They are fixture generation, not production logic. They are copied because that file
depends on xUnit and cannot be linked without a package.

## Checks

1. **Fixture_SyntheticSheetIsAsDescribed:** the art cells are non-flat, the padding is flat and everything is
   opaque. `XnbFile.ReadTexture` reads the fixture back exactly.
2. **Archive_TilesAreOnlyTheTwoArtCellsAndLayoutIsThreeCells:** checks the following:
   - `Tiles` is exactly `[.0000, .0001]`, Cutout, 1×2.
   - `BlankCellsSkipped` is 1 and there are no skipped assets.
   - `SheetLayouts` is `{ch-syntheticfixture: (Characters/SyntheticFixture, 48, 32, 16, 32, 3)}` with 3 cells.
   - Rule: `StardewArchive.cs:207-236`.
3. **Decode_KnownCellIsTheExactCropAndFixtureBytesAreUnchanged:** decoding A and B gives their exact crops, all
   512 px each. Mutating a returned crop does not affect the next decode, and the XNB bytes are unchanged.
4. **Decode_ExcludedFlatPaddingCellStillDecodesOpaque:** `.0002` is not in `Tiles`, but `Decode` still returns
   512 opaque white px. This is **expected current behaviour, not a defect**: `Decode`/`Locate` never consult
   `Tiles` (`StardewArchive.cs:152-178, 238-251`). It is why a caller needs a membership guard.
5. **PlanPack_RedrawFirstThenOriginalForBothOtherCellsAtScale2:** checks the following:
   - There is one entry, `assets/Characters/SyntheticFixture.png`, with a 96x64 canvas, `PackScale` 2 and no
     skipped keys.
   - Its placements, in order, are:
     - `.0000` Redraw at (0,0,32,64)
     - `.0001` Original at (32,0,32,64)
     - `.0002` Original at (64,0,32,64)
   - All transforms are None, and the targets are hand-derived.
   - The padding cell **is** planned as Original (`StardewGame.cs:196-205`).
6. **Compose_MembershipGuardedLookup_…:** a **test-owned** lookup decodes Originals only for keys in
   `archive.Tiles`. All 24,576 output bytes are checked:
   - x 0..31 is the redraw, exactly.
   - x 32..63 is B, nearest-neighbour ×2.
   - x 64..95 is transparent.
   - The lookup call order is checked, and the redraw and XNB inputs are unchanged.
7. **Compose_UnguardedDecodeLookup_PaintsPaddingOpaque:** the contrast case. Decoding every Original key paints
   the padding slot opaque white. This is expected current behaviour.
8. **Compose_ColdCacheOnlyLookup_ReproducesMissingOriginalHole:** a cache-only lookup with an empty cache returns
   a **non-null** sheet whose untouched art cell (x 32..63) is transparent. This is reported as a **reproduced
   integration pattern**. It is not App execution, and how cold a real session is at pack time has not been
   observed.
9. **Compose_WarmCacheWithCorrectArt_AgreesWithGuardedLookup:** the cache-only lookup, warmed with A and B painted
   from their closed forms rather than decoded, gives output byte-identical to the expected canvas and to check 6.

If a check FAILs, the assumption it states is wrong for the current source. Report it. Do not edit the source or
the expected output to make it pass.

## Project and isolation

- `PackArchiveContractCheck.csproj` (pre-existing and unchanged here) is a net10.0 console app with no
  PackageReferences. It links every `src/TextureStudio.Core/**/*.cs` except `obj`/`bin`. No production project is
  referenced or retargeted, and there are no stubs.
- `Directory.Build.props` / `.targets` stop MSBuild from importing anything from parent folders. `NuGet.Config`
  clears every source.
- **Risk:** this is the first net10 compile of *all* of Core. If one file uses a net11-only API, the build fails.
  That would be a finding to report, not something to work around.

## Limits

- One synthetic Characters sheet, Cutout only, fully opaque. The checks do not cover premultiplied alpha
  round-trips, LZX, row bands, Full/terrain flat tiles or other families.
- The `Paste` alpha behaviour (it copies bytes and does not composite) is what is checked, not what a PNG encoder
  or the game does with it.
- It proves nothing about the App fix's compiled behaviour, `_tileOrder` contents, `GetOriginal` caching, the
  browser codec or the written pack files.
- Line references are pinned to commit `380c7be` plus the uncommitted `StudioState.cs` change.
