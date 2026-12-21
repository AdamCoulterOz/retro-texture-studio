# Review and validation handoff: local Texture Studio patch

This covers the uncommitted working-tree changes on top of `380c7be`. The patch is large but
falls into four groups. Every automated result below comes from offline, net10, linked-source
harnesses. None of it is a production net11, WASM, browser or real-asset validation.

## Current status (2026-11-09 UTC)

Core (`tools/CoreLinkedTests`): 1601 passed, with the 2 real-game integration tests excluded
by name. `AppWorkflowTests` (actual linked App services): 88 passed. `WizardInteractionTests`
(actual `WorkspaceWizard.razor` under bUnit): 17 passed. `WorkspaceInteropTests` (actual
`wsRead` source under Node): 26 passed. `ProviderContractCheck`: 81 PASS.
`PackArchiveContractCheck` (synthetic pack): 9 PASS. `JoinLayoutContractCheck`: 19 PASS,
6 FAIL, 50 INFO, and all 142 hand-derived intermediates agree; the FAIL rows stay unresolved.
The two formerly pending fixes, visible failed-load recovery in the wizard and the
style-reference session epoch, are now tested green in those runs. The final-save failure suite
also passes: a rejected save keeps unsaved edits in the open workspace, repeated close attempts
do not discard them, and restored write access allows a retry to save and close. The 88 and 17
totals are from the latest full re-runs, after the safe-close change. No real-browser, net11/WASM,
full-app, native-picker, File System Access or live-provider test has been run, and no hosted
CI run has happened.

## Reading older results

Many READMEs and test doc comments in `tools/` and `tests/` were written in the red phase.
They say "prepared, not executed", "RED on current source" or "predicted", or they quote earlier
totals. That text records what each test was built to catch before the fix. It is history, not
current status. Some READMEs also carry intermediate checkpoints that later runs superseded.
Where any file disagrees with the dated paragraph above, the paragraph wins. Line numbers in
those notes are pinned to whatever was read at the time and have drifted.

## Change groups

### 1. Image correctness (Core)

- `src/TextureStudio.Core/Imaging/RgbaImage.cs`: the constructor rejects negative or
  unrepresentable sizes. `Paste` clips on all four sides. `Crop` and `ScaleNearest` validate
  bounds without 32-bit wraparound. `Resample` weights RGB by alpha, so a keyed matte's colour
  no longer bleeds into visible edges, and alpha bytes stay as they were.
- `Imaging/SpriteFootprint.cs`: the rotated `ApplyPlacement` path uses the same alpha weighting.
- `Generation/ModelOutputSizes.cs`: the gpt-image-2 pixel-floor nudge grows whichever axis
  keeps closest to the sheet's shape.
- `Generation/ApiErrorClassifier.cs` (new), plus `OpenAiImageClient.cs` and
  `GeminiImageClient.cs`: the clients now attach `StatusCode` with the message text unchanged.
  Retries are decided by status first, so a 400 mentioning "500x500" or a 403 saying
  "UNAVAILABLE" is no longer re-sent.
- Tests: `tests/TextureStudio.Core.Tests/RgbaImage*Tests.cs`, `SpriteRotationAlphaTests.cs`,
  `ModelOutputAspectFloorTests.cs`, `CoreReviewBoundaryTests.cs` and
  `ApiErrorClassifierTests.cs`, all run through `tools/CoreLinkedTests`. Also
  `tools/ProviderContractCheck` and `tools/PackArchiveContractCheck`.

### 2. Revision lifecycle and composite persistence

- `src/TextureStudio.App/Services/StudioState.cs` (`ReviseJobAsync`): the job is claimed
  before the first await, and each revision gets its own cancellation source. The raw provider
  reply goes to a best-effort `rev` audit file, the composite gets its own `revised` archive,
  and `SheetFile` points at the composite (or is null if that write failed). The commit happens
  with no await in between, so an interop fault leaves the original sheet intact.
  `GenerationJob.cs` documents the composite as the job's sheet.
