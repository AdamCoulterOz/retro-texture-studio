## Executed lifecycle contract update

The original direct-switch tests reproduced data carry-over and an unsaved edit in both routes.
The safe fix refuses direct reopening before any picker/permission call (12 separate open-guard
cases went from 8 failures / 4 passes to 12 passes). The two switch cases and the populated-folder
control now explicitly close A before opening B. Their original data-isolation assertions are
unchanged. The wizard will perform that close on its earlier Back/return-to-start action, so a
fresh subsequent click can retain native browser activation. Historical predictions follow.

# WorkspacePersistenceTests: offline regressions for three workspace-persistence defects

**Status: prepared, not executed.** I have not restored, built or run anything. Every outcome
below is a prediction from reading the working-tree source. The supervisor builds and runs it.

This is a test-only addition to the existing `tools/AppWorkflowTests` harness:
- I did not change any production file, and did not touch any existing `AppWorkflowTests`
  file (csproj, README, fakes, tests).
- `AppWorkflowTests.csproj` already compiles `Fakes/*.cs` and `Tests/*.cs`, so the new files
  are picked up without a csproj edit.
- No `AGENTS.md` or `.agents/skills` exists in this worktree, so no repository-specific
  instructions applied.

## Files added

| File | Role |
|---|---|
| `Tests/WorkspacePersistenceTests.cs` | 7 tests: 4 red, 3 green |
| `Fakes/WorkspaceJsRuntime.cs` | Strict in-memory `IJSRuntime`: per-folder stores and an interop.js-shaped `root`. Also defines `WorkspaceWriteRecord`, `WorkspaceWriteHold` and `UnexpectedWorkspaceJsCallException` |
| `Fakes/WorkspaceHarness.cs` | Real `StudioState` + real `WorkspaceService` wired like `Program.cs`; bounded cleanup and invariants |
| `Fakes/WorkspaceRejectingHttpHandler.cs` | Counts and refuses every HTTP send |
| `Fakes/WorkspaceFixtures.cs` | Tiny `project.json` seeds (1 group, 1 item, 1 tile key) and the `WorkspaceProjectFacts` meaning reader |
| `Fakes/WorkspaceBounds.cs` | 3 s bounds and the two documented clock windows |
| `WorkspacePersistenceTests.README.md` | This file |

All type names are prefixed `Workspace*` so they cannot collide with the existing
`ScriptedJsRuntime`, `ForbiddenHttpHandler`, `StudioHarness`, `TinyFixtures` or `HarnessBounds`,
and nothing here depends on those files.

## Source facts the tests rest on

`StudioState.cs` was being edited by the production worker while I read it. Between my two
reads the workspace section moved by about 20 lines, because `ResetSessionState` gained a
cancel-jobs loop. The line numbers below are from my **second** read. The method names are
the stable reference.

