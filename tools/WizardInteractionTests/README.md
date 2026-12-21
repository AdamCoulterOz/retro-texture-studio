# WizardInteractionTests: offline bUnit regressions for WorkspaceWizard's return-to-Choose

**Current status (2026-11-09 UTC).** The latest local run passed 17 of 17 cases against the
actual linked `WorkspaceWizard.razor`, across `WorkspaceWizardReturnToChooseTests.cs` and
`WorkspaceWizardLoadFailureTests.cs` (visible failed-load recovery). This is bUnit only. Browser
user activation, the native picker and File System Access remain unverified.
`tools/REVIEW-AND-VALIDATION.md` holds the authoritative dated status.

**Historical status at authoring: prepared, not executed.** I had not restored, built or run
anything. Every outcome below is a red-baseline prediction from reading the working-tree source
at the time, kept as evidence of what each test was built to catch. The supervisor builds and
runs it.

## Scope and rules followed

- Test-only. Everything is new under `tools/WizardInteractionTests/`.
- No production file and no existing file was edited. That includes every
  `tools/AppWorkflowTests` file: four of its fakes are compiled here **by link**.
- No `AGENTS.md`, `CLAUDE.md` or `.agents/` exists in this worktree, so no repo-specific
  instructions applied. I read `tools/AppWorkflowTests/README.md` and
  `WorkspacePersistenceTests.README.md` for the conventions this follows.
- I did not read any SDK, NuGet cache or anything outside the worktree.

## What it is

One net10.0 xUnit + bUnit project on `Microsoft.NET.Sdk.Razor`. It compiles the following,
**unchanged and by link** (no copies, no extracted methods, no copied markup):

- **Razor (source generator):**
  - `src/TextureStudio.App/Pages/WorkspaceWizard.razor`
  - exactly the six icons it renders: `IconDismiss`, `IconOpenFolder`, `IconFolderOpen`,
    `IconFolderAdd`, `IconErrorCircle`, `IconCheckmarkCircle`
- **C#:**
  - every `src/TextureStudio.Core/**/*.cs` (excluding `obj/` and `bin/`)
  - the same six App services `AppWorkflowTests` links: `StudioState`, `GenerationJob`,
    `ImageCodec`, `WorkspaceService`, `ContentSearchService`, `RecentProject`
  - four `tools/AppWorkflowTests/Fakes` files: `WorkspaceJsRuntime.cs`,
    `WorkspaceFixtures.cs`, `WorkspaceBounds.cs`, `WorkspaceRejectingHttpHandler.cs`

It also has its **own** minimal `_Imports.razor` with these namespaces only:
- Blazor: `Components.Forms`, `Components.Web`, `JSInterop`
- App: `App.Services`
- Core: `Core.Games`, `Core.Model`

The production `_Imports.razor` is not linked, so there is no FluentUI, WebAssembly.Http or Layout.

**Framework and packages.**
- Framework: `<FrameworkReference Include="Microsoft.AspNetCore.App" />`.
- Packages, exactly: `Microsoft.NET.Test.Sdk 17.14.1`, `xunit 2.9.3`,
  `xunit.runner.visualstudio 3.1.4`, `bunit 1.40.0`. Nothing else.
- No net11, WASM or Fluent package.

**Isolation** (as in `AppWorkflowTests`):
- `Directory.Build.props/.targets` stubs.
- `NuGet.Config` clears sources, fallbacks and audit sources.
- `global.json` pins SDK `10.0.100` with `latestFeature`.
- `EnableDefaultItems=false`. Default Razor items are off too, so every input is listed.
- 1 GiB `System.GC.HeapHardLimit`.
- Serial execution: `xunit.runner.json`, an assembly `CollectionBehavior`, and runsettings with
  `MaxCpuCount 1`, `DisableParallelization`, a 120 s `TestSessionTimeout` and
  `TreatNoTestsAsError`.

**How the Razor link is configured.**
- `RootNamespace=TextureStudio.App`.
- Each linked component is a `RazorComponent` item with both `Link` and `TargetPath` set to
  `Pages/<Name>.razor`.
- The generator then sees the components under `Pages/`, so:
  - they get their production namespace `TextureStudio.App.Pages`
  - the root `_Imports.razor` applies to them

## Files

