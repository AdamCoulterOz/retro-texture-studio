// Browser-side helpers: PNG codecs via canvas, clipboard, downloads, paste capture.
// Core stays codec-free; everything crosses the interop boundary as raw RGBA or PNG bytes.

// How often to ask whether a new build has been published. Deliberately short at the moment,
// while the update path is still being exercised by hand: GitHub Pages serves with
// max-age=600, so a deploy can take ten minutes to become visible, and a long poll on top of
// that reads as "the update never arrived". Raise it once that stops being interesting —
// 10 minutes matches the CDN's TTL and is the sensible resting value.
const UPDATE_POLL_MS = 15 * 1000;

window.studioInterop = {
  async decodePng(bytes) {
    const blob = new Blob([bytes], { type: "image/png" });
    const bitmap = await createImageBitmap(blob);
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
    const ctx = canvas.getContext("2d");
    ctx.drawImage(bitmap, 0, 0);
    const data = ctx.getImageData(0, 0, bitmap.width, bitmap.height);
    bitmap.close();
    return { width: data.width, height: data.height, pixels: new Uint8Array(data.data.buffer) };
  },

  async encodePng(width, height, pixels) {
    const canvas = new OffscreenCanvas(width, height);
    const ctx = canvas.getContext("2d");
    const imageData = new ImageData(new Uint8ClampedArray(pixels), width, height);
    ctx.putImageData(imageData, 0, 0);
    const blob = await canvas.convertToBlob({ type: "image/png" });
    return new Uint8Array(await blob.arrayBuffer());
  },

  async copyPngToClipboard(bytes) {
    const blob = new Blob([bytes], { type: "image/png" });
    await navigator.clipboard.write([new ClipboardItem({ "image/png": blob })]);
  },

  downloadFile(name, bytes, mime) {
    const blob = new Blob([bytes], { type: mime || "application/octet-stream" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(url), 5000);
  },

  // Feature detection for the capability gate. Detection only — which of these are
  // required and what to tell the user about them is the app's call (BrowserSupport.cs).
  // Probes are wrapped because merely touching some of these throws in hardened or
  // private-mode contexts rather than reporting absent.
  probeCapabilities() {
    const ok = (probe) => { try { return probe() === true; } catch { return false; } };
    return {
      fileSystemAccess: ok(() => typeof window.showDirectoryPicker === "function"),
      fileSystemWrite: ok(() =>
        typeof FileSystemFileHandle !== "undefined" &&
        typeof FileSystemFileHandle.prototype.createWritable === "function"),
      offscreenCanvas: ok(() =>
        typeof OffscreenCanvas === "function" &&
        typeof OffscreenCanvas.prototype.convertToBlob === "function"),
      imageBitmap: ok(() => typeof createImageBitmap === "function"),
      indexedDb: ok(() => !!window.indexedDB),
      clipboardImage: ok(() =>
        typeof ClipboardItem === "function" &&
        typeof navigator.clipboard?.write === "function"),
    };
  },

  // ---- Service worker / installed-app update flow ----
  //
  // A new build produces a byte-different service-worker.js, which the browser installs
  // alongside the running one and parks in "waiting" until every tab using the old one is
  // gone. Reloading is not enough to escape that, which is why the app has to offer an
  // explicit update rather than silently picking one up.
  async registerServiceWorker(dotnetRef) {
    if (!("serviceWorker" in navigator)) {
      return false;
    }
    try {
      // updateViaCache "none" is load-bearing, not tidiness. The default, "imports", keeps the
      // main script off the HTTP cache but lets imported ones come from it — and the imported
      // script here is service-worker-assets.js, which holds the integrity hash of every asset.
      // Pair a fresh main script with a cached manifest and every changed asset's hash is
      // wrong, so install throws: the exact silent failure this whole flow already fell into
      // once. GitHub Pages' max-age=600 makes that a real window, and polling often widens it.
      const registration = await navigator.serviceWorker.register(
        "service-worker.js", { updateViaCache: "none" });
      this._swRegistration = registration;
      const announce = () => dotnetRef.invokeMethodAsync("OnUpdateAvailable");

      // Watch an incoming worker to the end of its install. "installed" means it is waiting and
      // can be offered. A failed install is otherwise completely silent — it once went
      // unnoticed across two deploys — so it is worth a console error, even though nothing can
      // be done about it at runtime.
      //
      // "redundant" alone does not mean failure: a worker that installed fine and was then
      // superseded by a newer one ends up there too, which happens routinely in development.
      // Only a worker that reached redundant *without* ever being installed actually threw.
      const track = incoming => {
        if (!incoming) return;
        let installed = incoming.state === "installed" || incoming.state === "activated";
        const settle = () => {
          if (incoming.state === "installed" || incoming.state === "activated") {
            installed = true;
          }
          if (incoming.state === "installed" && navigator.serviceWorker.controller) {
            announce(); // no controller means a first-ever install, not an update
          } else if (incoming.state === "redundant" && !installed) {
            console.error(
              "[update] the new service worker failed to install, so no update can be " +
              "offered. Its install caches every asset with an integrity hash, so the " +
              "usual cause is a deployed file that no longer matches " +
              "service-worker-assets.js.");
          }
        };
        settle(); // it may already have settled before we got here
        incoming.addEventListener("statechange", settle);
      };

      // register() kicks off its own update check, so by the time this resolves a new worker
      // may already be installing or waiting — in which case "updatefound" has fired and been
      // missed. Pick up whatever is already in flight before relying on the event.
      track(registration.waiting || registration.installing);
      registration.addEventListener("updatefound", () => track(registration.installing));

      const check = () => registration.update().catch(() => { /* offline is fine */ });
      check(); // don't wait on the browser's own schedule for the first look
      document.addEventListener("visibilitychange", () => { if (!document.hidden) check(); });
      setInterval(check, UPDATE_POLL_MS);
      return true;
    } catch {
      return false; // unsupported, or blocked by the browser's storage settings
    }
  },

  // Hand over to the waiting worker, then reload once it has taken control. Reloading first
  // would just re-run the old version.
  async applyUpdate() {
    const registration = this._swRegistration;
    if (registration && registration.waiting) {
      navigator.serviceWorker.addEventListener(
        "controllerchange", () => location.reload(), { once: true });
      registration.waiting.postMessage({ type: "SKIP_WAITING" });
      return;
    }
    // No waiting worker, so nothing is going to swap the responses out from under us and a
    // plain reload re-serves whatever the HTTP cache already holds — which is how a stale
    // stylesheet survives a reload. Re-fetch the document and its same-origin assets with
    // cache: "reload", which bypasses the cache on the way out and overwrites the entries on
    // the way back in, so the reload that follows reads fresh copies.
    await this._refillHttpCache();
    location.reload();
  },

  async _refillHttpCache() {
    const urls = new Set([location.pathname]);
    for (const el of document.querySelectorAll("link[rel=stylesheet][href], script[src]")) {
      const raw = el.getAttribute("href") || el.getAttribute("src");
      const url = new URL(raw, location.href);
      if (url.origin === location.origin) urls.add(url.pathname + url.search);
    }
    await Promise.all([...urls].map(u =>
      fetch(u, { cache: "reload" }).catch(() => {})));
  },

  // ---- Window controls overlay ----
  //
  // Installed with display_override "window-controls-overlay", the app draws its own title
  // bar and the OS keeps only a small rectangle for the close/minimise/zoom buttons. The
  // usable strip is reported as a rect, not a fixed inset: its height is the OS title bar
  // height, and the buttons sit to its left on macOS and to its right on Windows. Publishing
  // the rect as CSS variables lets the topbar match that height exactly and pad itself clear
  // of the buttons on whichever side they are.
  //
  // The .wco class on <html> is what switches the topbar into overlay mode. It is not
  // implied by the API existing — a browser that supports it still reports visible=false in a
  // normal tab, where the topbar must keep its ordinary flow height.
  initWindowControlsOverlay() {
    const wco = navigator.windowControlsOverlay;
    if (!wco) {
      return false;
    }
    const root = document.documentElement;
    const apply = () => {
      root.classList.toggle("wco", wco.visible);
      if (!wco.visible) {
        return; // leave the variables alone; the .wco rules that read them are off
      }
      // Fallbacks only: the CSS prefers env(titlebar-area-*), which is the same rectangle
      // reported by the engine. Just the two direct measurements — the right inset is a
      // subtraction against the window width, and doing it here against innerWidth mixed
      // coordinate spaces with the rect and came out wrong, so CSS derives that one from env().
      const rect = wco.getTitlebarAreaRect();
      root.style.setProperty("--titlebar-h", `${rect.height}px`);
      root.style.setProperty("--titlebar-l", `${rect.x}px`);
    };
    apply();
    // Fires on resize, on maximise, and when the overlay is toggled off entirely.
    wco.addEventListener("geometrychange", apply);
    return wco.visible;
  },

  registerPasteHandler(dotnetRef) {
    window.addEventListener("paste", async (e) => {
      for (const item of e.clipboardData?.items ?? []) {
        if (item.type.startsWith("image/")) {
          e.preventDefault();
          const buf = new Uint8Array(await item.getAsFile().arrayBuffer());
          await dotnetRef.invokeMethodAsync("OnImagePasted", buf);
          return;
        }
      }
    });
  },
};

// ---- Workspace: a user-picked real directory via the File System Access API. ----
// The directory handle persists in IndexedDB so the workspace survives reloads.
(function () {
  const DB = "texture-studio", STORE = "handles", KEY = "workspace";

  function idb() {
    return new Promise((resolve, reject) => {
      const req = indexedDB.open(DB, 1);
      req.onupgradeneeded = () => req.result.createObjectStore(STORE);
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => reject(req.error);
    });
  }

  async function idbPut(value) {
    const db = await idb();
    return new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, "readwrite");
      tx.objectStore(STORE).put(value, KEY);
      tx.oncomplete = resolve;
      tx.onerror = () => reject(tx.error);
    });
  }

  async function idbGet() {
    const db = await idb();
    return new Promise((resolve, reject) => {
      const req = db.transaction(STORE).objectStore(STORE).get(KEY);
      req.onsuccess = () => resolve(req.result ?? null);
      req.onerror = () => reject(req.error);
    });
  }

  async function idbDelete() {
    const db = await idb();
    return new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, "readwrite");
      tx.objectStore(STORE).delete(KEY);
      tx.oncomplete = resolve;
      tx.onerror = () => reject(tx.error);
    });
  }

  // ---- Recent projects ----
  // A list beside the single current handle rather than instead of it: the silent restore on
  // load still reads KEY and is untouched. Directory handles survive structured clone, so the
  // list holds the real handles and can reopen any of them, not just re-show their names.
  const RECENTS = "recents", SEEDED = "recents-seeded", RECENTS_MAX = 8;

  async function recentsRead() {
    const db = await idb();
    return new Promise((resolve) => {
      const req = db.transaction(STORE).objectStore(STORE).get(RECENTS);
      req.onsuccess = () => resolve(Array.isArray(req.result) ? req.result : []);
      req.onerror = () => resolve([]);
    });
  }

  async function recentsWrite(list) {
    const db = await idb();
    return new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, "readwrite");
      tx.objectStore(STORE).put(list, RECENTS);
      tx.oncomplete = resolve;
      tx.onerror = () => reject(tx.error);
    });
  }

  // Same folder picked twice should move, not duplicate. isSameEntry is the only honest test —
  // two different folders can share a name, and the same folder can be reached by two paths.
  async function recentsRemember(handle) {
    const list = await recentsRead();
    const kept = [];
    for (const entry of list) {
      try {
        if (!(await entry.handle.isSameEntry(handle))) kept.push(entry);
      } catch { /* a handle that cannot be compared is a handle that cannot be reopened */ }
    }
    kept.unshift({ id: `${Date.now()}-${Math.random().toString(36).slice(2, 8)}`,
                   name: handle.name, handle });
    await recentsWrite(kept.slice(0, RECENTS_MAX));
  }

  // Handles held by id, so opening one never has to await storage first — see the note on
  // storedHandle: an await before requestPermission spends the click's user activation.
  const recentHandles = new Map();

  let root = null;

  // The stored handle, held in memory from the moment the page asks whether one exists.
    // requestPermission() needs live user activation, and activation does not survive an await:
    // reading IndexedDB first spent it, so the prompt never appeared and the reconnect silently
    // failed into the folder picker. Cached here, the click reaches requestPermission with its
    // activation intact.

  let storedHandle = null;

  async function dir(path, create) {
    if (!root) throw new Error("no workspace");
    let d = root;
    for (const part of path.split("/").filter(p => p)) {
      d = await d.getDirectoryHandle(part, { create });
    }
    return d;
  }

  Object.assign(window.studioInterop, {
    async pickWorkspace() {
      try {
        root = await window.showDirectoryPicker({ mode: "readwrite" });
        await idbPut(root);
        storedHandle = root;
        await recentsRemember(root);
        return root.name;
      } catch {
        return null; // user cancelled or API unavailable
      }
    },

    async wsHasStored() {
      try { return (await idbGet()) !== null; } catch { return false; }
    },

    // The folder's name, without asking for permission to read it: a handle carries .name
    // whether or not access has been granted, which is what lets the wizard say WHICH project
    // it would reopen before the user commits to reopening it.
    // Forgets the single remembered handle: the one the silent restore reads on load. Lives in
    // here rather than outside, because the in-memory cache it also has to clear is in here.
    // Does not touch root: forgetting which folder to reopen is not closing the open one.
    async wsForget() {
      try {
        await idbDelete();
        storedHandle = null;
      } catch { /* best effort */ }
    },

    // Lists the remembered projects and caches their handles by id for the click that follows.
    // Seeds itself from the single legacy handle the first time, so an existing install arrives
    // with its current project already in the list rather than an empty one.
    async wsRecents() {
      try {
        let list = await recentsRead();
        // Seed from the single legacy handle ONCE, recorded by its own flag rather than inferred
        // from the list being empty. Inferring it meant forgetting the last project put it
        // straight back, which reads as the x not working.
        const db = await idb();
        const seeded = await new Promise((resolve) => {
          const req = db.transaction(STORE).objectStore(STORE).get(SEEDED);
          req.onsuccess = () => resolve(req.result === true);
          req.onerror = () => resolve(false);
        });
        if (!seeded) {
          const legacy = await idbGet();
          if (legacy) await recentsRemember(legacy);
          await new Promise((resolve) => {
            const tx = db.transaction(STORE, "readwrite");
            tx.objectStore(STORE).put(true, SEEDED);
            tx.oncomplete = resolve;
            tx.onerror = resolve;
          });
          list = await recentsRead();
        }
        recentHandles.clear();
        for (const e of list) recentHandles.set(e.id, e.handle);
        return list.map((e) => ({ id: e.id, name: e.name }));
      } catch { return []; }
    },

    // Opens one by id. requestPermission is the FIRST await after the click, because the handle
    // came from the cache — that ordering is the whole reason reconnecting works at all.
    async wsOpenRecent(id) {
      try {
        const handle = recentHandles.get(id);
        if (!handle) return null;
        const hadActivation = navigator.userActivation?.isActive;
        const perm = await handle.requestPermission({ mode: "readwrite" });
        if (perm !== "granted") {
          console.warn(`[workspace] "${handle.name}" not granted:`,
            { permission: perm, hadUserActivation: hadActivation });
          return null;
        }
        root = handle;
        storedHandle = handle;
        await idbPut(handle);
        await recentsRemember(handle);
        return handle.name;
      } catch { return null; }
    },

    // Forgets a project completely: out of the list, out of memory, and out of the single-handle
    // slot the silent load-time restore reads. Missing that last part would have left a
    // forgotten project quietly reopening itself on the next page load.
    //
    // It cannot revoke the browser's permission — FileSystemHandle has no revokePermission and
    // navigator.permissions.revoke does not exist — but dropping the handle is equivalent from
    // here: the app has no other way to reach that folder, so getting back to it means the
    // picker, and picking is itself a fresh grant. Whether Chrome then re-prompts is Chrome's
    // call, since the site-level grant lives in its settings rather than in ours.
    async wsForgetRecent(id) {
      try {
        const handle = recentHandles.get(id);
        const list = await recentsRead();
        await recentsWrite(list.filter((e) => e.id !== id));
        recentHandles.delete(id);
        if (!handle) return;
        // Same folder as the remembered one? Then the remembered one goes too.
        const stored = storedHandle ?? await idbGet();
        if (stored) {
          let same = false;
          try { same = await stored.isSameEntry(handle); } catch { same = false; }
          if (same) await window.studioInterop.wsForget();
        }
        // And if it is somehow the open one, stop holding it.
        if (root) {
          let sameRoot = false;
          try { sameRoot = await root.isSameEntry(handle); } catch { sameRoot = false; }
          if (sameRoot) root = null;
        }
      } catch { /* the list is a convenience; a failed tidy-up is not worth failing the click */ }
    },

    async wsStoredName() {
      try {
        storedHandle = await idbGet();
        return storedHandle?.name ?? null;
      } catch { return null; }
    },

    // interactive=false: only silent restore (already-granted permission).
    // interactive=true: may show the browser's permission prompt (needs a user gesture).
    async restoreWorkspace(interactive) {
      try {
        // No await before the permission call when the handle is already in hand: that await is
        // what used to consume the click's activation.
        const handle = storedHandle ?? await idbGet();
        if (!handle) return null;
        // Interactive asks outright. requestPermission resolves "granted" without a prompt when
        // permission is already held, so there is nothing to gain from querying first, and
        // querying costs the activation the request needs.
        const before = navigator.userActivation?.isActive;
        const perm = interactive
          ? await handle.requestPermission({ mode: "readwrite" })
          : await handle.queryPermission({ mode: "readwrite" });
        if (perm !== "granted") {
          // Says which of the two failures this was, because they need different answers: a
          // refusal is the user's call, while "no activation" is this code spending the click
          // before it asked, and would be ours to fix.
          console.warn(`[workspace] reconnect to "${handle.name}" not granted:`,
            { permission: perm, interactive, hadUserActivation: before });
          return null;
        }
        root = handle;
        storedHandle = handle;
        return handle.name;
      } catch {
        return null;
      }
    },

    async wsWrite(path, bytes) {
      const parts = path.split("/");
      const name = parts.pop();
      const d = await dir(parts.join("/"), true);
      const file = await d.getFileHandle(name, { create: true });
      const writable = await file.createWritable();
      await writable.write(bytes);
      await writable.close();
    },

    // Bulk writes. One interop call per FILE was the import's undoing: each write is a
    // getFileHandle + createWritable + close, ~100ms of safe-write ceremony, and a Stardew
    // import has ~15,000 of them — measured at four hours. One call per BATCH with the
    // directory handle resolved once and a few writers running in parallel turns that into
    // minutes. Blazor delivers nested byte[] as Uint8Array, so bytes cross intact.
    async wsWriteFiles(dirPath, files) {
      const d = await dir(dirPath, true);
      let next = 0;
      const worker = async () => {
        while (next < files.length) {
          const f = files[next++];
          const handle = await d.getFileHandle(f.name, { create: true });
          const writable = await handle.createWritable();
          await writable.write(f.bytes);
          await writable.close();
        }
      };
      await Promise.all(Array.from({ length: Math.min(16, files.length) }, worker));
    },

    // Encode AND write in one hop: raw tiles in, PNGs on disk, nothing marshalled back.
    // The per-tile encode used to be its own interop round trip before the write's own.
    async wsWriteTiles(dirPath, tiles) {
      const d = await dir(dirPath, true);
      let next = 0;
      const worker = async () => {
        while (next < tiles.length) {
          const t = tiles[next++];
          const canvas = new OffscreenCanvas(t.width, t.height);
          canvas.getContext("2d").putImageData(
            new ImageData(new Uint8ClampedArray(t.rgba), t.width, t.height), 0, 0);
          const blob = await canvas.convertToBlob({ type: "image/png" });
          const handle = await d.getFileHandle(t.name, { create: true });
          const writable = await handle.createWritable();
          await writable.write(blob);
          await writable.close();
        }
      };
      await Promise.all(Array.from({ length: Math.min(16, tiles.length) }, worker));
    },

    async wsRead(path, strict = false) {
      try {
        const parts = path.split("/");
        const name = parts.pop();
        const d = await dir(parts.join("/"), false);
        const file = await (await d.getFileHandle(name)).getFile();
        return new Uint8Array(await file.arrayBuffer());
      } catch (e) {
        if (strict && e?.name !== "NotFoundError") throw e;
        return null;
      }
    },

    async wsList(path) {
      try {
        const d = await dir(path, false);
        const names = [];
        for await (const [name, handle] of d.entries()) {
          if (handle.kind === "file") names.push(name);
        }
        return names;
      } catch {
        return [];
      }
    },
  });
})();