| Where | Fact |
|---|---|
| `StudioState.Notify` (1350-1354) | Raises `OnChange`, then **always** calls `ScheduleAutoSave()`. |
| `ScheduleAutoSave` (5308-5328) | `if (!workspace.IsOpen) return;` comes **before** `_autoSaveCts?.Cancel()`, so a closed workspace never cancels a pending debounce. When open, it replaces `_autoSaveCts` **and** `_autoSaveTask` with a `Task.Run` of `Delay(1500)` → `SaveProjectToWorkspaceAsync`. |
| `FlushAsync` (5334-5351) | Cancels `_autoSaveCts`, awaits **only the current** `_autoSaveTask`, then saves if open. Earlier tasks are not tracked. |
| `SaveProjectToWorkspaceAsync` (5353-5371) | Checks only `WritesBlocked`. There is **no `IsOpen` check**. |
| `CloseWorkspaceAsync` (5136-5143) | `FlushAsync` → `workspace.Close()` → `ResetSessionState()` (`Project = new Project()`, 5166) → `SetStatus` (→ `Notify`, which is a no-op for saving because the workspace is now closed). |
| `OpenWorkspaceAsync` (5109-5119), `OpenRecentWorkspaceAsync` (5176-5185) | No flush and no reset before or after switching. Both go straight to probe + `LoadFromWorkspaceAsync`. |
| `LoadFromWorkspaceCoreAsync` (5221-5300) | `Project`, `ActiveGroup` and `Jobs` are replaced **only inside** `if (projectJson is not null)` (5225-5242). |
| `LoadFromWorkspaceAsync` (5206-5219) | Its `finally` calls `Notify()`, so every open leaves a debounce pending. |
| `WorkspaceService.Close` (92-96) | Sets `Name = null` and `WritesBlocked = false`. It makes **no interop call**. |
| `WorkspaceService.PickAsync` / `OpenRecentAsync` (26-30, 47-51) | Set `Name` to whatever JS returns, **including null**. |
| interop.js 304, 314-321 | One `root`. `dir()` reads it synchronously at call time and throws `"no workspace"` when it is null. |
| interop.js 324-334, 387-404, 447-474 | Only `pickWorkspace`, `wsOpenRecent` and `restoreWorkspace` assign `root`, and only on success. |
| interop.js 300-311, 385-392 | Awaiting anything before `requestPermission` / the picker spends the click's user activation. |
| interop.js (whole workspace IIFE) | No close call exists. `root` is cleared only by `wsForgetRecent` for the same entry (433). |
| `Home.razor:1307` | The update/reload path awaits `State.FlushAsync()`. |

## Fake interaction inventory (`WorkspaceJsRuntime`)

**Identifiers that are answered.** Each must have exactly the result type and argument shape
that `WorkspaceService` uses:

| Identifier | Result | Behaviour (mirrors interop.js) |
|---|---|---|
| `studioInterop.pickWorkspace` | `string` | Dequeues a scripted answer. A name moves `root` there; `null` is a user cancel and leaves `root` where it was. With no scripted answer it is **refused and recorded**. |
| `studioInterop.wsRecents` | `RecentProject[]` | Returns the remembered list and caches its ids (379-380). |
| `studioInterop.wsOpenRecent` | `string` | For a cached id, moves `root` (permission modelled as granted). Otherwise returns `null`. |
| `studioInterop.wsProbeWrite` | `bool` | `false` without a root. Otherwise writes `.studio-write-probe` = `[1]` into root and returns `true`. |
| `studioInterop.wsWrite` | `IJSVoidResult` | Captures `root` **at call time** and throws `JSException("no workspace")` without one. It is logged as a `WorkspaceWriteRecord` (sequence, folder, path, private byte copy, how many same-file writes were still outstanding at start). It is held if a `HoldNextWrite` is armed for the path. |
| `studioInterop.wsRead` | `byte[]` | A copy of the file, or `null` (no root or no file). |
| `studioInterop.wsList` | `string[]` | Direct children of the directory, or `[]`. |

