# AppWorkflowTests: offline regression harness for three job lifecycle defects

**Current status (2026-11-09 UTC).** The latest local run passed 88 of 88 tests against the
actual linked App services. That includes the project-load failure and recovery-state suites,
the strict project-read bridge, style-reference epoch suites, and all six final-save-failure
cases. A failed final save now preserves the open workspace and supports a later close retry. `tools/REVIEW-AND-VALIDATION.md` holds the
authoritative dated status. Everything below, including the checkpoint, is historical
red-baseline evidence, not current status.

**Historical executed checkpoint (2026-11-09 UTC, superseded): offline restore/build succeeded. The expanded suite
first had 13 failures and 25 passes, then 2 failures and 36 passes after revision persistence
and save/close fixes. The remaining failures are the two direct folder-switch cases; these are
known, not skipped, and the close-before-switch UI/guard work is unfinished.

The passing cases cover job cancellation/ownership/re-entry, atomic revision metadata, composite
reload across tabs and sessions, best-effort archives, closed-workspace autosave suppression,
and serialized project writes. All workspaces are tiny in-memory fakes. Provider responses are
canned by a terminal HttpMessageHandler; no external HTTP, browser, real files, or credentials
are used. The original 8 lifecycle tests went from 3 failures/5 passes to all passing.

Detailed predictions below are historical design notes. New suites have their own READMEs.
This is actual linked App service logic on net10, not a production net11/WASM/browser pass.

## What it is

- One net10.0 xUnit project that compiles these files, **unchanged and by link** (no copies, no
  extracted methods):
  - every `src/TextureStudio.Core/**/*.cs`, excluding `obj/` and `bin/` (same glob as
    `tools/CoreLinkedTests`)
  - six App service files, which are exactly what `StudioState`'s constructor needs:
    `Services/StudioState.cs`, `GenerationJob.cs`, `ImageCodec.cs`, `WorkspaceService.cs`,
    `ContentSearchService.cs`, `RecentProject.cs` (needed by `WorkspaceService.RecentsAsync`)
- It does **not** compile Razor/pages, `Program.cs`, `BrowserSupport.cs`,
  `AppUpdateService.cs` or `DragPayload.cs` (StudioState references none of them). It also
  leaves out the Core test suite, every other harness, and any reference to the net11
  production projects.
