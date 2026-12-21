# Update/reload save safety: next-step review

**Design note only. Not implemented or tested.** The current local patch has 88 passing App-service tests and 17 passing wizard tests. Those verify the safe-close changes, not the Update/reload path below.

## Observed behavior

`src/TextureStudio.App/Pages/Home.razor` calls `State.FlushAsync()` and then `Updates.ApplyAsync()` regardless of whether saving succeeded. `src/TextureStudio.App/Services/StudioState.cs` now distinguishes saved, intentionally skipped and unsuccessful writes internally, but the public flush still returns only a `Task`. `src/TextureStudio.App/wwwroot/js/interop.js` requests service-worker takeover and reloads later when the new controller arrives. These are separate risks: a failed save can be followed by a reload, and new edits can arrive after a successful flush but before takeover.

## Proposed direction

Add a reload-specific flush operation that returns an explicit outcome while preserving existing public callers. Distinguish a saved snapshot, a stable closed/no-workspace state, disabled saving after a failed load, an unsuccessful write, and a busy or changed session. Do not expose the private generic "skipped" result as blanket permission to reload.

Only a stable no-workspace state has nothing to save. A failed-load session can still contain in-memory changes, so treating it as reload-safe would be intentional discard. Default to blocking and requiring a deliberate user choice for that case. An open, close or workspace change during the flush must not cause an update to reload a different session.

An explicit Update retry should recheck a stale read-only probe, as safe Close now does. Failed saves should preserve the open workspace, report that Update was not applied, and leave the user able to retry after write access returns. Keep duplicate Update clicks from starting competing flows.

The service-worker handover needs a separate design decision. Merely disabling the Update button is insufficient: editing and active asynchronous work can continue after the flush. Either freeze the relevant editing/work operations until takeover, or detect further changes and prevent an unsafe reload. Define what happens when takeover never completes or applying the update throws. Do not claim the initial flush alone solves this window.

## Implementation and test order

1. Define outcome semantics and the explicit-discard boundary before changing Home.
2. Add the reload-specific operation using the existing serialized write gate and session checks. Keep public Save/Flush compatibility.
3. Add fake-service tests for normal save, rejected final write, blocked permission, repeated failure, restored writability, failed project load, stable no workspace, pending open/close and a changed session.
4. Hold an older write while a newer edit is pending. Prove that the older successful write cannot be mistaken for saving the newest snapshot. Check concurrent calls remain serialized.
5. Test Home's busy/failure/retry behavior through an actual component harness before changing its reload decision.
6. Verify service-worker takeover, delayed reload, late edits, active jobs, exceptions and a takeover that never arrives in a real disposable browser session.

The existing safe-close tradeoff remains separate: permanently read-only normal workspaces currently cannot close, even when unedited, because there is no dirty-state comparison or deliberate-discard UI. Resolving that is a product decision, not a reason to silently discard during Update.