**Key files** (`gemini-api-key.txt`, `openai-api-key.txt`, `chatgpt-plan.json`, taken from
`StudioState`'s public constants):
- They are never stored.
- A read returns `null` (fake empty) and is recorded in `KeyFileReads`.
- A write is **refused**.
- No credential, dummy or real, is ever set or needed.

**Everything else** throws `UnexpectedWorkspaceJsCallException` and is recorded in
`UnexpectedCalls`. That covers any other identifier, result type or argument shape, plus the
defensive `InvokeConstructorAsync`/`GetValueAsync`/`SetValueAsync`. Unknown calls never get a
default return value. A production `catch` can swallow the throw, but not the record, and
`DisposeAsync` fails the test if anything was recorded.

**Commit model.** A pass-through write is visible immediately. A held write becomes visible
when it is **released**, which models `writable.close()` publishing the file. The model is used
only to *report* what the store holds. No assertion relies on which of two overlapping writes
a browser would keep.

**Calls each test makes (predicted):**
- Opening: `pickWorkspace` (or `wsRecents` + `wsOpenRecent`), `wsProbeWrite`,
  `wsRead project.json`, `wsList source`, `wsRead` ×3 key files (fake empty),
  `wsList redraws`.
- Saving: `wsWrite project.json`.
- Nothing else. The fake-model control deliberately triggers 2 refusals on its **own**
  runtime, not the harness's.

**HTTP.** Every test asserts 0 sends and `DisposeAsync` re-checks. No path under test reaches
a provider client.

## Tests and exact predictions (7 tests: 4 red, 3 green)

Failure text is `Assert.True(false, message)` → the message, then `Expected: True` /
`Actual: False` (xUnit 2.9.3 wording to the best of my knowledge; whitespace may differ). Each
red test collects **every** facet that fails into one message, so a partial fix shows exactly
which facets remain.

### Fake-model control
**`Control_WorkspaceFake_MirrorsInteropRootModel_AndRefusesUnknownCalls`: GREEN.** Uses the real
`WorkspaceService` on its own fake:
- After `Close()`, `IsOpen` is false but `RootName` is still `ws-a`, and a later `WriteAsync`
  lands in `ws-a`.
- A key-file read returns `null` and is recorded.
- `HasStoredHandleAsync` (unscripted) and a second `PickAsync` (no scripted answer) both throw
  `UnexpectedWorkspaceJsCallException` and are recorded (2).

### Defect 1: a debounce armed during the close-flush outlives the close

Shared steps:
1. Open `ws-a` (seeded with group `ws-a-group`, item `ws-a-item`, tile `ws-a-tile-1`).
2. Settle with `FlushAsync`.
3. `HoldNextWrite("project.json")`, then start `CloseWorkspaceAsync`.
4. Wait for the held flush write (signal).
5. *(red test only)* call `Notify()`.
6. Release, and await the close (3 s).
7. Watch for any later `project.json` write until 3 s after the Notify point (> 1.5 s
   debounce).

Preconditions that pass in both tests:
- The flush wrote to `ws-a`, and its bytes contain the group, item and tile.
- After the close the workspace is closed, `Project.Groups` is empty, and A's file equals the
  flush bytes **byte-for-byte**.
- The JS root is still `ws-a`.
- 0 HTTP sends and 0 unexpected JS calls.

- **`Control_CloseWorkspaceAsync_CleanClose_LeavesFinalFlushInPlace`: GREEN.** No later write
  in the full 3 s window, and A's file is still byte-identical to the final flush. (This
  passing path waits about 3 s.)
- **`CloseWorkspaceAsync_NotifyDuringFinalFlush_PendingAutosaveDoesNotOverwriteClosedWorkspace`: RED**,
  about 1.5 s in. Predicted message:
  ```
  A debounced save outlived CloseWorkspaceAsync:
   - a project.json write (#3) started ~1500 ms after the Notify, i.e. after CloseWorkspaceAsync had returned, into 'ws-a': <N> bytes; groups []; items []; jobs []
   - 'ws-a/project.json' no longer holds the final flush. Expected <M> bytes; groups [ws-a-group]; items [ws-a-item]; jobs []; found <N> bytes; groups []; items []; jobs []
  ```
  Write #1 is the settle and #2 is the held flush. The milliseconds and byte counts are not
  fixed in advance.

### Defect 2: `FlushAsync` does not wait for an earlier auto-save that is already mid-write

1. Open and settle `ws-a`.
2. `HoldNextWrite`, then `Notify()` (T1).
3. Wait for T1's held write. This is the only debounce wait, about 1.5 s, bounded at 3 s.
4. Add the item `ws-a-newest-edit` and call `Notify()`. T2 now replaces `_autoSaveTask`.
5. Start `FlushAsync`.
6. Give it up to 3 s to either return or start another write while T1 is still held.
7. Release T1, then await everything.

