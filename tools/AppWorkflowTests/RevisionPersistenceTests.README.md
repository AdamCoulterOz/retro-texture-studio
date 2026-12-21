## Supervisor clarification before production fix

The raw-audit-only failure test was too strict: a failed best-effort raw audit does not make a
successfully saved composite unsafe to reload. It now requires that successful composite path.
A separate all-archive-writes-refused case pins the intended in-memory-only/null-pointer behavior.
The suite now has 11 cases (10 provider countdowns, about 50 seconds). Historical predictions
below describe the author's initial 10 cases and are superseded by this clarification.

# RevisionPersistenceTests: offline red tests for revision persistence

**Status: prepared, not executed.** Nothing was restored, built or run. Every outcome below is
predicted from reading the working tree (baseline `380c7be` plus uncommitted edits, including
another worker's in-flight `StudioState.cs` changes). Line numbers were re-read during
authoring and may drift; method names are authoritative.

## Files (all new; no existing file was edited)

| File | Role |
|---|---|
| `Tests/RevisionPersistenceTests.cs` | 7 test methods, 10 cases |
| `Fakes/RevisionFakeImage.cs` | `FAKE` + int32 LE width + int32 LE height + RGBA codec, preview string, `ANNO` annotation marker |
| `Fakes/RevisionFakeStore.cs` | In-memory workspace rooted at `A`, copy-on-read/write, content-matched write refusal, read/write logs |
| `Fakes/RevisionJsRuntime.cs` | Strict scripted `IJSRuntime` over the store and FAKE codec; armable faults; everything else refused and recorded |
| `Fakes/RevisionGeminiHandler.cs` | Terminal `HttpMessageHandler` that returns only queued canned Gemini replies, counts sends and refuses the rest |
| `Fakes/RevisionSeed.cs` | Seeded `project.json`, original sheet, fixture key file, pixel facts, `MarkMiddle` |
| `Fakes/RevisionSession.cs` | Real `StudioState` wired like `Program.cs`, signals, task tracking, cleanup, invariants, 20 s bound |
| `RevisionPersistenceTests.README.md` | This file |

The existing `AppWorkflowTests.csproj` already compiles `Fakes/*.cs` and `Tests/*.cs`, so it needs
no change. None of the new types share a name with an existing harness or production type.

## The defect, from source (`src/TextureStudio.App/Services/StudioState.cs`)

| Where | Fact |
|---|---|
| `ReviseJobAsync` 4984, 5066-5067 | `job.SheetFile = await ArchiveRawSheetAsync("rev", resultPng, …) ?? job.SheetFile` runs **before** decoding or compositing. |
| 5073-5078 | It then decodes the original and the raw reply, runs `RevisionTools.CompositeRegions`, `EncodePngAsync`, then `AttachSheetPngAsync` (the in-memory sheet becomes the composite). |
| `ArchiveRawSheetAsync` 3131-3150 | Writes `generations/{yyyyMMdd-HHmmss}-{group}-{kind}.png`. On a write failure it returns null, so `?? job.SheetFile` keeps the **old** pointer. |
| `AttachSheetPngAsync` 4960-4968 | Sets `RawPng`, clears `Sheet`, then awaits `imageSize` and `pngPreviewDataUrl`. A fault part-way leaves the job half-attached. |
| `CloseJobTab` 1317, 1324 | A Ready job with a `SheetFile` drops `RawPng`/`Sheet`. |
| `SelectJobAsync` 892, 902-914 | A Ready job with `RawPng == null` and a `SheetFile` reloads that file (`wsRead`) and re-attaches it. |
| `SyncJobHistory` 1158 / `RestoreJobHistory` 1197, 1225 | `SheetFile` is persisted in `project.json` and restored next session (Ready with no SheetFile becomes Interrupted). |
| `CloseWorkspaceAsync` 5136 → `FlushAsync` 5334 | Cancels the debounced auto-save, awaits any save in flight, writes `project.json`, closes, resets. |
| `RevisionTools.CompositeRegions` (Core) | `featherPx = 4`. For the 1×1 region at (1,0): edge 0, so alpha = 1/4. The middle pixel becomes (40·.75+200·.25, 80·.75+160·.25, 120, 255) = **(80,100,120,255)**. The other two pixels are outside every region and stay unchanged. |
| `ApiErrorClassifier.IsTransient` | Only 429/500/502/503/504 are retried. A 400 is thrown once. |

The other worker's edits (claim before first await, fresh `Cts` per revision, `finally` returning
to Ready, `CloseWorkspace` cancelling in-flight jobs) do **not** change the archive-then-composite
order above. The predictions below were re-checked against that latest text.

## Fixture