// ---- Content search root: a second, READ-ONLY directory the user grants so the game
// locator can find installed copies. Separate from the workspace on purpose — it is
// somewhere like Applications or a Steam library, which must never be written to.
// Remembered under its own IndexedDB key, so a return visit re-scans without asking.
(function () {
  const DB = "texture-studio", STORE = "handles", KEY = "content-root";

  function idb() {
    return new Promise((resolve, reject) => {
      const req = indexedDB.open(DB, 1);
      req.onupgradeneeded = () => req.result.createObjectStore(STORE);
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => reject(req.error);
    });
  }

  function idbSet(value) {
    return idb().then(db => new Promise((resolve, reject) => {
      const tx = db.transaction(STORE, "readwrite");
      value === null ? tx.objectStore(STORE).delete(KEY) : tx.objectStore(STORE).put(value, KEY);
      tx.oncomplete = resolve;
      tx.onerror = () => reject(tx.error);
    }));
  }

  function idbGet() {
    return idb().then(db => new Promise((resolve, reject) => {
      const req = db.transaction(STORE).objectStore(STORE).get(KEY);
      req.onsuccess = () => resolve(req.result ?? null);
      req.onerror = () => reject(req.error);
    }));
  }

  let root = null;

  async function dir(path) {
    if (!root) throw new Error("no content root");
    let d = root;
    for (const part of path.split("/").filter(p => p)) {
      d = await d.getDirectoryHandle(part);
    }
    return d;
  }

  Object.assign(window.studioInterop, {
    async pickContentRoot() {
      try {
        root = await window.showDirectoryPicker({ mode: "read", id: "game-content" });
        await idbSet(root);
        return root.name;
      } catch {
        return null; // user cancelled or API unavailable
      }
    },

    async contentHasStored() {
      try { return (await idbGet()) !== null; } catch { return false; }
    },

    // interactive=false: silent restore only (permission already granted).
    async restoreContentRoot(interactive) {
      try {
        const handle = await idbGet();
        if (!handle) return null;
        let perm = await handle.queryPermission({ mode: "read" });
        if (perm !== "granted" && interactive) {
          perm = await handle.requestPermission({ mode: "read" });
        }
        if (perm !== "granted") return null;
        root = handle;
        return handle.name;
      } catch {
        return null;
      }
    },

    // Files and sub-directories of one directory. An unreadable directory answers empty:
    // a locator walks whatever it is given, and a refused branch is a normal outcome.
    async contentList(path) {
      try {
        const d = await dir(path);
        const files = [], dirs = [];
        for await (const [name, handle] of d.entries()) {
          (handle.kind === "file" ? files : dirs).push(name);
        }
        return { files, dirs };
      } catch {
        return { files: [], dirs: [] };
      }
    },

    async contentRead(path) {
      try {
        const parts = path.split("/");
        const name = parts.pop();
        const d = await dir(parts.join("/"));
        const file = await (await d.getFileHandle(name)).getFile();
        return new Uint8Array(await file.arrayBuffer());
      } catch {
        return null;
      }
    },

    async contentForget() {
      root = null;
      try { await idbSet(null); } catch { /* best effort */ }
    },
  });
})();