**`FlushAsync_WhileEarlierAutosaveIsMidWrite_AwaitsItAndNewestSnapshotIsLast`: RED.**
Predicted message:
```
FlushAsync did not serialise behind the earlier auto-save. (For information only, under the fake's commit-on-completion model, which is not a browser claim: 'ws-a/project.json' ends as <..>; groups [ws-a-group]; items [ws-a-item]; jobs [].)
 - FlushAsync returned while auto-save T1's write (#2) was still in flight. It awaited only the newest _autoSaveTask (T2), never T1.
 - write #3 to 'ws-a/project.json' started while 1 earlier write(s) to the same file were still in flight (overlapping writers).
```
- The "last-started write carries the newest edit" facet **passes** today, because the flush
  serialises the newest snapshot. It guards a fix against dropping that snapshot.
- The final-store check runs only when no writes overlapped, so it never depends on
  browser last-close semantics.
- What is proved: overlapping writers, and an earlier task that was never awaited. What a real
  browser leaves on disk when two `createWritable` streams to one file close out of order is
  **not** asserted. The info line shows only the fake's model, in which the stale T1 snapshot
  wins.
- A fixed run waits the full 3 s quiet window.

### Defect 3: switching A → empty B without a close

Setup:
1. Open and settle `ws-a`.
2. Add a Ready job `ws-a-job` (public `Jobs`) and the item `ws-a-pending-edit`, then call
   `Notify()`. The edit is now pending, not on disk (asserted).
3. Switch to the empty `ws-b`, either through the picker (`OpenWorkspaceAsync`) or through
   recents (`RecentsAsync` → `OpenRecentWorkspaceAsync`).
4. Assert that the name and JS root are now `ws-b`.
5. Record the in-memory state.
6. Settle with the public `FlushAsync`. That is the same save that Close and the update reload
   use, and here it stands in for the debounce. Without it the debounce would land the same
   bytes in B about 1.5 s later.

- **`SwitchingToEmptyFolderWithoutClose_NeitherCarriesAIntoBNorLosesPendingAEdit(route: "picker")`: RED.**
- **`SwitchingToEmptyFolderWithoutClose_NeitherCarriesAIntoBNorLosesPendingAEdit(route: "recent")`: RED.**
  Both are predicted to report all five facets:
  ```
  Switching ws-a -> empty ws-b via <route> without a close:
   - in memory after opening 'ws-b', the project is still A's: groups [ws-a-group], items [ws-a-item, ws-a-pending-edit]
   - ActiveGroup is still A's 'ws-a-group'
   - A's job 'ws-a-job' is still in the jobs rail
   - 'ws-b/project.json' now holds A's content: <..> bytes; groups [ws-a-group]; items [ws-a-item, ws-a-pending-edit]; jobs [ws-a-job]
   - A's pending edit 'ws-a-pending-edit' never reached 'ws-a/project.json': <..> bytes; groups [ws-a-group]; items [ws-a-item]; jobs []
  ```
- **`Control_SwitchingToFolderWithProject_ReplacesInMemoryProjectAndJobs`: GREEN.** When `ws-b`
  has its own `project.json`:
  - The project becomes exactly `[ws-b-group]` / `[ws-b-item]`.
  - `Jobs` is empty and `ActiveGroup` is `ws-b-group`.
  - After settling, B's file mentions nothing of A's.

  This isolates the in-memory carry-over to the "no project.json" branch. A's pending edit
  is lost here too, but that facet is **deliberately not asserted**, so the control stays a
  control.

**Constraint for whoever fixes defect 3.** The test does **not** require a flush before the
picker or the permission prompt, and this README does not propose one: per interop.js 300-311
and 385-392, awaiting anything first spends the user activation. The tests check only the
outcome: no A state in B, and A's pending edit in A by the settle point. They do not prescribe
how. The fake does **not** model user activation, so it cannot catch a fix that breaks it. That
needs a browser check.

