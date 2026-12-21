// wsRead(path, strict=false) contract, against the ACTUAL method text in interop.js.
// Default mode: legacy best-effort, every failure -> null.
// Strict mode: null ONLY for NotFoundError; any other error propagates as the same instance,
// so C# can tell "no project.json" from "project.json I could not read".

import test from "node:test";
import assert from "node:assert/strict";
import { readInteropSource, extractWsRead, compileWsRead, MAX_LINES } from "./extract-wsread.mjs";
import { makeWorkspace, domError, notFound } from "./fake-workspace.mjs";

const SOURCE = readInteropSource();
const EXTRACTED = extractWsRead(SOURCE); // throws at load if the layout moved
const bind = compileWsRead(EXTRACTED);

const PROJECT = new TextEncoder().encode('{"game":"blake-stone","items":[]}');
const NESTED = Uint8Array.from([0x89, 0x50, 0x4e, 0x47, 0x00, 0xff]);
const EMPTY = new Uint8Array(0);

const SUCCESS_STAGES = ["dir", "getFileHandle", "getFile", "arrayBuffer"];
const stagesTo = (at) => SUCCESS_STAGES.slice(0, SUCCESS_STAGES.indexOf(at) + 1);

// `mode` is spread so the default form really is a one-argument call.
const read = (ws, path, ...mode) => bind(ws.dir).wsRead(path, ...mode);

async function settle(promise) {
  try {
    return { ok: true, value: await promise };
  } catch (error) {
    return { ok: false, error };
  }
}

const show = (v) =>
  v === null ? "null" : v instanceof Uint8Array ? `Uint8Array(${v.length})` : String(v);

function assertReadOnlyTrace(ws, { dirPath, name, stages }) {
  assert.deepEqual(ws.calls.map((c) => c.stage), stages, "handle call sequence");
  const dirCalls = ws.calls.filter((c) => c.stage === "dir");
  assert.equal(dirCalls.length, 1, "dir() called once");
  assert.equal(dirCalls[0].path, dirPath, "dir() path");
  assert.ok(!dirCalls[0].create, `dir() must not be asked to create (got ${dirCalls[0].create})`);
  for (const c of ws.calls.filter((c) => c.stage === "getFileHandle")) {
    assert.equal(c.dirPath, dirPath, "getFileHandle on the resolved directory");
    assert.equal(c.name, name, "getFileHandle name");
    assert.ok(
      c.options === undefined || (typeof c.options === "object" && c.options !== null && !c.options.create),
      `getFileHandle must not pass create (got ${JSON.stringify(c.options)})`,
    );
  }
  assert.deepEqual(ws.writes, [], "no write-capable calls");
  assert.deepEqual(ws.unexpected, [], "no stray handle calls");
}

function assertBytes(result, expected) {
  assert.ok(result !== null, "expected bytes, got null");
  assert.equal(Object.getPrototypeOf(result), Uint8Array.prototype, `expected Uint8Array, got ${show(result)}`);
  assert.deepEqual([...result], [...expected]);
}

// Non-NotFound failures, one per handle stage plus an unexpected TypeError.
const FAILURES = [
  { at: "dir", make: () => domError("NotAllowedError", "workspace permission lapsed") },
  { at: "getFileHandle", make: () => domError("NotAllowedError", "permission revoked for project.json") },
  { at: "getFileHandle", make: () => new TypeError("fake: name is not a valid file name") },
  { at: "getFile", make: () => domError("NotReadableError", "project.json is locked") },
  { at: "arrayBuffer", make: () => domError("NotReadableError", "project.json changed while reading") },
];
const label = (f, e) => `${e.name} at ${f.at}`;

// ---- Extraction guards --------------------------------------------------------------------

test("extraction: one bounded wsRead in the workspace IIFE, compiled alone with injected dir", () => {
  assert.equal(EXTRACTED.params[0], "path");
  assert.ok(EXTRACTED.endLine - EXTRACTED.startLine + 1 <= MAX_LINES);
  assert.match(EXTRACTED.method, /^ {4}async wsRead\(/);
  assert.match(EXTRACTED.method, /\n {4}\}$/);
  assert.doesNotMatch(EXTRACTED.method, /wsList/);
  assert.match(EXTRACTED.method, /\bdir\(/, "wsRead resolves its directory through dir()");
  assert.deepEqual(Object.keys(bind(async () => {})), ["wsRead"]);
});

const MUTATIONS = [
  ["wsList renamed", (s) => s.replace("    async wsList(", "    async wsListing(")],
  ["sibling member inserted before wsList",
    (s) => s.replace("\n    async wsList(", "\n    async wsExtra() {\n      return 1;\n    },\n\n    async wsList(")],
  ["second wsRead defined", (s) => s.replace("    async wsList(", "    async wsRead2() {},\n    wsRead: null,\n    async wsList(")],
  ["body over the line cap",
    (s) => s.replace(/(^ {4}async wsRead\([^)\n]*\) \{\n)/m, `$1${"      // pad\n".repeat(MAX_LINES)}`)],
  ["dir signature changed", (s) => s.replace("async function dir(path, create)", "async function dir(path, create, mode)")],
];

for (const [name, mutate] of MUTATIONS) {
  test(`extraction fails loudly: ${name}`, () => {
    const mutated = mutate(SOURCE);
    assert.notEqual(mutated, SOURCE, "mutation did not apply; fix the guard test");
    assert.throws(() => extractWsRead(mutated), /^Error: wsRead extraction: /);
  });
}

// ---- Default mode (legacy best-effort): controls that must keep passing ------------------

test("default: existing file -> Uint8Array of its bytes, read-only", async () => {
  const ws = makeWorkspace({ files: { "project.json": PROJECT } });
  assertBytes(await read(ws, "project.json"), PROJECT);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: SUCCESS_STAGES });
});