| File | Role |
|---|---|
| `WizardInteractionTests.csproj` | SDK Razor, linked C#/Razor inputs, FrameworkReference, 4 packages, heap cap |
| `_Imports.razor` | Own minimal imports |
| `global.json`, `NuGet.Config`, `Directory.Build.props`, `Directory.Build.targets` | Isolation |
| `WizardInteractionTests.runsettings`, `xunit.runner.json`, `AssemblyAttributes.cs` | Serial, bounded run |
| `Fakes/WizardJsRuntime.cs` | The one `IJSRuntime`. Answers `hostOs` and InputFile init, delegates the 7 workspace identifiers to the linked `WorkspaceJsRuntime`, can park `pickWorkspace`, and records + refuses everything else |
| `Fakes/WizardHarness.cs` | Real `StudioState` wired like `Program.cs`, a bUnit `TestContext`, a DOM click helper, a dispatcher barrier, bounded cleanup and invariants |
| `Fakes/WizardFixtures.cs` | Zero-item seed for A, a pending *group* edit, a running job |
| `Fakes/WizardDom.cs` | Read-only DOM probes (class selectors from the .razor) |
| `Tests/WorkspaceWizardReturnToChooseTests.cs` | 6 test methods (2 theories), so 8 cases |
| `README.md` | This file |

### Why not `WorkspaceHarness.cs`

`WorkspaceHarness` constructs its own `WorkspaceJsRuntime` and passes it straight to
`WorkspaceService`. That leaves no seam to park a `pickWorkspace` call, and the duplicate-open
test needs one. The inner runtime's picks complete synchronously, so without a seam an entire
open finishes inside one click dispatch. `WizardHarness` follows the same wiring, invariants and
cleanup order, and adds the wrapper and the bUnit context.

## Source facts the tests rest on

`WorkspaceWizard.razor` (working tree):

| Lines | Fact |
|---|---|
| 30-31 | Header × "back to the start" is `@onclick="() => _step = Step.Choose"`. It calls nothing. |
| 55-64 | Choose shows `.wizard-resume` with "Continue" whenever `State.Workspace.IsOpen`. |
| 98, 102 | Picker `.wizard-recents-pick` → `PickExistingAsync`. "Start new project" is `button.wizard-choice` → Folder. |
| 566-579 | `OnInitializedAsync`: `RecentsAsync`, then `JS.InvokeAsync<string?>("studioInterop.hostOs")`. With a workspace open and no archive it starts on Data if `Items.Count > 0`, else on Game. |
| 650-656 | `Back()` is a pure switch. Folder → Choose without closing. |
| 661-665, 670-682 | `PickExistingAsync` → `State.OpenWorkspaceAsync()` → `AfterOpenAsync`, which goes to Data if there are items, else Game. There is no in-flight flag and nothing is disabled. |
| 583-593 | `OpenRecentAsync` → `State.OpenRecentWorkspaceAsync(id)`. |
| 466-469 | The Data step renders `<InputFile>` while `Archive is null`. |

`StudioState.cs` (working tree, being edited by another worker; method names are the stable
reference):

| Where | Fact |
|---|---|
| `CloseWorkspaceAsync` (~5212) | A concurrent second call joins the first task. |
| `CloseWorkspaceCoreAsync` (~5225-5261) | `CancelActiveWork()` (Queued/Running: `CancelRequested`, `Cts.Cancel()`) → settle pending save → final write under the gate → `workspace.Close()` → `ResetSessionState()` (`Project = new Project()`, `Jobs.Clear()`). |
| `OpenWorkspaceAsync` / `OpenRecentWorkspaceAsync` (~5182, ~5303) | No flush or reset before the pick. A cancelled pick sets `WorkspaceService.Name = null` (`WorkspaceService.cs:28, 49`). |
| `LoadFromWorkspaceCoreAsync` (~5348) | `Project` / `ActiveGroup` / `Jobs` are replaced only when `project.json` exists. |
| `ScheduleAutoSave` / `FlushAsync` (~5435, ~5461) | 1.5 s debounce. Flush cancels it, awaits it, then writes if open. |

## Contract under test (supervisor-chosen future UI contract)

1. **Return to Choose closes first.** Header × and Back-from-Folder must await
   `CloseWorkspaceAsync` before Choose renders. That means:
   - the final flush of A, carrying A's last edit
   - active jobs cancelled before the flush starts, while still listed
2. **The next open starts from the click.** Once A is closed, the next picker/recent click's
   first interop call is the browser call itself, with no flush before it.