## Timing, bounds and cleanup

- Every await is bounded at 3 s (`WorkspaceBounds`).
- There are two clock windows, both documented, and they exist only because the behaviour
  under test is the 1.5 s timer:
  - **Defect 1 observation.** 3 s from the Notify point, which is more than 1.5 s. The red
    path returns on the write signal, at about 1.5 s.
  - **Defect 2 quiet window.** 3 s. The red path returns immediately on the signal.
- Predicted wall time on current source is about 6 s for the suite, and about 11 s once all
  reds are fixed. That is well inside the existing 120 s `TestSessionTimeout`.
- Cleanup (`WorkspaceHarness.ReleaseAndSettleAsync`, then `DisposeAsync`):
  1. Open every write gate and disarm unclaimed holds.
  2. Wait for 0 outstanding fake writes.
  3. Await tracked tasks.
  4. Call the public `FlushAsync`, which cancels and awaits the newest debounce. It writes
     nothing when closed, and writes once, in memory, when open.
  5. Wait for writes again.

  Each step is bounded. Leaks, HTTP sends, unexpected JS calls and outstanding writes are
  raised by `DisposeAsync`, never from a test's own flow.

## Limitations

- **Orphaned auto-save tasks are not directly observable.** T1 in defect 2 is a private
  `Task.Run` that `_autoSaveTask` no longer references. Cleanup settles it by releasing its
  write and waiting for the fake's outstanding count to reach 0. After that, the task's only
  remaining work is to return. There is no reflection, so it is not awaited directly.
- **Scheduler.** Production runs on single-threaded browser WASM. Here `Task.Run` and the
  continuations use the thread pool. The defects are ordering and ownership, not timing:
  - a debounce that is not cancelled on close
  - a single `_autoSaveTask` slot
  - Project/Jobs replaced only when `project.json` exists

  The reds are reached the same way on either scheduler. StudioState is not thread-safe, but
  the tests mutate it only while the background save is parked or not yet due.
- **Fidelity of the fake.**
  - Permissions are always granted.
  - IndexedDB, `storedHandle` and the recents list updates on pick are not modelled.
  - `wsWriteFiles`/`wsWriteTiles` and `restoreWorkspace` are refused, because nothing here
    calls them.
  - If a fix introduces a **new** interop call (for example a JS-side close), the fake refuses
    it and the harness fails with "unscripted JS call". Extend the fake deliberately rather
    than adding a default.
- **net10 linked build vs net11 production.** These are the same caveats as the existing
  README:
  - `IJSRuntime`'s exact net10 member set, and the `InvokeVoidAsync` →
    `InvokeAsync<IJSVoidResult>` routing, are assumed from public API knowledge, not verified.
    I did not read SDK or package directories.
  - If `StudioState.cs` (being edited concurrently) stops compiling on net10, every test in
    the assembly fails to build. Report that, don't patch production.
- **Untested observation.** A cancelled picker or a failed `OpenRecentAsync` sets
  `WorkspaceService.Name = null` (WorkspaceService.cs:28, 49):
  - C# then treats A as closed, but there was no reset and no flush, and JS root still points
    at A.
  - An already-armed debounce would still write to A. A subsequent `FlushAsync` cancels that
    debounce and writes nothing.

  This is not covered by a test here, because I don't know the intended behaviour.
- **The existing `README.md` is not updated.** It still says "8 tests, 3 failed, 5 passed". With
  this suite and the other worker's current `ResetSessionState` change, both the total and the
  red/green split differ.

## Intended commands (supervisor; run from `tools/AppWorkflowTests`, offline)

```sh
dotnet restore AppWorkflowTests.csproj
dotnet build   AppWorkflowTests.csproj -c Release --no-restore
dotnet test    AppWorkflowTests.csproj -c Release --no-build --filter "FullyQualifiedName~WorkspacePersistenceTests"
```

Expect 7 tests from this class: 4 failed (named above) and 3 passed.