// Write probe: proves the workspace handle can actually create files in this browser
// context (some embedded/restored-handle contexts grant "readwrite" but refuse writes).
// Leaves a 1-byte hidden marker file; harmless and overwritten on every probe.
// Which desktop this is. Only used to pick which folder to SUGGEST, so a wrong guess costs a
// sentence rather than a failure, and "unknown" simply offers no suggestion.
// Publishes the top bar's height as --topbar-h, so the drawers can start below it.
//
// Measured rather than derived: the bar wraps when the window is narrow, and an arithmetic
// guess at padding plus control height would then be short by a row and let a drawer sit over
// the Settings button it is meant to leave reachable.
window.studioInterop.trackTopbarHeight = function () {
  const bar = document.querySelector(".topbar");
  if (!bar) return false;
  const publish = () =>
    document.documentElement.style.setProperty("--topbar-h", `${bar.getBoundingClientRect().height}px`);
  publish();
  new ResizeObserver(publish).observe(bar);
  return true;
};

window.studioInterop.hostOs = function () {
  try {
    // userAgentData is the non-deprecated source and is present on Chromium, which is the only
    // family that has the File System Access API this app needs anyway.
    const p = (navigator.userAgentData?.platform || navigator.platform || "").toLowerCase();
    if (p.includes("win")) return "Windows";
    if (p.includes("mac")) return "MacOs";
    if (p.includes("linux") || p.includes("x11") || p.includes("cros")) return "Linux";
  } catch { /* fall through */ }
  return "Unknown";
};

