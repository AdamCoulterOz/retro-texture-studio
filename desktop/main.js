// Retro Texture Studio, desktop: an Electron shell around the unchanged web build.
//
// The studio is a Blazor WebAssembly app that relies on Chromium-only browser features
// (File System Access for the workspace folder, OffscreenCanvas, corner-shape), so the
// wrapper is Electron — it ships its own Chromium and the build runs in it untouched.
//
// Three jobs, nothing else:
//  1. Serve the published wwwroot on a FIXED http://127.0.0.1 port. A web origin (not a
//     custom protocol) keeps saved workspace handles, recent projects and the per-browser
//     ChatGPT host id in place across launches — a different port is a different origin and
//     would forget them. 127.0.0.1 is also the only host OpenAI's sign-in callback accepts.
//  2. Add the Access-Control-Allow-Origin header OpenAI omits on successful ChatGPT-plan
//     responses; without it Chromium withholds them from the page ("Failed to fetch").
//  3. Run the ChatGPT sign-in in the user's DEFAULT BROWSER, where their passkeys work —
//     macOS only offers iCloud Keychain passkeys to apps Apple entitles as browsers, so
//     inside Electron the passkey prompt never appears. OpenAI redirects the browser to
//     http://127.0.0.1:PORT/auth/callback, which is this shell's own server: it answers
//     the browser with a "return to the app" page and hands the callback URL straight
//     into the studio window (the browser's localStorage cannot reach Electron's).
const { app, BrowserWindow, dialog, session, shell } = require("electron");
const fs = require("node:fs");
const http = require("node:http");
const path = require("node:path");

const PORT = Number(process.env.RTS_DESKTOP_PORT || 5640);
const ORIGIN = `http://127.0.0.1:${PORT}`;
let mainWindow = null;
const ROOT = app.isPackaged
  ? path.join(process.resourcesPath, "wwwroot")
  : path.join(__dirname, "build", "publish", "wwwroot");

const MIME = {
  ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".mjs": "text/javascript",
  ".css": "text/css", ".json": "application/json", ".wasm": "application/wasm",
  ".dll": "application/octet-stream", ".dat": "application/octet-stream",
  ".blat": "application/octet-stream", ".pdb": "application/octet-stream",
  ".png": "image/png", ".svg": "image/svg+xml", ".ico": "image/x-icon",
  ".webmanifest": "application/manifest+json", ".woff2": "font/woff2", ".txt": "text/plain",
};

function serveStatic() {
  if (!fs.existsSync(path.join(ROOT, "index.html"))) {
    throw new Error(`No studio build at ${ROOT}. Run "npm run build:app" first.`);
  }
  const server = http.createServer((req, res) => {
    let rel;
    try {
      rel = decodeURIComponent(new URL(req.url, ORIGIN).pathname);
    } catch {
      res.writeHead(400).end();
      return;
    }
    if (rel === "/auth/callback" && mainWindow && !mainWindow.isDestroyed()) {
      deliverSignInCallback(new URL(req.url, ORIGIN).href);
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" }).end(
        "<!doctype html><meta charset=utf-8><title>Signed in</title>" +
        "<body style=\"font:16px system-ui;background:#1e1e1e;color:#ddd;display:grid;place-items:center;height:90vh\">" +
        "<div><h2>Signed in with ChatGPT</h2><p>Return to Retro Texture Studio. You can close this tab.</p></div>");
      return;
    }
    let file = path.normalize(path.join(ROOT, rel));
    if (!file.startsWith(ROOT)) {
      res.writeHead(403).end();
      return;
    }
    if (!fs.existsSync(file) || fs.statSync(file).isDirectory()) {
      // The app owns its routes (/auth/callback, deep links): anything without an
      // extension falls back to index.html; a missing asset is a real 404.
      if (path.extname(rel)) {
        res.writeHead(404).end();
        return;
      }
      file = path.join(ROOT, "index.html");
    }
    res.writeHead(200, {
      "Content-Type": MIME[path.extname(file).toLowerCase()] || "application/octet-stream",
      "Cache-Control": "no-cache",
    });
    fs.createReadStream(file).pipe(res);
  });
  return new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(PORT, "127.0.0.1", () => resolve(server));
  });
}

// Hand a sign-in callback to the studio exactly as its own callback page would, but
// directly: the page registered this handler when it started (watchChatGptCallback).
function deliverSignInCallback(url) {
  mainWindow.webContents.executeJavaScript(
    `(() => { const r = window.studioInterop && window.studioInterop._chatGptRef;
       if (!r) return false; r.invokeMethodAsync("OnChatGptCallback", ${JSON.stringify(url)}); return true; })()`
  ).then((ok) => {
    if (!ok) console.error("sign-in callback arrived before the studio was ready");
  });
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.focus();
}

function allowOpenAiFromThePage() {
  const filter = { urls: ["https://api.openai.com/*", "https://auth.openai.com/*"] };
  session.defaultSession.webRequest.onHeadersReceived(filter, (details, callback) => {
    const headers = details.responseHeaders || {};
    const has = Object.keys(headers).some((k) => k.toLowerCase() === "access-control-allow-origin");
    if (!has) headers["Access-Control-Allow-Origin"] = ["*"];
    callback({ responseHeaders: headers });
  });
}

function createWindow() {
  const win = new BrowserWindow({
    width: 1600, height: 1000, minWidth: 900, minHeight: 600,
    backgroundColor: "#1e1e1e", title: "Retro Texture Studio",
    webPreferences: { contextIsolation: true, nodeIntegration: false, sandbox: true },
  });
  win.webContents.setWindowOpenHandler(({ url }) => {
    // Everything that opens a window — the ChatGPT sign-in included — goes to the default
    // browser (see 3. above for why the sign-in must).
    shell.openExternal(url);
    return { action: "deny" };
  });
  // The studio window never leaves the studio; links elsewhere open in the system browser.
  win.webContents.on("will-navigate", (event, url) => {
    if (!url.startsWith(ORIGIN)) {
      event.preventDefault();
      shell.openExternal(url);
    }
  });
  win.loadURL(ORIGIN + "/");
  return win;
}

if (!app.requestSingleInstanceLock()) {
  app.quit(); // one instance owns the port; the second just focuses it
} else {
  app.on("second-instance", () => {
    if (mainWindow) {
      if (mainWindow.isMinimized()) mainWindow.restore();
      mainWindow.focus();
    }
  });
  app.whenReady().then(async () => {
    try {
      await serveStatic();
    } catch (err) {
      dialog.showErrorBox("Retro Texture Studio could not start",
        err.code === "EADDRINUSE"
          ? `Port ${PORT} on 127.0.0.1 is in use. Close whatever holds it, or set RTS_DESKTOP_PORT.`
          : String(err.message || err));
      app.quit();
      return;
    }
    allowOpenAiFromThePage();
    mainWindow = createWindow();
  });
  app.on("window-all-closed", () => app.quit());
}
