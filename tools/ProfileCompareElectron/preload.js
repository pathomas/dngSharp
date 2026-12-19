// The only bridge between the page and the main process. The page gets named calls, not raw IPC.
const { contextBridge, ipcRenderer } = require('electron');

const call = (op, ...args) => ipcRenderer.invoke('native', op, args);

contextBridge.exposeInMainWorld('compare', {
  openFile: () => ipcRenderer.invoke('dialog:openFile', [{ name: 'DNG', extensions: ['dng'] }]),
  openImage: () => ipcRenderer.invoke('dialog:openFile', [{ name: 'JPEG', extensions: ['jpg', 'jpeg'] }]),
  openDcp: () => ipcRenderer.invoke('dialog:openFile', [{ name: 'DCP', extensions: ['dcp'] }]),
  saveFile: (defaultName, filters) => ipcRenderer.invoke('dialog:saveFile', defaultName, filters),
  readFile: (path) => ipcRenderer.invoke('file:read', path),

  open: (path) => call('open', path),
  close: (handle) => call('close', handle),
  setEdits: (handle, edits) => call('setEdits', handle, edits),
  getEdits: (handle) => call('getEdits', handle),
  render: (handle, kind, scale) => call('render', handle, kind, scale),
  setReference: (handle, rgb, w, h) => call('setReference', handle, rgb, w, h),
  fitExposure: (handle) => call('fitExposure', handle),
  fitWhiteBalance: (handle) => call('fitWhiteBalance', handle),
  probe: (handle, x, y) => call('probe', handle, x, y),
  loadDcp: (handle, path) => call('loadDcp', handle, path),
  clearDcp: (handle) => call('clearDcp', handle),
  status: (handle) => call('status', handle),
  exportFile: (handle, kind, path) => call('exportFile', handle, kind, path),
});