- Tests (`tools/AppWorkflowTests/Tests/`): `RevisionPersistenceTests.cs`,
  `RevisionLifecycleEdgeTests.cs`, `ReviseClaimTests.cs`, `ReviseCancellationTests.cs` and
  `CloseWorkspaceJobTests.cs`.

### 3. Workspace close/open/save protection

- `StudioState.cs`: there is a session epoch (`_sessionEpoch`, `SessionEnded`) and
  close/open-in-flight guards. Opening is refused while a workspace is open or a close is
  pending. Close cancels queued and running work, settles the debounce, then performs one gated
  final write. `_projectSafeToSave` blocks any `project.json` write until the load has actually
  read it, so a corrupt or unreadable project is never overwritten with a blank one.
- `Services/WorkspaceService.cs` (`ReadStrictAsync`) and `wwwroot/js/interop.js`
  (`wsRead(path, strict)`): a strict read returns null only for `NotFoundError` and rethrows
  every other error. Optional reads stay best-effort.
- `Pages/WorkspaceWizard.razor`: returning to the start awaits the close. A `Busy` flag
  disables fork controls while a close or open is in flight.
- Tests: `WorkspacePersistenceTests.cs`, `WorkspaceOpenGuardTests.cs`,
  `CloseBoundaryWorkTests.cs`, `ProjectLoadFailureTests.cs` and
  `StrictProjectReadBridgeTests.cs` in AppWorkflowTests. Also
  `tools/WizardInteractionTests/Tests/WorkspaceWizardReturnToChooseTests.cs` and
  `tools/WorkspaceInteropTests/wsread.test.mjs`. Formerly pending, now verified green against
  the in-memory fakes: the style-reference epoch (`LateReferenceWorkTests.cs`,
  `StyleReferenceEpochTests.cs`) and visible failed-load recovery
  (`ProjectLoadRecoveryStateTests.cs`, `WorkspaceWizardLoadFailureTests.cs`).

### 4. Test harnesses (`tools/*`, all new)

Each harness compiles the real source files by link into an isolated net10 project. NuGet
sources are cleared, the SDK is pinned, and execution is serial with a heap cap. The fakes
refuse and record any unscripted JS call or HTTP send. Before committing, check that
`tools/*/bin` and `obj` are not staged.

**What they prove:** the ordering, ownership and persistence logic of the linked Core and App
service code, plus `WorkspaceWizard.razor` under bUnit, against strict in-memory fakes. They
also confirm that the real `wsRead` text honours its strict contract under Node.

**What they do not prove:**
- net11 or WASM compilation and runtime, or the single-threaded browser scheduler
- Blazor marshalling
- the real `interop.js` PNG codec, annotation and compose paths
- File System Access permissions, handles or user activation
- the `Home.razor` shell
- real game data
- provider behaviour or billing

## Known open items

- The join layout diagnostic's FAIL rows (C1, C1-MIRROR, C2, C2-MIXH) remain intentionally
  unresolved. No alternate layout implementation is merged. The owner decisions are listed in
  `tools/JoinLayoutContractCheck/README.md`.
- Native folder-picker user activation and real File System Access behaviour are unverified.
- No live provider call has been made. CI has not been dispatched.
- A permanently read-only workspace cannot be closed. See "Save-error recovery limit" below.
- Home's Update button can reload over a failed save. See "Update/reload save-failure risk"
  below.

## Suggested review order

1. Read `ApiErrorClassifier.cs` and the two client throw sites. They are small and
   self-contained.
2. Review the `RgbaImage.cs` and `SpriteFootprint.cs` diffs alongside their test-file contracts.
3. Review `ReviseJobAsync` from the claim through to the commit.
4. Review the `StudioState` close/open/load path and the strict-read bridge
   (`interop.js` → `WorkspaceService` → load).
5. Review `WorkspaceWizard.razor`.
6. Skim the harness READMEs for scope limits, not for status.

## Manual release checklist

**Setup.** Use a separate Chromium profile so that no real workspace appears in Recents. Work
only in disposable folders such as `scratch/ws-a` and `scratch/ws-b`. Copy each folder before
every destructive step. Create small synthetic PNGs: solid colours, plus one with a
semi-transparent edge over a magenta field. Use no real game art and no real projects. Never
place a `*-api-key.txt` or `chatgpt-plan.json` file in these folders.

