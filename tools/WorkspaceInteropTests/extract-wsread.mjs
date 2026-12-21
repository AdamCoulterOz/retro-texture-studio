// Pulls the ACTUAL wsRead method out of interop.js at test time and compiles it alone,
// with `dir` injected. Nothing here copies or re-implements the method body.
//
// Bounds: the method must be the single `    async wsRead(...) {` member, closed by `    },`
// and followed (after optional blank/comment lines) by `    async wsList(`. Anything else
// (a sibling member in between, a second definition, a body over the line/char caps,
// a changed dir(path, create) signature) throws so the layout change is seen, not
// silently tested against the wrong code.

import { readFileSync } from "node:fs";

export const INTEROP_URL = new URL(
  "../../src/TextureStudio.App/wwwroot/js/interop.js",
  import.meta.url,
);

export const MAX_LINES = 40;
export const MAX_CHARS = 2500;

function fail(msg) {
  throw new Error(
    `wsRead extraction: ${msg}. interop.js layout changed; update ` +
      "tools/WorkspaceInteropTests/extract-wsread.mjs deliberately.",
  );
}

const lineOf = (src, index) => src.slice(0, index).split("\n").length;

export function readInteropSource() {
  return readFileSync(INTEROP_URL, "utf8");
}

export function extractWsRead(source) {
  if (typeof source !== "string" || source.length === 0) fail("no source text");
  const src = source.replace(/\r\n/g, "\n");

  const tokenCount = (src.match(/\bwsRead\b/g) ?? []).length;
  if (tokenCount !== 1) fail(`expected the identifier wsRead exactly once, found ${tokenCount}`);

  const starts = [...src.matchAll(/^ {4}async wsRead\(([^)\n]*)\) \{$/gm)];
  if (starts.length !== 1) fail(`expected one '    async wsRead(...) {' line, found ${starts.length}`);
  const ends = [...src.matchAll(/^ {4}async wsList\(/gm)];
  if (ends.length !== 1) fail(`expected one '    async wsList(' line, found ${ends.length}`);

  const start = starts[0].index;
  const end = ends[0].index;
  if (end <= start) fail("wsList is not after wsRead");

  const params = starts[0][1].split(",").map((p) => p.trim());
  if (params[0] !== "path" || params.length > 2) {
    fail(`unexpected wsRead parameters '(${starts[0][1]})'`);
  }

  // The `dir` being injected must be the workspace block's dir(path, create), in the same IIFE.
  const before = src.slice(0, start);
  const dirDefs = [...before.matchAll(/^ {2}async function dir\(([^)\n]*)\) \{$/gm)];
  if (dirDefs.length === 0) fail("no '  async function dir(...)' before wsRead");
  const nearestDir = dirDefs.at(-1);
  if (nearestDir[1].replace(/\s/g, "") !== "path,create") {
    fail(`nearest dir signature is '(${nearestDir[1]})', expected '(path, create)'`);
  }
  if (/^\}\)\(\);$/m.test(before.slice(nearestDir.index))) {
    fail("an IIFE closes between dir(path, create) and wsRead");
  }

  const lines = src.slice(start, end).split("\n");
  while (lines.length && (/^\s*$/.test(lines.at(-1)) || /^\s*\/\//.test(lines.at(-1)))) lines.pop();

  if (lines.at(-1) !== "    },") fail(`wsRead does not end with '    },' right before wsList`);
  if (lines.length > MAX_LINES) fail(`wsRead spans ${lines.length} lines (cap ${MAX_LINES})`);
  for (let i = 1; i < lines.length - 1; i++) {
    if (lines[i].trim() !== "" && !/^ {6,}/.test(lines[i])) {
      fail(`line ${lineOf(src, start) + i} is indented like a sibling member: '${lines[i].trim()}'`);
    }
  }

  const method = lines.join("\n").slice(0, -1); // drop the member-separating comma
  if (method.length > MAX_CHARS) fail(`wsRead is ${method.length} chars (cap ${MAX_CHARS})`);
  const opens = (method.match(/\{/g) ?? []).length;
  const closes = (method.match(/\}/g) ?? []).length;
  if (opens !== closes) fail(`unbalanced braces in wsRead (${opens} '{' vs ${closes} '}')`);

  return {
    method,
    params,
    startLine: lineOf(src, start),
    endLine: lineOf(src, start) + lines.length - 1,
  };
}

// Compiles the extracted text verbatim as the only member of an object literal. `dir` is a
// parameter of the wrapper, standing in for the IIFE's closure variable. Sloppy mode, like the
// classic <script> interop.js is loaded as.
export function compileWsRead(extracted) {
  const factory = new Function(
    "dir",
    `return ({\n${extracted.method}\n});\n//# sourceURL=interop.js:wsRead`,
  );
  return (dir) => {
    const obj = factory(dir);
    const keys = Object.keys(obj);
    if (keys.length !== 1 || keys[0] !== "wsRead" || typeof obj.wsRead !== "function") {
      fail(`compiled object has members [${keys.join(", ")}], expected exactly [wsRead]`);
    }
    return obj;
  };
}
