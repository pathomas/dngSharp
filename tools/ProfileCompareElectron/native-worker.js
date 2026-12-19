// Runs the NativeAOT library on a worker thread, so a long fit never blocks the Electron window.
// Requests: { id, op, args }. Replies: { id, ok, value } or { id, ok: false, error }.
const { parentPort, workerData } = require('worker_threads');
const koffi = require('koffi');

const lib = koffi.load(workerData.dll);
const f = {
  open: lib.func('int pc_open(const char *path, _Out_ int *w, _Out_ int *h)'),
  close: lib.func('int pc_close(int handle)'),
  setEdits: lib.func('int pc_set_edits(int handle, double exposure, double red, double blue)'),
  getEdits: lib.func('int pc_get_edits(int handle, _Out_ double *out3)'),
  render: lib.func('int pc_render(int handle, int kind, int scale, _Out_ void **buf, _Out_ int *len, _Out_ int *w, _Out_ int *h)'),
  free: lib.func('void pc_free(void *buf)'),
  setReference: lib.func('int pc_set_reference(int handle, const uint8_t *rgb, int len, int w, int h)'),
  fitExposure: lib.func('int pc_fit_exposure(int handle, _Out_ double *offset, _Out_ double *mde)'),
  fitWhiteBalance: lib.func('int pc_fit_white_balance(int handle, _Out_ double *red, _Out_ double *blue, _Out_ double *mde)'),
  probe: lib.func('int pc_probe(int handle, int x, int y, _Out_ uint8_t *orig3, _Out_ uint8_t *mod3)'),
  loadDcp: lib.func('int pc_load_dcp(int handle, const char *path)'),
  clearDcp: lib.func('int pc_clear_dcp(int handle)'),
  status: lib.func('int pc_status(int handle, _Out_ int *flags)'),
  exportFile: lib.func('int pc_export(int handle, int kind, const char *path)'),
  lastError: lib.func('int pc_last_error(_Out_ char *buf, int cap)'),
};

function lastError() {
  const buf = Buffer.alloc(2048);
  const n = f.lastError(buf, buf.length);
  return buf.toString('utf8', 0, Math.min(n, buf.length - 1));
}

// Every status export returns 1 on success; on failure the library has set its message.
function check(status) {
  if (!status) throw new Error(lastError());
  return status;
}

const ops = {
  open(path) {
    const w = [0], h = [0];
    const handle = f.open(path, w, h);
    if (!handle) throw new Error(lastError());
    return { handle, width: w[0], height: h[0] };
  },
  close: (handle) => f.close(handle),
  setEdits(handle, e) {
    check(f.setEdits(handle, e.exposureOffset, e.redGain, e.blueGain));
    return true;
  },
  getEdits(handle) {
    const out = [0, 0, 0];
    check(f.getEdits(handle, out));
    return { exposureOffset: out[0], redGain: out[1], blueGain: out[2] };
  },
  render(handle, kind, scale) {
    const buf = [null], len = [0], w = [0], h = [0];
    check(f.render(handle, kind, scale, buf, len, w, h));
    // Copy out of native memory, then release it.
    const rgb = Uint8Array.from(koffi.decode(buf[0], 'uint8', len[0]));
    f.free(buf[0]);
    return { rgb, width: w[0], height: h[0] };
  },
  setReference(handle, rgb, w, h) {
    const bytes = Buffer.from(rgb.buffer, rgb.byteOffset, rgb.byteLength);
    check(f.setReference(handle, bytes, bytes.length, w, h));
    return true;
  },
  fitExposure(handle) {
    const offset = [0], mde = [0];
    check(f.fitExposure(handle, offset, mde));
    return { exposureOffset: offset[0], meanDeltaE: mde[0] };
  },
  fitWhiteBalance(handle) {
    const red = [0], blue = [0], mde = [0];
    check(f.fitWhiteBalance(handle, red, blue, mde));
    return { redGain: red[0], blueGain: blue[0], meanDeltaE: mde[0] };
  },
  probe(handle, x, y) {
    const o = Buffer.alloc(3), m = Buffer.alloc(3);
    check(f.probe(handle, x, y, o, m));
    return { original: Array.from(o), modified: Array.from(m) };
  },
  loadDcp(handle, path) {
    check(f.loadDcp(handle, path));
    return true;
  },
  clearDcp(handle) {
    check(f.clearDcp(handle));
    return true;
  },
  status(handle) {
    const flags = [0];
    check(f.status(handle, flags));
    return { hasReference: !!(flags[0] & 1), hasBaseProfile: !!(flags[0] & 2), fileHasProfile: !!(flags[0] & 4) };
  },
  exportFile(handle, kind, path) {
    check(f.exportFile(handle, kind, path));
    return true;
  },
};

parentPort.on('message', (msg) => {
  try {
    const value = ops[msg.op](...msg.args);
    const transfer = value && value.rgb ? [value.rgb.buffer] : [];
    parentPort.postMessage({ id: msg.id, ok: true, value }, transfer);
  } catch (e) {
    parentPort.postMessage({ id: msg.id, ok: false, error: e.message });
  }
});
