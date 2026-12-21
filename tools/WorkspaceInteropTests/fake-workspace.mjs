// In-memory stand-ins for the File System Access handles wsRead touches. No real filesystem,
// no browser. Every call is recorded in order. Write-capable calls are recorded in `writes`
// and rejected. Read-side calls wsRead has no business making are recorded in `unexpected`.

export const domError = (name, message) => new DOMException(`fake: ${message}`, name);
export const notFound = (what) => domError("NotFoundError", `${what} not found`);

// files: { "dir/sub/name.ext": Uint8Array }. Parent directories of each file exist.
// fail:  { dir | getFileHandle | getFile | arrayBuffer: <error instance to reject with> }
export function makeWorkspace({ files = {}, fail = {} } = {}) {
  const calls = [];
  const writes = [];
  const unexpected = [];

  const dirs = new Set([""]);
  for (const key of Object.keys(files)) {
    const parts = key.split("/");
    parts.pop();
    for (let i = 1; i <= parts.length; i++) dirs.add(parts.slice(0, i).join("/"));
  }

  const forbidden = (what) => async (...args) => {
    writes.push({ what, args });
    throw new Error(`fake: write-capable call ${what} is not allowed in wsRead`);
  };
  const stray = (what) => async (...args) => {
    unexpected.push({ what, args });
    throw new Error(`fake: wsRead should not call ${what}`);
  };

  function fileHandle(dirPath, name, bytes) {
    return {
      kind: "file",
      name,
      async getFile() {
        calls.push({ stage: "getFile", dirPath, name });
        if (fail.getFile) throw fail.getFile;
        return {
          name,
          size: bytes.byteLength,
          async arrayBuffer() {
            calls.push({ stage: "arrayBuffer", dirPath, name });
            if (fail.arrayBuffer) throw fail.arrayBuffer;
            return bytes.slice().buffer; // fresh, exact-length buffer
          },
          text: stray("File.text"),
          stream: stray("File.stream"),
        };
      },
      createWritable: forbidden("createWritable"),
      createSyncAccessHandle: forbidden("createSyncAccessHandle"),
      remove: forbidden("remove"),
      move: forbidden("move"),
    };
  }

  function dirHandle(dirPath) {
    return {
      kind: "directory",
      name: dirPath.split("/").pop(),
      async getFileHandle(name, options) {
        calls.push({ stage: "getFileHandle", dirPath, name, options, argCount: arguments.length });
        if (options && options.create) writes.push({ what: "getFileHandle(create)", args: [name, options] });
        if (fail.getFileHandle) throw fail.getFileHandle;
        const key = dirPath ? `${dirPath}/${name}` : name;
        if (!Object.hasOwn(files, key)) throw notFound(key);
        return fileHandle(dirPath, name, files[key]);
      },
      getDirectoryHandle: stray("getDirectoryHandle"),
      entries: stray("entries"),
      removeEntry: forbidden("removeEntry"),
    };
  }

  async function dir(path, create) {
    calls.push({ stage: "dir", path, create, argCount: arguments.length });
    if (create) writes.push({ what: "dir(create)", args: [path, create] });
    if (fail.dir) throw fail.dir;
    if (!dirs.has(path)) throw notFound(path);
    return dirHandle(path);
  }

  return { dir, calls, writes, unexpected };
}