window.studioInterop.wsProbeWrite = async function () {
  try {
    await window.studioInterop.wsWrite(".studio-write-probe", new Uint8Array([1]));
    return true;
  } catch {
    return false;
  }
};

// Cmd/Ctrl+A → select all visible items, unless the user is typing in a field.
// Single window listener; the current .NET target is swappable (panes re-mount on collapse).
window.studioInterop.registerSelectAllHandler = function (dotnetRef) {
  window.studioInterop._selectAllRef = dotnetRef;
  if (!window.studioInterop._selectAllBound) {
    window.studioInterop._selectAllBound = true;
    window.addEventListener("keydown", (e) => {
      if (!(e.metaKey || e.ctrlKey) || (e.key !== "a" && e.key !== "A")) return;
      const t = document.activeElement;
      const editing = t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" ||
        t.tagName === "SELECT" || t.isContentEditable);
      if (editing) return;
      e.preventDefault();
      window.studioInterop._selectAllRef?.invokeMethodAsync("OnSelectAll");
    });
  }
};
window.studioInterop.unregisterSelectAllHandler = function () {
  window.studioInterop._selectAllRef = null;
};

// Rendered bounding rect of an element — for exact pointer→image coordinate mapping.
window.studioInterop.getRect = function (el) {
  const r = el.getBoundingClientRect();
  return { left: r.left, top: r.top, width: r.width, height: r.height };
};