- [ ] **Corrupt project preserved.** Truncate a copied `project.json`, open the folder, and
  wait more than 2 s. Then close and confirm the file is byte-identical to the backup. Repeat
  with the file unreadable, for example with its permissions removed. Expect a visible error,
  not new-project setup. (Visible recovery is verified under bUnit only, not in a browser, so
  record what you see.)
- [ ] **Same-session controls.** With a valid project, make an edit, close, and reopen. The edit
  must persist. Add a synthetic style reference within the same session; it must be written
  and listed after reopening. A new empty folder must still start a project.
- [ ] **Close and reopen while work is pending.** Make an edit and close immediately. The edit
  must reach `project.json`. Add a style reference and close while it is saving. Nothing may
  appear in the next session or in another folder. (The style-reference epoch fix is verified
  against in-memory fakes only, not in a browser.)
- [ ] **A-to-B switching.** Open A with content, return to the start, and open an empty B. B
  must show no A groups, jobs or references, and A's last edit must be on disk. Try both the
  picker and Recents.
- [ ] **Wizard.** Cancel the picker: you stay on a clean Choose screen and a retry works.
  Double-click "Open a folder": only one picker appears. Controls must be disabled while a
  close or open is running. Back from Data → Game → Folder must not close the workspace. After
  × or return-to-start, the next picker click must open with no user-gesture error.
- [ ] **Revision lifecycle without a provider.** With no key configured, Revise must refuse
  with a ⚠ message and send nothing. Comparing the composite against the provider reply needs
  the opt-in test below.
- [ ] **Partially transparent resampling.** This needs game data. If no approved synthetic
  fixture exists, mark it as not manually verified and rely on the Core tests. Otherwise, apply
  a non-integer scale and a rotation to a keyed sprite, and check the edges for magenta or dark
  fringing in Adjust & Apply and in the pack output.

## Live-provider smoke test: not performed, opt-in only

This test needs the owner's deliberate decision to spend paid requests with their own
credentials, on a disposable workspace. It is not part of the checklist above. If approved,
run one revision on a small sheet. Confirm that `generations/` holds a `rev` raw reply and a
separate `revised` composite, and that reopening the job tab shows the composite rather than
the reply. Then cancel a second revision during its arming countdown and confirm it makes no
request.

## Save-error recovery limit

Close now refuses to close a normal workspace whose final `project.json` save did not land, so
unsaved changes are not discarded. The cost is that a workspace whose folder stays read-only
cannot be closed at all:

- It applies even when nothing was edited. There is no dirty-state comparison, so Close cannot
  tell an unedited session from an edited one.
- It applies to a new, empty folder that fails the write probe in the wizard's Folder step. The
  workspace stays open and the wizard cannot move on to another folder.
- There is no in-app permission-recovery or deliberate-discard control. The only way out is for
  write access to return, after which Close re-probes, saves and closes. Reloading the page
  leaves the folder but loses any unsaved changes.
- A close after a failed project load is the intended exception. It still closes, writes
  nothing and leaves the unreadable `project.json` byte-for-byte unchanged.

The read-only warnings in `WorkspaceWizard.razor`, the `Home.razor` status-bar tooltip and the
decode-persist warning in `StudioState.cs` no longer tell the user to close and reopen. They say
write access must return before changes can be saved or safe Close can complete.

The save-failure service behavior is covered by the in-memory fakes in
`ProjectCloseWriteFailureTests.cs`. The wizard bUnit tests cover the surrounding open/close
flow, not the refused-close UI. Neither proves real File System Access permission recovery.

## Update/reload save-failure risk (pre-existing, unfixed)

Public `Save`/`FlushAsync` still do not return a success result. `Home.razor`'s
`ApplyUpdateAsync` awaits `State.FlushAsync()` and then calls `Updates.ApplyAsync()` regardless
of the outcome. If that save fails, the page reloads into the new version and drops the unsaved
changes that a refused Close would have kept. This patch does not change that path, and no test
covers it.
