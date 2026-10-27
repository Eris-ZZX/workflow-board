"use strict";
const { app, BrowserWindow, shell } = require("electron");
const { spawn } = require("node:child_process");
const http = require("node:http");
const path = require("node:path");

const ROOT = path.join(__dirname, "..");
const PORT = Number(process.env.PORT) || 3000;
const BOARD_URL = "http://127.0.0.1:" + PORT + "/";

let serverProc = null;
let mainWindow = null;
let shuttingDown = false;

function waitForServer(url, timeoutMs) {
  timeoutMs = timeoutMs || 20000;
  const start = Date.now();
  return new Promise(function (resolve, reject) {
    function tick() {
      const req = http.get(url, function (res) {
        res.resume();
        resolve();
      });
      req.on("error", function () {
        if (Date.now() - start > timeoutMs) {
          reject(new Error("board server timeout: " + url));
          return;
        }
        setTimeout(tick, 200);
      });
    }
    tick();
  });
}

function resolveNodeBinary() {
  if (process.env.npm_node_execpath) return process.env.npm_node_execpath;
  return "node";
}

function startServer() {
  const node = resolveNodeBinary();
  const args = ["--env-file-if-exists=.env", path.join(ROOT, "server", "index.js")];
  serverProc = spawn(node, args, {
    cwd: ROOT,
    env: Object.assign({}, process.env, { PORT: String(PORT) }),
    stdio: ["ignore", "pipe", "pipe"],
    windowsHide: true,
  });
  serverProc.stdout.on("data", function (buf) { process.stdout.write(buf); });
  serverProc.stderr.on("data", function (buf) { process.stderr.write(buf); });
  serverProc.on("exit", function (code, signal) {
    serverProc = null;
    if (!shuttingDown && code && code !== 0) {
      console.error("[desktop] server exit code=" + code + " signal=" + signal);
    }
  });
}

function stopServer() {
  if (!serverProc) return;
  const proc = serverProc;
  serverProc = null;
  try {
    if (process.platform === "win32") {
      spawn("taskkill", ["/pid", String(proc.pid), "/T", "/F"], { windowsHide: true });
    } else {
      proc.kill("SIGTERM");
    }
  } catch (err) {
    console.error("[desktop] stopServer failed", err);
  }
}

async function createWindow() {
  startServer();
  await waitForServer(BOARD_URL + "api/health");
  mainWindow = new BrowserWindow({
    width: 1280,
    height: 800,
    title: "Workflow Board",
    webPreferences: {
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
    },
  });
  mainWindow.webContents.setWindowOpenHandler(function (details) {
    shell.openExternal(details.url);
    return { action: "deny" };
  });
  await mainWindow.loadURL(BOARD_URL);
  mainWindow.on("closed", function () { mainWindow = null; });
}

app.whenReady().then(function () {
  createWindow().catch(function (err) {
    console.error(err);
    shuttingDown = true;
    stopServer();
    app.quit();
  });
});

app.on("window-all-closed", function () {
  shuttingDown = true;
  stopServer();
  app.quit();
});

app.on("before-quit", function () {
  shuttingDown = true;
  stopServer();
});