// ---- Heavy pixel work lives here: canvas is native-speed and nothing big crosses the
// JS/.NET boundary. The WASM side stays free to render. ----

// Compose a sheet from small source tiles (RGBA bytes). Nearest-neighbor upscale per cell.
window.studioInterop.composeSheet = async function (spec) {
  const canvas = new OffscreenCanvas(spec.width, spec.height);
  const ctx = canvas.getContext("2d");
  ctx.fillStyle = spec.background;
  ctx.fillRect(0, 0, spec.width, spec.height);
  ctx.imageSmoothingEnabled = false;
  const tileCanvas = new OffscreenCanvas(1, 1);
  const tileCtx = tileCanvas.getContext("2d");
  for (const t of spec.tiles) {
    tileCanvas.width = t.srcW;
    tileCanvas.height = t.srcH;
    if (t.matte) {
      tileCtx.fillStyle = "#ff00ff";
      tileCtx.fillRect(0, 0, t.srcW, t.srcH);
    } else {
      tileCtx.clearRect(0, 0, t.srcW, t.srcH);
    }
    const data = new ImageData(new Uint8ClampedArray(t.rgba), t.srcW, t.srcH);
    const bmp = await createImageBitmap(data);
    tileCtx.drawImage(bmp, 0, 0);
    bmp.close();
    // A cutout's matte must reach the cell's own edges, not just the art's. The slicer finds a
    // cell by detecting its content box and keys it by flooding from the border, and both read
    // the cell edge — so letterboxing the matte with sheet background makes detection miss by
    // the size of the bands and hands the keyer a dark border with no matte in it. Filling the
    // destination rect first costs one fillRect and makes the cell edge-to-edge magenta
    // whatever shape the art inside turns out to be.
    if (t.matte) {
      ctx.fillStyle = "#ff00ff";
      ctx.fillRect(t.x, t.y, t.w, t.h);
    }
    // Aspect-true and centred inside the cell: a sprite whose pixels are not a whole number
    // of grid units (Stardew's 16x24 Dwarf in a 1x2 box) keeps its shape and pads, rather
    // than stretching to fill a box the game never drew it in.
    const scale = Math.min(t.w / t.srcW, t.h / t.srcH);
    const dw = Math.max(1, Math.round(t.srcW * scale));
    const dh = Math.max(1, Math.round(t.srcH * scale));
    ctx.drawImage(tileCanvas, t.x + ((t.w - dw) >> 1), t.y + ((t.h - dh) >> 1), dw, dh);
  }
  const blob = await canvas.convertToBlob({ type: "image/png" });
  return new Uint8Array(await blob.arrayBuffer());
};