- Store `A` holds exactly three files:
  - `project.json`: one group `fixture-sheet` with one tile key, so the loader's ownerless-empty-group prune keeps it.
  - One Ready `generate` job `fixjob01` with `SheetFile = generations/fixture-original.png` and a 3×1 manifest. It has no open tabs, so `RestoreUiState` fires no background select.
  - `generations/fixture-original.png` = FAKE 3×1 `(10,20,30,255) (40,80,120,255) (70,80,90,255)`.
  - `gemini-api-key.txt` = `offlinefixturekey`. This is the only credential text in the tests, read only through the fake `wsRead`. The `ApiKey` setter is never used, so `PersistApiKeyAsync` never writes.
- The raw provider reply is FAKE 3×1 `(200,160,120,255)` ×3. The expected composite is FAKE 3×1 `(10,20,30,255) (80,100,120,255) (70,80,90,255)`.
- Flow per test, public API only:
  1. `OpenWorkspaceAsync`
  2. `SelectJobAsync` (preconditions: original bytes, preview, 3×1)
  3. Add a red `RevisionBlock` with region (1,0,1,1) and an instruction
  4. `ReviseJobAsync`
  5. Then `CloseJobTab` / `SelectJobAsync` / `FlushAsync` / `CloseWorkspaceAsync`, depending on the test.

## Tests and predictions (10 cases: 8 red, 2 green)

Format of the custom messages: `Assert.True()` failure with the message
`"<where>: <what>\nExpected: …\nActual:   …"`, followed by xUnit's `Expected: True / Actual: False`.

| # | Test | Prediction | First failing assertion today |
|---|---|---|---|
| 1 | `Revise_ThenCloseAndReopenJobTab_ShowsComposite_AndRawAuditStaysSeparate` | **RED** | After `CloseJobTab` + `SelectJobAsync`: `job.RawPng pixels` Expected `3x1 (10,20,30,255) (80,100,120,255) (70,80,90,255)`, Actual `3x1 (200,160,120,255) (200,160,120,255) (200,160,120,255)`. |
| 2 | `Revise_ThenFlushAndCloseWorkspace_NewSessionReopensComposite` | **RED** | Same pixel message, prefixed `new session, SelectJobAsync`. |
| 3 | `Revise_RawArchiveWriteRefused_KeepsCompositeInMemory_AndSheetFileIsNull` | **RED** | `job.SheetFile must be null`, Actual `generations/fixture-original.png` (the old pointer survives through `??`). |
| 4 | `Revise_CompositeArchiveWriteRefused_KeepsCompositeInMemory_AndSheetFileIsNull` | **RED** | `job.SheetFile must be null`, Actual `generations/<stamp>-fixture-sheet-rev.png` (the raw audit). |
| 5a | `Revise_PostProviderInteropFault_…(studioInterop.decodePng)` | **RED** | `job.SheetFile` Expected `generations/fixture-original.png`, Actual the raw audit path. |
| 5b | `…(studioInterop.encodePng)` | **RED** | Same as 5a. |
| 5c | `…(studioInterop.imageSize)` | **RED** | `job.RawPng pixels` Expected the original, Actual the composite (half-attached). |
| 5d | `…(studioInterop.pngPreviewDataUrl)` | **RED** | Same as 5c. |
| 6 | `Control_Gemini400_IsNotRetried_AndLeavesOriginalSheet` | GREEN | 1 send. Original RawPng, SheetFile, dimensions, preview and Blocks preserved. No `generations/` write. Banner contains `Gemini API 400`. |
| 7 | `Control_CancelDuringArmingCountdown_MakesNoHttpRequest_AndLeavesOriginalSheet` | GREEN | Cancels on the first armed tick. 0 sends, everything preserved, no `generations/` write. |

These assertions pass today, before the red ones:
- Exactly one request, carrying the fixture key, the block prompt, and one inline image equal to `ANNO`+original.
- Annotation regions JSON is `[{"x":1,"y":0,"w":1,"h":1,"color":"#ff0000"}]`.
- The in-memory composite (pixels, exact bytes, preview, 3×1) and `Blocks` cleared right after Revise.
- Exactly one stored file holds the raw bytes verbatim, under `generations/`.
- `CloseJobTab` drops `RawPng`.
- In #2, the persisted `JobHistory` record's `SheetFile` equals the in-memory one.

After the red point, the tests also require (not reached today):
- `SheetFile` is not the raw audit path and not the original.
- The bytes stored at `SheetFile` exactly equal the encoded composite.
- The raw audit is still verbatim.
- The seed original file is unchanged.
- The second session sends 0 HTTP requests.
- Failure cases: the refusal actually fired, the composite survives `CloseJobTab` + `SelectJobAsync` (no `SheetFile`, so pixels are kept), and `Blocks` are cleared.
- Fault cases: the armed fault actually fired, there was exactly 1 send, and the marked block is intact.

`DisposeAsync` adds an invariant failure if any of these occur: a refused HTTP request, an unscripted JS call, a tracked task not settling within 20 s, or the workspace still open after cleanup. None is predicted.

## Fakes: what they do and do not do

