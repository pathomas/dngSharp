// Electron main process: the window, file dialogs, and the bridge to the native library's worker thread.
const path = require('path');
const fs = require('fs');
const { app, BrowserWindow, ipcMain, dialog } = require('electron');
const { Worker } = require('worker_threads');

// The library is copied to native/ by scripts/build-native.ps1; PCN_DLL overrides it for development.
const dll = process.env.PCN_DLL || path.join(__dirname, 'native', 'ProfileCompareNative.dll');

let worker = null;
let nextId = 1;
const pending = new Map();

function startWorker() {
  worker = new Worker(path.join(__dirname, 'native-worker.js'), { workerData: { dll } });
  worker.on('message', (msg) => {
    const p = pending.get(msg.id);
    if (!p) return;
    pending.delete(msg.id);
    if (msg.ok) p.resolve(msg.value);
    else p.reject(new Error(msg.error));
  });
  worker.on('error', (e) => {
    for (const p of pending.values()) p.reject(e);
    pending.clear();
  });
}

// Calls one native operation on the worker and resolves with its value.
function native(op, ...args) {
  const id = nextId++;
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    worker.postMessage({ id, op, args });
  });
}

function createWindow() {
  const win = new BrowserWindow({
    width: 1400,
    height: 920,
    title: 'Profile compare',
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
    },
  });
  win.loadFile(path.join(__dirname, "renderer", "index.html"));
  return win;
}

ipcMain.handle('dialog:openFile', async (_event, filters) => {
  const r = await dialog.showOpenDialog({ properties: ['openFile'], filters });
  return r.canceled ? null : r.filePaths[0];
});

ipcMain.handle('dialog:saveFile', async (_event, defaultName, filters) => {
  const r = await dialog.showSaveDialog({ defaultPath: defaultName, filters });
  return r.canceled ? null : r.filePath;
});

ipcMain.handle('file:read', async (_event, filePath) => {
  const bytes = await fs.promises.readFile(filePath);
  return new Uint8Array(bytes.buffer, bytes.byteOffset, bytes.byteLength);
});

ipcMain.handle('native', (_event, op, args) => native(op, ...args));

app.whenReady().then(() => {
  startWorker();
  const win = createWindow();
  if (process.env.PCN_SELFTEST) {
    require("./selftest").run(win).then((results) => app.exit(results.every(Boolean) ? 0 : 1));
  }
  app.on('activate', () => {
    if (BrowserWindow.getAllWindows().length === 0) createWindow();
  });
});

app.on('window-all-closed', () => {
  if (worker) worker.terminate();
  app.quit();
});