// Tile art as an object URL. A data URL carries the whole PNG as base64 inside the DOM
// attribute — thousands of tiles is hundreds of megabytes of attribute strings, plus a
// marshal of the encoded bytes back into .NET just to build them. A blob stays on the JS
// side and the attribute is ~50 characters; the caller must revoke what it evicts.
window.studioInterop.rgbaToObjectUrl = async function (width, height, rgba) {
  const canvas = new OffscreenCanvas(width, height);
  canvas.getContext("2d").putImageData(
    new ImageData(new Uint8ClampedArray(rgba), width, height), 0, 0);
  const blob = await canvas.convertToBlob({ type: "image/png" });
  return URL.createObjectURL(blob);
};

// The batched form: one interop round trip builds a whole chunk of tile URLs. Each call
// from .NET costs a marshal and a task hop, and the pump used to pay it once per tile —
// several hundred times per screenful. Encodes run concurrently (8 wide) browser-side.
window.studioInterop.rgbaToObjectUrls = async function (tiles) {
  const urls = new Array(tiles.length);
  let next = 0;
  const worker = async () => {
    while (next < tiles.length) {
      const i = next++;
      const t = tiles[i];
      const canvas = new OffscreenCanvas(t.width, t.height);
      canvas.getContext("2d").putImageData(
        new ImageData(new Uint8ClampedArray(t.rgba), t.width, t.height), 0, 0);
      const blob = await canvas.convertToBlob({ type: "image/png" });
      urls[i] = URL.createObjectURL(blob);
    }
  };
  await Promise.all(Array.from({ length: Math.min(8, tiles.length) }, worker));
  return urls;
};

window.studioInterop.revokeObjectUrls = function (urls) {
  for (const url of urls) URL.revokeObjectURL(url);
};

window.studioInterop.copyText = async function (text) {
  await navigator.clipboard.writeText(text);
};

// Compose a square grid from already-encoded PNGs (identity-reference sheets):
// only compressed bytes cross interop, never raw pixels.
window.studioInterop.composePngGrid = async function (pngs, tilePx) {
  const side = Math.max(1, Math.ceil(Math.sqrt(pngs.length)));
  const canvas = new OffscreenCanvas(side * tilePx, side * tilePx);
  const ctx = canvas.getContext("2d");
  ctx.imageSmoothingEnabled = true;
  for (let i = 0; i < pngs.length; i++) {
    const bmp = await createImageBitmap(new Blob([pngs[i]], { type: "image/png" }));
    const x = (i % side) * tilePx;
    const y = Math.floor(i / side) * tilePx;
    ctx.drawImage(bmp, x, y, tilePx, tilePx);
    bmp.close();
  }
  const blob = await canvas.convertToBlob({ type: "image/png" });
  return new Uint8Array(await blob.arrayBuffer());
};

// Downscaled preview as a data URL — the full-size pixels never enter .NET.
window.studioInterop.pngPreviewDataUrl = async function (bytes, maxWidth) {
  const bmp = await createImageBitmap(new Blob([bytes], { type: "image/png" }));
  const scale = Math.min(1, maxWidth / bmp.width);
  const w = Math.max(1, Math.round(bmp.width * scale));
  const h = Math.max(1, Math.round(bmp.height * scale));
  const canvas = new OffscreenCanvas(w, h);
  canvas.getContext("2d").drawImage(bmp, 0, 0, w, h);
  bmp.close();
  const blob = await canvas.convertToBlob({ type: "image/png" });
  return await new Promise((resolve) => {
    const r = new FileReader();
    r.onload = () => resolve(r.result);
    r.readAsDataURL(blob);
  });
};

// PNG dimensions straight from the IHDR header — no decode at all.
window.studioInterop.pngSize = function (bytes) {
  const v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  return { width: v.getUint32(16), height: v.getUint32(20) };
};