- **`RevisionJsRuntime`.** It scripts exactly `pickWorkspace`, `wsProbeWrite`, `wsRead`, `wsList`, `wsWrite`, `decodePng`, `encodePng`, `imageSize`, `pngPreviewDataUrl` and `annotatePng`, with the argument shapes from `WorkspaceService.cs` and `ImageCodec.cs`.
  - Results are produced as Web-default JSON and deserialized into the caller's `TValue`. That is how ImageCodec's **private** `DecodedImage` / `PngDimensions` records are built without reflection on production types. The value is then re-serialized and must reproduce the scripted JSON exactly, otherwise the call is refused.
  - Any other identifier, argument shape, malformed FAKE bytes or escaping path is recorded and returned as a faulted task.
  - Armed faults return a `JSException`.
  - Every call completes synchronously.
- **`RevisionGeminiHandler`.** It is a terminal handler (nothing to forward to, no socket).
  - It accepts only `POST https://generativelanguage.googleapis.com/v1beta/models/gemini-3-pro-image:generateContent?key=offlinefixturekey` with a parseable `contents[0].parts` body, and only while a reply is queued.
  - Everything else is counted, recorded (method + host + path only) and refused.
  - The key value is never stored, only a boolean saying whether it matched.
- **`RevisionFakeStore`.** It is the only persistence. It copies bytes on every read and write.
  - Failures are injected **by content**, so they are independent of whatever file names a fix chooses.

## Time and cleanup

- Each case that reaches the provider waits out production's real 5 × 1 s arming countdown. There are 9 such cases (about 45 s); #7 does not wait.
- Together with the existing 8 fast tests this should stay well under the runsettings' 2-minute `TestSessionTimeout`.
- Every await is bounded by `WaitAsync(20 s)`.
- No 429/5xx case exists, because those would sleep 5/15/45 s in `GenerateWithRetryAsync`.
- Cleanup (`RevisionSession.DisposeAsync`, and the test class disposing every session newest-first) runs in this order:
  1. Unsubscribe `OnChange` signals.
  2. `CancelJob` on tracked jobs.
  3. Await tracked revise tasks.
  4. If the workspace is still open, `CloseWorkspaceAsync`, which flushes: it cancels the pending debounced auto-save, awaits any save in flight, writes `project.json` to the fake store, and cancels queued/running jobs.
  5. Dispose the `HttpClient`.
  6. Report leaks.

## Commands (supervisor, from `tools/AppWorkflowTests`, offline)

```sh
dotnet build AppWorkflowTests.csproj -c Release --no-restore
dotnet test  AppWorkflowTests.csproj -c Release --no-build --filter "FullyQualifiedName~RevisionPersistenceTests"
```

Expect 10 cases: 8 failed (#1-#5d), 2 passed (#6, #7). The existing `README.md`'s predictions
for the other 8 tests predate the other worker's production edits and may be stale. That file
was not touched.

## Limitations (read before trusting a green run)

- **Fake interop proves nothing about the browser.** Not exercised:
  - real PNG encode/decode/size/preview/annotation
  - Gemini returning JPEG/WebP
  - File System Access permissions, the write probe, IndexedDB handle persistence, read-only folders
  - Blazor's real marshalling (`byte[]` travels out-of-band there, not as base64)
  - net11 / WASM. This builds on net10 under xUnit's thread pool; production is single-threaded WASM.
- **Auto-save runs on the thread pool here.** `ScheduleAutoSave` uses `Task.Run`. A debounced save concurrent with test-thread mutation is theoretically possible, but every test's mutations finish well inside the 1.5 s debounce. It is a harness-only race, not a production one.
- **Spec choices that constrain the fix.** These come from the brief, are documented here, and are not derived from source:
  - #3 requires `SheetFile == null` after a raw-only archive failure. A fix that still archives the composite and points `SheetFile` at it would fail #3.
  - #3/#4 need the fix to write the composite through `wsWrite` with bytes exactly equal to `EncodePngAsync`'s output. A batched `wsWriteFiles` write is unscripted and would be refused and recorded.
  - #4 requires the composite archive write to be attempted.
  - #1/#2 assert that `CloseJobTab` drops `RawPng` (current 1324 behaviour) so the reopen is a real reload.
- **Not constrained.** Whether a raw audit is written in the fault cases. Banner wording, apart from the 400 control. The composite's file name.
- **Unverified assumptions.** Reference assemblies were not inspected, by instruction:
  - net10 `IJSRuntime`'s member set. The defensive members mirror `ScriptedJsRuntime`.
  - `InvokeVoidAsync` routing to `InvokeAsync<TValue>`. Void identifiers return `default`.
  - System.Text.Json binding the private positional records through their public constructors. If any of these is wrong, it surfaces as a build error or a recorded unscripted call, not a silent pass.
- **Not exercised.** Style references, OpenAI/ChatGPT-plan providers, `RunGenerationAsync`'s identical `?? job.SheetFile` pattern (4925-4926), Razor UI gating, timestamp collisions in `ArchiveRawSheetAsync` names.
