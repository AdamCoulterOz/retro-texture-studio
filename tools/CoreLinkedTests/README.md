# CoreLinkedTests: Core test suite as a net10.0 linked-source diagnostic

**Latest completed green checkpoint (2026-11-09 UTC): 1,513 passed, zero failures/skips.** This includes
the provider classifier, image clipping, extreme-offset, constructor, crop and scale regressions plus
empty-shape compatibility, aspect-floor selection, and independent boundary-review controls. Two real-game integration tests remain explicitly excluded.
This count describes the saved core-review-green receipt; later unfinished tests are not included.

**Original baseline measurement (2026-11-09 UTC).** Offline restore, build and filtered test execution
succeeded with .NET SDK10.0.403. **172 passed, 0 failed, 0 skipped.** The two real-game
tests were explicitly excluded; neither appears in the result list. The generated runtimeconfig
contains numeric `System.GC.HeapHardLimit:1073741824` as intended. This remains net10
linked-source Core evidence, not production net11 or App validation.

## What it is

- One net10.0 xUnit test project that compiles, **unchanged and by link**:
  - every `src/TextureStudio.Core/**/*.cs` (production Core, excluding `obj/` and `bin/`)
  - every `tests/TextureStudio.Core.Tests/**/*.cs` (`CoreTests.cs`, `StardewTests.cs`,
    `ChatGptPlanTests.cs`, excluding `obj/` and `bin/`)
- Packages are exactly the ones in the real test csproj: `coverlet.collector 6.0.4`,
  `Microsoft.NET.Test.Sdk 17.14.1`, `xunit 2.9.3`, `xunit.runner.visualstudio 3.1.4`. No other
  package, version or feed is used.
- There are no stubs and no copied implementations, and no source or test file was edited.
  Production projects stay on net11.0, and nothing references this project.
- It is isolated from the rest of the repo. `Directory.Build.props/.targets` stop MSBuild's
  upward import search. `NuGet.Config` clears every source, fallback folder and audit source.
  `global.json` pins SDK 10.0.100 with `latestFeature`. The project includes no other tool
  folders, and default compile globbing is turned off.

## Safety audit (source read in full, 2026-11-09, baseline 380c7be)

Discovered: 127 test methods = **174 test cases** (Core 37, Stardew 126, ChatGptPlan 11).
With the default filter, **172 cases** should run.

| Hazard looked for | Finding |
|---|---|
| Network / HTTP | None in tests. In Core, `OpenAiImageClient`, `GeminiImageClient`, `ChatGptPlanClient` and `ChatGptPlanAuth` take an injected `HttpClient`. No test creates one or calls an async network method. ChatGPT tests only call pure statics: `CodeChallenge`, `RedirectFor`, `BuildAuthorizeUrl`, `ParseCallback`, `ParseTokenResponse`, `ReadStream`, `ParseModels`. |
| Paid provider calls | None. Model-size tests (`ModelOutputSizes.*`, `IsOpenAiModel`) are just arithmetic and string checks. |
| Keys / credentials / secrets | None read. The tokens in ChatGPT tests are literal fakes (`"at"`, `"rt"`, an unsigned `e30.<payload>.sig` JWT). Nothing touches the Keychain, a credential store or a key env var. |
| Processes | None (no `Process` in tests or Core). |
| Writes | None. Neither tests nor Core write any file, temp files included. |
| Giant fixtures / CPU | The largest image is 512x512 RGBA (about 1 MB). `GeneratedFactorFor(sideUnits: 4000)` is a loop of at most 16 arithmetic steps. `PlanLayoutRuns`' `while (true)` grows `side` until the packing fits and ends on every test input. |
| **Real local game art** | **Two tests. Both are excluded by default (see below).** |

### Excluded hazards (not silently dropped)

1. `TextureStudio.Core.Tests.CoreTests.BlakeStoneArchive_ParsesRealAogData`
   - The static field `VswapPath` checks `$BSTONE_VSWAP`, then the hard-coded
     `/Users/adam/Code/GitHub/AdamCoulterOz/bstone/data/VSWAP.BS6`. If the file exists, the
     test reads all of it and decodes every sprite.
   - It only reads, and its size is bounded (one VSWAP of a few MB). But it is real
     copyrighted game data at a personal path, which is outside the diagnostic's scope.