test("default: nested path resolves the parent through dir(parent, no-create)", async () => {
  const ws = makeWorkspace({ files: { "jobs/j1/sheet.png": NESTED } });
  assertBytes(await read(ws, "jobs/j1/sheet.png", false), NESTED);
  assertReadOnlyTrace(ws, { dirPath: "jobs/j1", name: "sheet.png", stages: SUCCESS_STAGES });
});

test("default: empty file -> zero-length Uint8Array, not null", async () => {
  const ws = makeWorkspace({ files: { "project.json": EMPTY } });
  const result = await read(ws, "project.json");
  assertBytes(result, EMPTY);
  assert.equal(result.length, 0);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: SUCCESS_STAGES });
});

test("default: absent file -> null", async () => {
  const ws = makeWorkspace();
  assert.equal(await read(ws, "project.json"), null);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: ["dir", "getFileHandle"] });
});

for (const f of FAILURES) {
  const sample = f.make();
  test(`default: ${label(f, sample)} -> null (omitted and explicit false)`, async () => {
    for (const mode of [[], [false]]) {
      const ws = makeWorkspace({ files: { "project.json": PROJECT }, fail: { [f.at]: f.make() } });
      const r = await settle(read(ws, "project.json", ...mode));
      assert.ok(r.ok, `default wsRead rejected with ${r.error?.name}: ${r.error?.message}`);
      assert.equal(r.value, null);
      assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: stagesTo(f.at) });
    }
  });
}

// ---- Strict mode: successes and NotFoundError -> null ------------------------------------

test("strict: existing file -> Uint8Array of its bytes, read-only", async () => {
  const ws = makeWorkspace({ files: { "project.json": PROJECT } });
  assertBytes(await read(ws, "project.json", true), PROJECT);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: SUCCESS_STAGES });
});

test("strict: nested path -> bytes", async () => {
  const ws = makeWorkspace({ files: { "jobs/j1/sheet.png": NESTED } });
  assertBytes(await read(ws, "jobs/j1/sheet.png", true), NESTED);
  assertReadOnlyTrace(ws, { dirPath: "jobs/j1", name: "sheet.png", stages: SUCCESS_STAGES });
});

test("strict: empty file -> zero-length Uint8Array, not null", async () => {
  const ws = makeWorkspace({ files: { "project.json": EMPTY } });
  const result = await read(ws, "project.json", true);
  assertBytes(result, EMPTY);
  assert.equal(result.length, 0);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: SUCCESS_STAGES });
});

test("strict: absent file (NotFoundError at getFileHandle) -> null", async () => {
  const ws = makeWorkspace();
  const r = await settle(read(ws, "project.json", true));
  assert.ok(r.ok, `strict wsRead rejected for a missing file: ${r.error?.name}`);
  assert.equal(r.value, null);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: ["dir", "getFileHandle"] });
});

test("strict: absent parent directory (NotFoundError at dir) -> null", async () => {
  const ws = makeWorkspace();
  const r = await settle(read(ws, "jobs/gone/sheet.png", true));
  assert.ok(r.ok, `strict wsRead rejected for a missing directory: ${r.error?.name}`);
  assert.equal(r.value, null);
  assertReadOnlyTrace(ws, { dirPath: "jobs/gone", name: "sheet.png", stages: ["dir"] });
});

test("strict: file vanished before getFile (NotFoundError) -> null", async () => {
  const ws = makeWorkspace({ files: { "project.json": PROJECT }, fail: { getFile: notFound("project.json") } });
  const r = await settle(read(ws, "project.json", true));
  assert.ok(r.ok, `strict wsRead rejected for a vanished file: ${r.error?.name}`);
  assert.equal(r.value, null);
  assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: stagesTo("getFile") });
});

// ---- Strict mode regressions: RED on current source --------------------------------------

for (const f of FAILURES) {
  const sample = f.make();
  test(`strict: ${label(f, sample)} propagates the same error instance`, async () => {
    const thrown = f.make();
    const ws = makeWorkspace({ files: { "project.json": PROJECT }, fail: { [f.at]: thrown } });
    const r = await settle(read(ws, "project.json", true));
    assert.equal(
      r.ok,
      false,
      `strict wsRead resolved ${show(r.value)} instead of rejecting with ${label(f, thrown)}`,
    );
    assert.strictEqual(r.error, thrown, "rejection must be the identical error object, not a wrapper");
    assertReadOnlyTrace(ws, { dirPath: "", name: "project.json", stages: stagesTo(f.at) });
  });
}