- `Microsoft.JSInterop` (`IJSRuntime`) comes from `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- Packages are a **subset** of what `tools/CoreLinkedTests` already restored, at the same
  versions: `Microsoft.NET.Test.Sdk 17.14.1`, `xunit 2.9.3`, `xunit.runner.visualstudio 3.1.4`.
  `coverlet.collector` is left out because nothing here collects coverage. No new packages.
- Isolation is copied from CoreLinkedTests:
  - `Directory.Build.props/.targets` stubs stop MSBuild's upward search.
  - `NuGet.Config` clears every source, fallback folder and audit source.
  - `global.json` pins SDK `10.0.100` with `latestFeature`.
  - Default compile globbing is turned off.
  - The managed heap is capped at 1 GiB (`System.GC.HeapHardLimit` = 1073741824).
  - Execution is single-threaded: `xunit.runner.json`, an assembly-level
    `CollectionBehavior`, and the runsettings (`MaxCpuCount 1`, `DisableParallelization`, a
    2-minute `TestSessionTimeout`, `TreatNoTestsAsError`).

## Files (all new, all under `tools/AppWorkflowTests/`)

| File | Role |
|---|---|
| `AppWorkflowTests.csproj` | Linked compile items, FrameworkReference, packages, heap cap |
| `AppWorkflowTests.runsettings`, `xunit.runner.json`, `AssemblyAttributes.cs` | Serial, bounded run |
| `global.json`, `NuGet.Config`, `Directory.Build.props`, `Directory.Build.targets` | Isolation |
| `Fakes/ScriptedJsRuntime.cs` | Fake `IJSRuntime`: one scripted identifier, everything else refused |
| `Fakes/ForbiddenHttpHandler.cs` | Fake handler: counts and refuses every send |
| `Fakes/StudioHarness.cs` | Real `StudioState` wired like `Program.cs`, plus cleanup and invariants |
| `Fakes/TinyFixtures.cs` | 8-byte "PNG", 1×1 manifest, tiny jobs through public initialisers |
| `Fakes/HarnessBounds.cs` | 3 s failure bounds |
| `Tests/CloseWorkspaceJobTests.cs` | Defect 1 (red) + control |
| `Tests/ReviseCancellationTests.cs` | Defect 2 (red) + control |
| `Tests/ReviseClaimTests.cs` | Defect 3 (red) + three controls |

## Source facts the tests rest on (`src/TextureStudio.App/Services/StudioState.cs`)

| Lines | Fact |
|---|---|
| 844 | `public List<GenerationJob> Jobs` is public and mutable. Tests add tiny jobs to it directly. |
| 514-533 | The `ApiKey` setter calls `PersistApiKeyAsync`, which returns at once when `!workspace.IsOpen`. |
| 585-588 | `HasProviderCredential` with the default Gemini model is `!IsNullOrWhiteSpace(ApiKey)`. |
| 1284-1293 | `CancelJob` acts only on Queued/Running jobs. It sets `CancelRequested` and calls `job.Cts.Cancel()`. |
| 1297-1307 | `ArmCountdownAsync` sets `Countdown = 5`, calls `Notify()` (which raises `OnChange`), then awaits `Task.Delay(1000, job.Cts.Token)`. |
| 4758, 4775 | `StartGenerationJobAsync` creates **one** `batchCts` and gives it to every version ("one cancel stops the whole batch"). |
| 4984-4998 | `ReviseJobAsync` checks marks and sheet bytes, then the credential. It does **not** check `job.State`. |
| 5004-5005 | Its first await is `codec.AnnotatePngAsync`, which is outside the `try`. |
| 5007-5010 | It replaces `job.Cts` **only if it is already cancelled**. |
| 5013 | The job becomes Queued only **after** the annotation await. |
| 5073-5077, 5089 | A cancelled revision catches OCE, and the job returns to Ready. |
| 5122-5129, 5131-5147 | `CloseWorkspaceAsync` → `FlushAsync` → `workspace.Close()` → `ResetSessionState()`, which runs `Jobs.Clear()` (5144) without cancelling anything. |
| 5285-5290, 5324 | Auto-save and flush do nothing when the workspace is closed. |
| 2728-2739 | `ResetUrlCache` makes no interop call when the URL cache is empty. |

`GenerationJob.cs:38` — `Cts` is a public settable `CancellationTokenSource`. `ImageCodec.cs:93-96` — `AnnotatePngAsync` → `js.InvokeAsync<byte[]>("studioInterop.annotatePng", png, regions[])`.

## Tests and exact predictions (8 tests: 3 red, 5 green)

xUnit 2.9.3 message wording below is quoted to the best of my knowledge. Whitespace and line
breaks may differ.

### Defect 1: `CloseWorkspaceJobTests`

- **`Control_CloseWorkspaceAsync_ForgetsEveryJob_WithoutJsOrHttp`: GREEN.**
  - `Jobs`, `OpenTabs` and `ActiveJob` are all cleared.
  - The workspace stays closed.
  - 0 interop calls and 0 HTTP sends.
- **`CloseWorkspaceAsync_CancelsQueuedAndRunningJobTokens_BeforeForgettingThem`: RED.**
  - Setup: three in-flight jobs. Two share one batch source; the third ("running (own
    source)") has its own. A Ready job is also present.
  - These pass first: `Jobs` empty, 0 HTTP sends, no unexpected JS.
  - Predicted failure: `Assert.Empty(stillLive)` →
    `Assert.Empty() Failure: Collection was not empty` with
    `Collection: ["queued (batch)", "running (batch)", "running (own source)"]`.
  - The next assertion, `Assert.Empty(cancelledAfterForgotten)`, checks the requested ordering
    ("cancelled before forgotten"). Token callbacks capture whether each job was still in
    `Jobs` at the moment it was cancelled. It is not reached today.
  - Scope: this proves the reset behaviour only. No real `RunBatchAsync` or provider call is
    running, so it does not show what such a loop would then do.

### Defect 2: `ReviseCancellationTests`

- **`Control_CancelJob_DuringRevisionCountdown_ReturnsJobToReady_WithoutHttp`: GREEN.**
  - The job has its own source.
  - The real codec sends the job's own `RawPng` with 1 region.
  - Once the annotation is released, the `OnChange` signal reports Queued with countdown 5.
  - `CancelJob` then returns the job to Ready with `CancelRequested == false` and its block
    kept.
  - Exactly 1 annotation, 0 unexpected JS, 0 HTTP sends.
- **`CancelJob_DuringRevisionCountdown_DoesNotCancelBatchSibling`: RED.**
  - These pass first: revised job back to Ready, 1 annotation, no unexpected JS, **0 HTTP
    sends** (mandatory).
  - Predicted failure: `Assert.False(siblingToken.IsCancellationRequested, "Cancelling a revision cancelled its batch sibling's shared token source.")`
    → the user message, then `Expected: False` / `Actual: True`.

### Defect 3: `ReviseClaimTests`

- **`ReviseJobAsync_CalledTwiceBeforeAnnotationReturns_IsAcceptedOnce`: RED.**
  - Preconditions pass: the first call is parked on the held annotation, and the
    annotation count is 1.
  - The second call on the same Ready job reaches annotation too.
  - Predicted failure: `Assert.Equal(1, _h.Js.AnnotationCount)` →
    `Assert.Equal() Failure: Values differ`, `Expected: 1`, `Actual: 2`.
  - The next assertion, `Assert.NotEqual(JobState.Ready, stateWhileFirstAwaitsAnnotation)`
    (claimed before the first await), would also fail today (state is Ready). It is not
    reached.
- **`Control_ReviseJobAsync_WithoutMarkedRegions_IsRejectedBeforeAnyJsCall`: GREEN.**
  0 interop calls, job stays Ready, banner starts with `⚠`.
- **`Control_ReviseJobAsync_WithoutCredential_IsRejectedBeforeAnyJsCall`: GREEN.**
  - `ApiKey == ""` and `HasProviderCredential == false`.
  - 0 interop calls, job stays Ready, banner starts with `⚠`.
- **`Control_ReviseJobAsync_AnnotationFailure_LeavesJobReadyAndRevisable`: GREEN today.** It
  guards a future claim-before-await fix.
  - After a scripted annotation fault, the job is Ready, its block is kept, and there are 0
    HTTP sends.
  - A new Revise is accepted (annotation count 2, task parked).
  - Today the fault escapes `ReviseJobAsync` (line 5004 is outside the try). Whether it
    *should* escape is not established, so the test accepts either outcome. Only a timeout
    fails it.

Dispose may add its own harness-invariant failure to a test. On the predictions above, none
should happen.

## Fake interaction inventory

**`ScriptedJsRuntime` (IJSRuntime).**
- Exactly one call is scripted: `studioInterop.annotatePng`. It must have result type
  `byte[]` and argument shape `[byte[] png, Array regions]`.
- Each such call records `(SourcePng, RegionCount)` and returns a fresh
  `TaskCompletionSource<byte[]>` with `RunContinuationsAsynchronously`. It never completes on
  its own.
- The test chooses `SetResult(8 bytes)` or `SetException`. Cleanup always uses
  `TrySetCanceled`. Cleanup never completes with bytes, because that could let a parked
  revision re-arm and start a real countdown.
- Every other identifier, or a wrong result type or argument shape, is recorded in
  `UnexpectedCalls` and refused by throwing `UnexpectedJsCallException`. Production `catch`
  blocks can swallow that throw, but not the record.
- Both `InvokeAsync` overloads route the same way.
- Defensive public `InvokeConstructorAsync` / `GetValueAsync` / `SetValueAsync` also refuse
  and record. I assumed newer JSInterop adds these as default interface members, but I did
  not verify it. If the interface lacks them, they are inert extra methods.

Calls each test is expected to make:

| Test | annotatePng | other interop |
|---|---|---|
| Close control / Close red | 0 | 0 |
| Revise-cancel control / sibling red | 1 (released with 8 bytes) | 0 |
| Double revise red | 2 (both cancelled in cleanup) | 0 |
| No-marks / no-key controls | 0 | 0 |
| Annotation failure control | 2 (1st faulted, 2nd cancelled in cleanup) | 0 |

**`ForbiddenHttpHandler`.**
- It is the only handler behind the single `HttpClient`, which is shared by `StudioState`,
  `GeminiImageClient`, `OpenAiImageClient` and any lazily built `ChatGptPlanClient`.
- Each `Send`/`SendAsync` increments `Sends`, records `METHOD host/path` (never headers, query
  or body), and throws. No socket is ever opened.
- Every test is expected to send 0.

**StudioState surface used.**
- Constructor, `ApiKey` setter, `HasProviderCredential`, `Jobs`, `OpenTabs`, `ActiveJob`,
  `OnChange`, `Banner`.
- `ReviseJobAsync`, `CancelJob`, `CloseWorkspaceAsync`.
- `GenerationJob` public initialisers/properties; `WorkspaceService.IsOpen`.
- No reflection and no private members.

## Memory, network and credential safety

- **Network:** none possible through the code under test. The only `HttpClient` is backed by
  the refusing handler, and every test asserts zero sends. `StudioHarness.DisposeAsync`
  re-checks this and throws a harness-invariant failure that xUnit reports with the test.
- **Paid calls:** every revise is cancelled during the arming countdown, or never released
  past annotation. The 5-second countdown never runs out, and `GenerateWithRetryAsync` is
  never reached.
- **Credentials:** the only key text is the literal `appworkflowtests-dummy-not-a-credential`.
  - It is assigned only while the workspace is asserted closed, so persistence is a no-op
    (`StudioState.cs:530`).
  - Nothing reads the Keychain, environment, files, workspace or ChatGPT plan.
  - The HTTP record excludes headers and query strings.
- **Files/browser:** the workspace starts closed and cannot open, because every
  picker/restore call is refused. Nothing writes to disk, and no browser is involved.
- **Memory:**
  - Fixtures are 8-byte arrays and 1×1 manifests. Nothing is decoded.
  - `new GameCatalog()` builds the two game plugins, whose constructors only allocate
    reference tables (no I/O; `StardewGame.cs:231-237`).
  - The heap cap is 1 GiB.
- **Leaks:**
  - Each stateful test calls `ReleaseAndDrainAsync` in `finally`, and `DisposeAsync` calls it
    again. In order it:
    1. unsubscribes `OnChange` handlers and cancels their signals
    2. cancels tracked jobs (through `CancelJob` and `Cts.Cancel()`)
    3. cancels every pending annotation
    4. cancels the jobs again
    5. awaits every tracked task, each within 3 s
  - Any task that does not settle is reported as a leak by `DisposeAsync`, not from `finally`,
    so a cleanup problem never hides a red assertion.
- **Waits:**
  - Every await is bounded by `WaitAsync(3 s)`.
  - Passing paths depend only on `OnChange` and TCS signals, never on elapsed time.
  - There are no sleeps.

## Intended commands (supervisor; run from this folder, offline)

```sh
dotnet restore AppWorkflowTests.csproj
dotnet build   AppWorkflowTests.csproj -c Release --no-restore
dotnet test    AppWorkflowTests.csproj -c Release --no-build
```

Expect 8 tests, 3 failed (the three named above), 5 passed. Do not pass `--collect`.

## Limits: net10 linked harness vs production net11 / browser

- **TFM and language:** this builds on net10.0 with the SDK 10 default of C# 14, against
  `Microsoft.AspNetCore.App` 10.x. Production is net11.0 preview with
  `Microsoft.AspNetCore.Components.WebAssembly 11.0.0-preview.5.*`.
  - If `StudioState.cs` or another linked file uses a C# 15 / net11-only API, or the net10
    `IJSRuntime` has a member the fake doesn't implement, **the build fails**. Report that as
    a finding. Don't change production or other tools to force it.
  - I could not inspect the SDK or package reference assemblies, by instruction. So
    `IJSRuntime`'s exact net10 member set, and the extension method that routes
    `InvokeAsync(id, a, b)` to `InvokeAsync(id, object?[])`, are assumed from public API
    knowledge, not verified.
- **Scheduler:**
  - Production runs on single-threaded browser WASM. Here, continuations run on xUnit's
    synchronization context / thread pool.
  - The three defects are ordering and ownership logic, not timing:
    - no state claim before the first await
    - a shared, uncancelled source being reused
    - `Jobs.Clear()` without cancelling
  - Each test's outcome is fixed by `OnChange` and TCS signals. In particular, the
    revise-cancel tests reach `OperationCanceledException` whether `CancelJob` runs before or
    after `Task.Delay` registers its token.
- **One assembly:** Core and the App services compile together, so `internal` members cross
  what would be an assembly boundary. Test files import `Xunit` per file; there is no global
  using, so production sources don't see xUnit names.
- **What is not exercised:**
  - The browser `annotatePng` implementation.
  - Real `RunBatchAsync`/`RunGenerationAsync` loops, so the sibling test observes the shared
    token, not a sibling actually being stopped mid-batch.
  - The open-workspace close path (`FlushAsync` writing `project.json`, `SyncJobHistory`).
    Opening needs scripting of the whole `LoadFromWorkspaceAsync` interop sequence, which
    would be simulating the workspace rather than exercising the defect.
  - Restore-from-history.
  - UI gating in Razor (e.g. whether the Revise button is disabled while a revise is pending).

## Deliberately left out (and why)

- **Ready-job and shared-source preservation on close.**
  - Whether a Ready job's token should be left alone by a close is not established by the
    source. Every job is forgotten anyway.
  - The same goes for a Ready sibling sharing a Queued sibling's batch source, which any
    batch-wide cancel would also cancel.
  - The Ready job is present in the red test, but its token is not asserted.
- **"Non-Ready job is rejected" control.** `ReviseJobAsync` has **no** state guard at all
  (4984-4998). So a test that a Queued/Running/Placing job is refused would be a fourth red
  test asserting intent the source does not state. It would not be a control. The reachable
  form of the problem, a second Revise while the first is pending, is covered by the
  double-revise red test.
- **Banner/status wording after cancel or annotation failure.** Not asserted, beyond the two
  `⚠` rejections that the source states outright.