2. `TextureStudio.Core.Tests.StardewTests.StardewArchive_SlicesRealContent`
   - The static field `ContentPath` checks `$STARDEW_CONTENT`, then
     `~/Library/Application Support/Steam/steamapps/common/Stardew Valley/Contents/Resources/Content`,
     then `~/.local/share/Steam/...`. If one exists, the test runs `Directory.GetFiles(..., AllDirectories)`
     over the whole Content tree, reads every matching XNB into memory, LZX-decompresses it
     and slices more than 10,000 tiles.
   - It only reads, but it is real game data and its memory use is **not bounded** by the
     test. It is the one plausible risk to the 2 GiB cap.

Both tests silently `return` (and pass) when no data is found. They are excluded by name
through `VSTestTestCaseFilter` in the csproj, so they show up as not run rather than as a
misleading pass.

**Residual, harmless:** the two static initialisers still run when their test classes load.
They make `File.Exists` / `Directory.Exists` probes on those paths and read
`$BSTONE_VSWAP` / `$STARDEW_CONTENT` / `$HOME`. These are existence checks only. Nothing is
opened.

## Bounds

- `xunit.runner.json` (copied to output): no assembly or collection parallelism,
  `maxParallelThreads: 1`.
- `CoreLinkedTests.runsettings`: `MaxCpuCount 1`, `DisableParallelization`, a 10-minute
  `TestSessionTimeout`, and `TreatNoTestsAsError`.
- `System.GC.HeapHardLimit` is 1 GiB in the generated runtimeconfig, so the testhost hits a
  managed OOM before the supervisor's 2 GiB process cap. This is a backstop, not a
  guarantee. Check `bin/Release/net10.0/CoreLinkedTests.runtimeconfig.json` for
  `"System.GC.HeapHardLimit": 1073741824`. If the value comes out as a string and the runtime
  reads it as hex, the limit is just much larger, which is harmless but means it isn't working.
- `coverlet.collector` is referenced only to match the real project. It stays inert unless
  someone passes `--collect`, so don't.

## Intended commands (run from this folder, offline)

```sh
dotnet restore CoreLinkedTests.csproj
dotnet build   CoreLinkedTests.csproj -c Release --no-restore
dotnet test    CoreLinkedTests.csproj -c Release --no-build
```

Don't pass `--filter` unless it restates both exclusions above, because a command-line filter
**replaces** the default one. Expect 172 passed, 0 skipped, with the two excluded tests absent.

## Semantic differences from production (read before trusting a result)

- **TFM:** net10.0 runtime and BCL instead of net11.0. Behaviour that depends on BCL version
  can differ, for example JSON serialisation details, `Uri` parsing and LINQ ordering edge
  cases. A pass here does not prove a pass on net11.
- **Language version:** the SDK 10 default is C# 14. If Core uses a newer C# or net11-only
  API, the build fails. That is a finding to report, not something to patch here.
- **One assembly:** Core and the tests compile together into `CoreLinkedTests.dll`.
  - `internal` Core members become visible to the tests (production enforces assembly
    boundaries).
  - `typeof(X).Assembly` and assembly-name logic would differ (none was found in Core).
  - The `global using Xunit;` and the implicit usings now apply to the production sources too.
    No Core identifier collides with an xUnit type name (`Assert`, `Record`, `Fact`, ... were
    checked).
- **Packages:** the transitive closure resolves for net10.0, not net11.0. Restore succeeds
  only if every transitive package at that resolution is already in the global packages
  folder. If one is missing, report it. Don't add a source.
- **Scope:** Core only. **This is not App, server, WASM, desktop or runtime validation.** It
  says nothing about `src/TextureStudio.App`, including the locally modified
  `Services/StudioState.cs`, which this project does not compile.

## Files

`CoreLinkedTests.csproj`, `CoreLinkedTests.runsettings`, `xunit.runner.json`, `README.md`
(new). `NuGet.Config` (comment updated, settings unchanged). `global.json` and
`Directory.Build.props/.targets` were left as they were.