3. **No double opens.** While a close or open is in flight, open/navigate controls are disabled,
   and a repeated click does not start a second open.
4. **A dismissed picker leaves a clean Choose.** It must allow a retry.
5. **Back inside setup does not close.** Back Data → Source → Game → Folder never closes; only
   the final boundary does.

## Tests and predictions (8 cases: 6 RED, 2 GREEN on current source)

Red tests collect every failing facet into one `Assert.True(findings.Count == 0, report)`, so a
partial fix shows exactly what remains. The failure text is the report, then `Expected: True`
/ `Actual: False` (xUnit 2.9.3 wording to the best of my knowledge). Byte counts are not fixed
in advance.

1. **`Control_WizardRuntime_AnswersOnlyScriptedCalls_AndParksPicks`: GREEN.** Runs on its own
   wrapper and inner instances:
   - `hostOs` is answered.
   - InputFile init in its exact shape is accepted. A wrong shape and an unknown identifier
     are refused and recorded (2).
   - A held pick reaches nothing until the test acts. Cancel → null, root unchanged.
   - An unheld pick is answered by the inner fake.
2. **`ReturnToChoose_ClosesWorkspaceAndAwaitsFinalFlush_BeforeRenderingChoose(control: "header-x")`: RED.**
3. **`...(control: "back-from-folder")`: RED.** It first passes its own non-boundary check:
   Back Game → Folder leaves A open, writes nothing and leaves the job untouched.

   Both cases are predicted to report:
   ```
   Return to Choose via <control>:
    - clicking <control> wrote no project.json (no CloseWorkspaceAsync final flush); Choose rendered: True, workspace still open: True
    - the running job 'ws-a-running-job' was never cancelled
    - workspace 'ws-a' is still open on Choose
    - Choose offers 'Continue' for 'ws-a' (the workspace was never closed)
    - A's final edit 'ws-a-pending-edit' is not in 'ws-a/project.json': <N> bytes; groups [ws-a-group]; items []; jobs []
    - the session was not reset: groups [ws-a-group, ws-a-pending-edit], 1 job(s)
   ```
   With a fixed wizard, these facets are also checked:
   - Choose is not rendered while the flush is held, and every open/navigate control is
     disabled then. This is checked after a dispatcher barrier.
   - The held flush goes to `ws-a` and carries the edit.
   - The job's token callback saw "flush not yet started" and "still listed".
4. **`AfterReturnToChoose_OpeningEmptyB_StartsClean_AndAKeepsItsFinalEdit(route: "picker")`: RED.**
5. **`...(route: "recent")`: RED.**

   Both routes are predicted to report:
   ```
   × back to Choose, then ws-a -> empty ws-b via <route>:
    - in memory after opening 'ws-b' the project is still A's: groups [ws-a-group, ws-a-pending-edit]
    - ActiveGroup is still A's 'ws-a-group'
    - A's job 'ws-a-job' is still in the jobs rail
    - 'ws-b/project.json' now holds A's content: <N> bytes; groups [ws-a-group, ws-a-pending-edit]; items []; jobs [ws-a-job]
    - A's final edit 'ws-a-pending-edit' never reached 'ws-a/project.json': <N> bytes; groups [ws-a-group]; items []; jobs []
   ```
   Two facets pass today and guard the fix:
   - The click's first interop call is `pickWorkspace` / `wsOpenRecent`.
   - The heading is "Choose the game", because A has no items.
6. **`AfterReturnToChoose_CancelledPicker_StaysOnCleanChoose_AndRetryOpens`: RED.** Predicted:
   ```
   × back to Choose, dismiss the picker, retry:
    - after the dismissal no workspace is open but StudioState still holds A's session: groups [ws-a-group, ws-a-pending-edit]
    - A's final edit 'ws-a-pending-edit' is not in 'ws-a/project.json' and no workspace is open to save it: <N> bytes; groups [ws-a-group]; items []; jobs []
   ```
   These facets pass today and guard against a fix that leaves a busy flag set after a cancel:
   - stays on Choose
   - picker and Start new enabled
   - not reported open
   - no Continue
   - the retry is the 2nd pick, opens `ws-b` and leaves Choose