// Draw colored revision outlines onto a PNG without round-tripping pixels through .NET.
window.studioInterop.annotatePng = async function (bytes, regions) {
  const bmp = await createImageBitmap(new Blob([bytes], { type: "image/png" }));
  const canvas = new OffscreenCanvas(bmp.width, bmp.height);
  const ctx = canvas.getContext("2d");
  ctx.drawImage(bmp, 0, 0);
  bmp.close();
  const thickness = Math.max(2, Math.round(bmp.width / 300));
  for (const r of regions) {
    ctx.strokeStyle = r.color;
    ctx.lineWidth = thickness;
    ctx.strokeRect(r.x, r.y, r.w, r.h);
  }
  const blob = await canvas.convertToBlob({ type: "image/png" });
  return new Uint8Array(await blob.arrayBuffer());
};

// Format-agnostic image dimensions: PNG header fast-path, decoder fallback for JPEG/WebP
// (Gemini doesn't always return PNG despite the request).
window.studioInterop.imageSize = async function (bytes) {
  if (bytes.length > 24 && bytes[0] === 0x89 && bytes[1] === 0x50 &&
      bytes[2] === 0x4e && bytes[3] === 0x47) {
    const v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    return { width: v.getUint32(16), height: v.getUint32(20) };
  }
  const bmp = await createImageBitmap(new Blob([bytes]));
  const size = { width: bmp.width, height: bmp.height };
  bmp.close();
  return size;
};

// Auto-size the group prompt textarea between 3 and 10 lines of content. A manual
// corner-drag (height differing from the last height we set) wins until the next
// forced sizing (opening a different group).
window.studioInterop.autoSizePrompt = function (el, force) {
  if (!el) return;
  const cs = getComputedStyle(el);
  const line = parseFloat(cs.lineHeight) || 18;
  const padV = parseFloat(cs.paddingTop) + parseFloat(cs.paddingBottom);
  const borderV = parseFloat(cs.borderTopWidth) + parseFloat(cs.borderBottomWidth);
  if (!force && el.dataset.autoH &&
      Math.abs(el.getBoundingClientRect().height - parseFloat(el.dataset.autoH)) > 3) {
    return;
  }
  el.style.height = "auto";
  const h = Math.min(
    Math.max(el.scrollHeight + borderV, line * 3 + padV + borderV),
    line * 10 + padV + borderV);
  el.style.height = h + "px";
  el.dataset.autoH = h;
};

// ---- Dev-only live CSS ----
//
// dotnet watch pushes C#/Razor deltas over its websocket, but a stylesheet edit produces
// "No managed code changes to apply" and nothing re-requests the file, so the running page
// keeps the old CSS until someone reloads.
//
// This polls the file itself rather than its ETag or Last-Modified. Header polling looked
// tidier and did not work: an installed app window sits behind a service worker, and the
// headers came back frozen while the file on disk had plainly changed. A unique query per
// poll cannot be answered from any cache, so the bytes are always the current ones, and
// comparing them is the only signal that cannot lie.
//
// The swap adds the new <link> and removes the old one only once the new one has loaded,
// which avoids a frame of unstyled content. Nothing reloads the page: app state, the
// workspace handle and the current selection all survive.
//
// Localhost only. In the published app the service worker owns freshness.
(function liveCss() {
  if (!/^(localhost|127\.0\.0\.1|\[::1\])$/.test(location.hostname)) {
    return;
  }
  const link = document.querySelector('link[rel="stylesheet"][href*="app"]');
  if (!link) {
    return;
  }
  const path = new URL(link.getAttribute("href"), location.href).pathname;
  const hash = text => {
    let h = 0;
    for (let i = 0; i < text.length; i++) {
      h = (Math.imul(31, h) + text.charCodeAt(i)) | 0;
    }
    return `${text.length}:${h}`;
  };
  let seen = null;
  console.info(`[live-css] watching ${path}`);
  setInterval(async () => {
    let stamp;
    try {
      const url = `${path}?live=${Date.now()}`;
      stamp = hash(await (await fetch(url, { cache: "no-store" })).text());
    } catch {
      return; // server restarting: try again on the next tick
    }
    if (seen === null) {
      seen = stamp;
      return;
    }
    if (stamp === seen) {
      return;
    }
    seen = stamp;
    const current = document.querySelector('link[rel="stylesheet"][href*="app"]');
    const fresh = document.createElement("link");
    fresh.rel = "stylesheet";
    fresh.href = `${path}?live=${Date.now()}`;
    fresh.addEventListener("load", () => current?.remove(), { once: true });
    current.after(fresh);
    console.info("[live-css] stylesheet changed, swapped without reloading");
  }, 1000);
})();

/* Keyboard-focus signal for the field rules in app.css.

   :focus-visible is the right test for buttons — a mouse click never matches it — but for text
   fields and selects it matches on a plain click too, because keystrokes really would go there.
   That is what made a blanket :focus-visible ring fire on ordinary mouse use, and why the ring
   was removed from everything rather than just from fields.

   Tab is the signal that actually distinguishes the two, so it is the one used: the class goes
   on at the first Tab press and comes off at the next pointerdown. Capture phase, so a handler
   that stops propagation cannot suppress it. */
(() => {
  const root = document.documentElement;
  addEventListener("keydown", e => {
    if (e.key === "Tab") root.classList.add("kbd");
  }, { capture: true });
  addEventListener("pointerdown", () => root.classList.remove("kbd"), { capture: true });
})();

/* ---- Drag-and-drop hot path, kept out of .NET entirely. dragover fires continuously
   under the cursor; marshaling each one into interpreted WASM (and re-rendering for the
   highlight) floods the event queue so badly that the drop itself lands ~10s late. So:
   Blazor owns dragstart (payload) and drop (the one event that matters), while this
   delegate owns allow-drop and the .drop-indicator highlight, at native speed. Only drags
   born inside the app count — a file from the OS keeps the browser's default behaviour. */
