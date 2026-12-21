# WorkspaceInteropTests: `wsRead` strict-mode contract (Node, no dependencies)

**Current status (2026-11-09 UTC).** The latest local run passed 26 of 26 against the actual
`wsRead` text in `interop.js`, which now takes `(path, strict = false)`. Default mode still
resolves `null` on any error. Strict mode, which the load uses for `project.json`, resolves
`null` only for `NotFoundError` and rethrows every other error. Real-browser error names,
transport and permissions remain unverified. `tools/REVIEW-AND-VALIDATION.md` holds the
authoritative dated status.

**Historical status at authoring: written, not executed.** Nothing was run. The predictions
below, including the 21 pass / 5 fail baseline, were read from the pre-fix `wsRead`, whose
`catch { return null; }` ignored a second argument.

## Run

From the repository root, with Node 18 or newer (needs `node:test`, a global `DOMException` and
`Object.hasOwn`):

```sh
node --test tools/WorkspaceInteropTests/wsread.test.mjs
```

There is no `package.json`, no install step and no network. Imports are `node:test`,
`node:assert/strict` and `node:fs` (used only to read `interop.js`).

## What is under test

These tests run the **actual** `wsRead` text, not a copy:

- `extract-wsread.mjs` reads `interop.js` at run time and slices out the single
  `    async wsRead(...) {` member. The slice ends at its `    },`, which comes right before
  `    async wsList(`.
- It compiles that text **verbatim** as the only member of an object literal. The workspace
  IIFE's `dir` closure variable is passed in as a parameter.
- Extraction fails loudly (`wsRead extraction: …`) on any of these:
  - `wsRead` appears other than exactly once
  - there isn't exactly one `wsList`, or it isn't right after `wsRead`
  - a sibling member sits between them
  - the method is over 40 lines or 2500 chars
  - the braces don't balance
  - the parameters aren't `(path)` or `(path, x)`
  - the nearest `dir` isn't `dir(path, create)` in the same IIFE

  Five mutation tests show that each guard actually fires.
- `fake-workspace.mjs` is an in-memory set of directory, file-handle and file fakes. It records
  every call. Failures can be injected at `dir`, `getFileHandle`, `getFile` or `arrayBuffer`. It
  records and rejects any write-capable call (`createWritable`, `removeEntry`, `create` options
  and so on) and any stray read call.

Every test checks the following:
- the exact call sequence (it stops at the injected failure, with no retries)
- `dir(parent, <falsy>)` is called exactly once
- `getFileHandle` gets no `create` option
- zero writes

## Contract

- `wsRead(path)` and `wsRead(path, false)` keep the legacy behavior: they return bytes, or
  `null` on **any** error.
- `wsRead(path, true)` returns `null` **only** for `NotFoundError` (at `dir`, `getFileHandle` or
  `getFile`). Every other error rejects with the **identical** error object.
- A successful read is a `Uint8Array`. An empty file is a zero-length `Uint8Array`, never `null`.

## Predictions (26 tests; historical red baseline)

| Group | Tests | Current source | After the minimal fix |
|---|---|---|---|
| Extraction guard and 5 mutation guards | 6 | pass | pass |
| Default: success, nested, empty, absent | 4 | pass | pass |
| Default: 5 injected errors → `null` (omitted and `false`) | 5 | pass | pass |
| Strict: success, nested, empty, absent file, absent dir, vanished at `getFile` | 6 | pass | pass |
| **Strict: errors propagate by identity** | 5 | **fail** | pass |

The five red cases are:
- `NotAllowedError` at `dir`
- `NotAllowedError` at `getFileHandle`
- `TypeError` at `getFileHandle`
- `NotReadableError` at `getFile`
- `NotReadableError` at `arrayBuffer`

Each fails with
`strict wsRead resolved null instead of rejecting with <Name> at <stage>`, because the current
`catch { return null; }` ignores the second argument. Expected totals today: 21 pass, 5 fail.

A fix shaped like `async wsRead(path, strict = false)` should turn all five green without
touching any test. Its catch would rethrow when `strict` is set and `e?.name !== "NotFoundError"`.
Checking `instanceof DOMException` as well also passes, because the fakes throw real
`DOMException`s.

## Limitations

- **Nothing here touches a real browser, filesystem or permission.** It does not show that
  Chrome raises these error names at these stages, or that a lapsed permission surfaces as
  `NotAllowedError` rather than as a prompt.
- It does not cover the C# side. `tools/AppWorkflowTests` (`StrictProjectReadBridgeTests.cs`)
  asserts the strict selection against fakes: `WorkspaceService.ReadStrictAsync` sends
  `wsRead(path, true)`, `ReadAsync` keeps the one-argument best-effort call, and the load reads
  `project.json` strictly. Neither suite shows that Blazor marshals the `true` to a JS boolean,
  or a rejected browser promise into a `JSException`.
- The `this`, `window` and closure context is replaced by an object literal with only `dir`
  injected. If the method starts using other closure state (such as `root`), strict tests show
  a `ReferenceError`. In default mode that error is swallowed, but the success controls still
  catch it.
- The layout guards are intentionally brittle. Moving `wsRead` away from `wsList`, re-indenting
  it or renaming `dir` fails the suite. Update the extractor on purpose; don't loosen it to make
  the suite pass.