7. **`OpenInFlight_DisablesForkControls_AndRepeatedClickDoesNotOpenTwice`: RED.** Predicted:
   ```
   Picker clicked while an open is in flight:
    - while the first pick was in flight these controls were still enabled: <button class="cta2-btn wizard-recents-pick"> 'Open a folder', <button class="wizard-choice"> 'Start new project Pick an empty folder, …'
    - 2 pickWorkspace calls started while the first was still in flight
   ```
   - The second click is dispatched **only if** the picker is still enabled. I do not rely on
     whether bUnit 1.40 suppresses clicks on disabled buttons.
   - The first pick is released with `ws-a` and must land on Game with A open. That passes
     today, checked before the duplicate is resolved as a dismissed dialog.
8. **`Control_BackFromDataToFolder_NeverClosesTheWorkspace`: GREEN.**
   - Uses the linked `ProjectFolderA()`, which has an item, so it opens on Data and renders
     `InputFile`.
   - Back ×3 goes to "Where is your copy?", then "Choose the game", then "Choose a folder".
   - At each step: still open on `ws-a`, no project.json write, item kept, no Choose, no
     OnFinished.
   - The Folder step shows `<code>ws-a</code>`.

**OnFinished.** Every test asserts it was raised 0 times.

**Expected calls.**
- Opening: as in `WorkspacePersistenceTests`.
- Each render adds `wsRecents` and `studioInterop.hostOs`.
- Test 8 may add one `Blazor._internal.InputFile.init`.
- Nothing else. 0 HTTP sends everywhere.

## Fakes: what is answered, what is refused

**`WizardJsRuntime`** is the only `IJSRuntime`, shared by the wizard, `InputFile`,
`WorkspaceService`, `ImageCodec` and `ContentSearchService`:
- **Answers itself:**
  - `studioInterop.hostOs` (`string`, no args) → `"MacOs"`
  - `Blazor._internal.InputFile.init` (void; exactly one `ElementReference` + one
    `DotNetObjectReference<T>`, either order) → recorded
- **Delegates unchanged** to the linked `WorkspaceJsRuntime`, which keeps its own strict
  shape checks, refusal record, key-file handling and write holds: `pickWorkspace`,
  `wsRecents`, `wsOpenRecent`, `wsProbeWrite`, `wsWrite`, `wsRead`, `wsList`.
- **`pickWorkspace` holds.** It can be parked by a `WizardPickHold`. `Release` passes the call
  to the inner fake, where the test must have queued an answer. `Cancel` answers null without
  touching the inner fake (the dialog was dismissed).
- **Everything else:** any other identifier, result type or shape, plus the defensive
  `InvokeConstructorAsync`/`GetValueAsync`/`SetValueAsync`, is recorded and refused with
  `UnexpectedWizardJsCallException`. No defaults.

**HTTP.** The linked `WorkspaceRejectingHttpHandler` counts and refuses every send.

**Invariants.** `WizardHarness.DisposeAsync` fails the test on any of:
- an HTTP send
- a wrapper or inner unexpected call
- an outstanding fake write
- a tracked task that did not settle within 3 s

## Timing, bounds, cleanup

- **Waits.** Every wait is a TCS or task bounded by `WorkspaceBounds` (3 s). There are no
  sleeps and no clock windows. No test waits on the 1.5 s debounce: pending edits are made
  without `Notify`, and loads are settled with the public `FlushAsync`.
- **Seeing intermediate renders.** "While held" snapshots come after
  `cut.InvokeAsync(() => { })`, a barrier on bUnit's serial renderer dispatcher. bUnit's
  blocking `WaitForState` is deliberately not used, so xUnit's single-thread sync context is
  never blocked.
- **Wall time.** About 1 s for the suite on current source, all on signals. A fixed run is also
  signal-driven.
- **Cleanup**, in `ReleaseAndSettleAsync` and then `DisposeAsync`, each step bounded:
  1. Dismiss parked picks and open the write gates.
  2. Wait for writes.
  3. Await tracked clicks and opens.
  4. Public `FlushAsync`.
  5. Open the gates again and wait for writes.
  6. Dispose the bUnit context.
  7. Check the invariants.

## Build risks (please read before running)

1. **`StudioState.cs` did not compile when I read it.**
   - `CloseWorkspaceCoreAsync` calls `SettlePendingAutoSaveAsync()` (~5235) and
     `WriteProjectWhileGatedAsync(epoch)` (~5244). A grep of `src/` finds no definition of
     either.
   - This is the other worker's in-progress fix. Until it lands, this project **and**
     `AppWorkflowTests` fail with CS0103.
   - Do not patch production for it.