(() => {
  let appDrag = false;
  let hovered = null;
  const clear = () => { hovered?.classList.remove("drop-indicator"); hovered = null; };
  addEventListener("dragstart", e => {
    if (e.target instanceof Element && e.target.closest("[data-dnd]")) appDrag = true;
  }, { capture: true });
  const end = () => { appDrag = false; clear(); };
  addEventListener("dragend", end, { capture: true });
  addEventListener("drop", end, { capture: true });
  addEventListener("dragover", e => {
    if (!appDrag || !(e.target instanceof Element)) {
      return;
    }
    // Innermost target wins: a cell means "insert here", its row means "append".
    const t = e.target.closest(".frame-cell, .fgrid-cell, .set-frame-row, .frame-drop-tail, .set-row, .set-card");
    if (!t) {
      clear();
      return;
    }
    e.preventDefault();
    if (t !== hovered) {
      clear();
      hovered = t;
      t.classList.add("drop-indicator");
    }
  }, { capture: true });
})();

// ---- Fourth-column d-pad: arrow keys walk the frames grid while a frame is focused ----
// Geometry-based: left/right step DOM order (wrapping line to line and around the ends);
// up/down go to the nearest cell of the adjacent row by centre distance — merged join
// cells make any columns-count arithmetic wrong, so the rects are the truth. Esc clears.
window.studioInterop.dpadInit = function (dotnetRef) {
  window.studioInterop._dpadRef = dotnetRef;
  if (window.studioInterop._dpadBound) return;
  window.studioInterop._dpadBound = true;
  window.addEventListener("keydown", (e) => {
    const ref = window.studioInterop._dpadRef;
    if (!ref) return;
    if (!["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Escape"].includes(e.key)) return;
    const t = e.target;
    if (t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" || t.tagName === "SELECT" || t.isContentEditable)) return;
    if (document.querySelector(".lightbox-backdrop, .ctx-backdrop")) return;
    const grid = document.querySelector(".fgrid[data-focus]");
    if (!grid) return;
    const focus = grid.getAttribute("data-focus");
    if (!focus) return;
    if (e.key === "Escape") { ref.invokeMethodAsync("DpadEscape"); return; }
    const cells = [...grid.querySelectorAll(".fgrid-cell[data-key]")];
    const i = cells.findIndex((c) => c.getAttribute("data-key") === focus);
    if (i < 0) return;
    let target = null;
    if (e.key === "ArrowRight") target = cells[(i + 1) % cells.length];
    else if (e.key === "ArrowLeft") target = cells[(i - 1 + cells.length) % cells.length];
    else {
      const r0 = cells[i].getBoundingClientRect();
      const cx = r0.left + r0.width / 2, cy = r0.top + r0.height / 2;
      let best = Infinity;
      for (const c of cells) {
        if (c === cells[i]) continue;
        const r = c.getBoundingClientRect();
        const dy = r.top + r.height / 2 - cy;
        if (e.key === "ArrowDown" ? dy <= 1 : dy >= -1) continue;
        const score = Math.abs(dy) * 1000 + Math.abs(r.left + r.width / 2 - cx);
        if (score < best) { best = score; target = c; }
      }
    }
    if (!target) return;
    e.preventDefault();
    target.scrollIntoView({ block: "nearest", inline: "nearest" });
    ref.invokeMethodAsync("DpadFocus", target.getAttribute("data-key"));
  });
};

window.studioInterop.dpadClear = function () {
  window.studioInterop._dpadRef = null;
};

// ---- Sign in with ChatGPT: host id, the sign-in tab, and the callback hand-off ----
// OpenAI requires a stable per-installation host id; this browser is the installation, so it
// lives in localStorage. The callback lands in a NEW tab (a separate app instance with no
// workspace access), which hands the URL to the studio tab through localStorage — the
// `storage` event fires in every other same-origin tab — and the studio tab finishes there.
const CHATGPT_HOST_KEY = "rts-chatgpt-host-id";
const CHATGPT_CALLBACK_KEY = "rts-chatgpt-callback";

window.studioInterop.chatGptHostId = function () {
  let id = localStorage.getItem(CHATGPT_HOST_KEY);
  if (!id) {
    id = "urn:uuid:" + crypto.randomUUID();
    localStorage.setItem(CHATGPT_HOST_KEY, id);
  }
  return id;
};

window.studioInterop.openSignInTab = function (url) {
  const opened = window.open(url, "_blank") !== null;
  // The desktop shell sends the sign-in to the default browser (for passkeys), so
  // window.open returns null there by design — that is not a blocked pop-up.
  return opened || navigator.userAgent.includes("Electron");
};

window.studioInterop.watchChatGptCallback = function (dotnetRef) {
  window.studioInterop._chatGptRef = dotnetRef;
  if (window.studioInterop._chatGptWatching) return;
  window.studioInterop._chatGptWatching = true;
  window.addEventListener("storage", (e) => {
    if (e.key !== CHATGPT_CALLBACK_KEY || !e.newValue) return;
    localStorage.removeItem(CHATGPT_CALLBACK_KEY);
    const ref = window.studioInterop._chatGptRef;
    if (ref) ref.invokeMethodAsync("OnChatGptCallback", e.newValue);
  });
};

window.studioInterop.postChatGptCallback = function (url) {
  localStorage.setItem(CHATGPT_CALLBACK_KEY, url);
  setTimeout(() => window.close(), 400);
};