2. **Offline restore of bunit 1.40.0.** Its full transitive closure must already be in the
   global packages folder for net10.0, at the versions bunit pins: `bunit.core`, `bunit.web`,
   AngleSharp(.Css/.Diffing) and the Microsoft.Extensions / AspNetCore.Components package
   dependencies. If the sibling cache was restored for a different TFM, restore fails with
   NU1101/NU1102. Report it; don't add a source.
3. **Razor link resolution.** This relies on the Razor SDK assigning the items' `TargetPath`
   from `TargetPath`/`Link`.
   - If it doesn't, the symptoms are: components in an unexpected namespace (CS0246 for
     `WorkspaceWizard` in the test files), the root `_Imports.razor` not applying (`@onclick`
     not bound, `StudioState`/`IJSRuntime`/`GameStore` unresolved), or icons unresolved.
   - There is no copy-based fallback by design. The missing capability would be "SDK Razor
     cannot place an out-of-cone linked component under a project-relative folder".
4. **bUnit 1.40 API names, from public knowledge, not verified.** The tests use:
   - `Bunit.TestContext`
   - `RenderComponent<T>(builder)` with `Add(p => p.OnFinished, Action)`
   - `IElement.ClickAsync(MouseEventArgs)`
   - `IRenderedFragment.InvokeAsync(Action)`
   - `Find`/`FindAll`
   - `TestContext.Services` as an `IServiceCollection`

   Overriding `IJSRuntime` by registering after bUnit's own is the documented pattern.
   Obsolete warnings, if any, don't fail the build.
5. **Implicit usings under `Sdk.Razor`.** I believe they are the base SDK set. If the SDK adds
   Components namespaces globally, an ambiguity in Core is possible but unlikely: production
   compiles `StudioState` with those namespaces imported.
6. **InputFile init.** The identifier `Blazor._internal.InputFile.init` and its two-argument
   shape come from public ASP.NET Core knowledge. If net10 differs, the wrapper refuses it, and
   only test 8 fails, with "unscripted JS call(s) at the wizard runtime: …". Fix it by scripting
   the exact call, not by loosening the fake. The core tests use zero-item seeds precisely so
   that they never render Data.
7. **Same net10-vs-net11 caveats as `AppWorkflowTests`.**
   - `IJSRuntime`'s member set and the `InvokeVoidAsync` → `InvokeAsync<IJSVoidResult>` routing
     are mirrored from its fakes, which do build.
   - Razor language version is the net10 SDK's.

## Limits (not provable here)

- **User activation needs browser QA.** bUnit dispatches events without browser activation.
  The "first interop call of the click is the browser call" facet only proves that nothing was
  *awaited through interop* first. It does not prove that Chrome still treats
  `showDirectoryPicker` / `requestPermission` as user-activated. A fix should be checked in
  Chrome:
  - × back to the start, then the picker opens with no "must be handling a user gesture"
    error
  - same for a lapsed-permission recent
- **Disabled buttons.** A browser never dispatches a click to a disabled `<button>`. The tests
  assert the `disabled` attribute and only click enabled controls.
- **Scheduler.** bUnit's renderer dispatcher plus the thread pool is not single-threaded WASM.
  The defects are ordering and ownership problems (no close call at all, no in-flight state),
  so they show the same way on either.
- **Not covered:**
  - recents duplicate-open gating (only the picker is gated)
  - the Data step's import/search controls
  - the Folder step's own "Choose folder" button
  - `OnFinished` after a real import
  - the host's (`Home.razor`) re-open of the wizard on close
- **The fake's root model** is `WorkspaceJsRuntime`'s: permission is always granted, and there
  is no JS-side close. If a fix adds a new interop call (for example a JS close), the harness
  fails with "unscripted". Extend `WizardJsRuntime` deliberately.

## Intended commands (supervisor; run from `tools/WizardInteractionTests`, offline)

```sh
dotnet restore WizardInteractionTests.csproj
dotnet build   WizardInteractionTests.csproj -c Release --no-restore
dotnet test    WizardInteractionTests.csproj -c Release --no-build
```

Expect 8 test cases: 6 failed (tests 2-7 above) and 2 passed (tests 1 and 8). Do not pass
`--collect`.
