// The page: calls the native library through window.compare (preload.js) and shows the renders.
const $ = (s) => document.querySelector(s);
const api = window.compare;

let handle = null;
let width = 0, height = 0;
let edits = { exposureOffset: 0, redGain: 1, blueGain: 1 };
let reference = null;          // { w, h } once loaded
let refFile = null;            // the JPEG the reference came from, so a change of turn can reload it
let hasBaseProfile = false;
let seq = 0, timer = null, busyCount = 0;
let urls = { orig: null, mod: null };

const scale = () => parseInt($('#scale').value, 10);
const setStatus = (t) => { $('#status').textContent = t; };
const errorText = (e) => (e && e.message) || String(e);

// Enables what the current state allows. Called after every change of busy state or file.
function controls() {
  const open = handle !== null && busyCount === 0;
  for (const s of ['#exp', '#rg', '#bg', '#reset', '#expDcp', '#expJson', '#expDng', '#loadDcp', '#loadRef', '#refDeg'])
    $(s).disabled = !open;
  $('#fitExp').disabled = !(open && reference && !hasBaseProfile);
  $('#fitWb').disabled = !(open && reference && !hasBaseProfile);
  $('#clearDcp').disabled = !(open && hasBaseProfile);
}

async function busy(label, fn) {
  busyCount++;
  $('#busy').textContent = label + '...';
  $('#busy').style.display = 'block';
  controls();
  try { return await fn(); }
  finally {
    busyCount--;
    if (busyCount === 0) $('#busy').style.display = 'none';
    controls();
  }
}

function showEdits() {
  $('#exp').value = edits.exposureOffset;
  $('#rg').value = edits.redGain;
  $('#bg').value = edits.blueGain;
  $('#expVal').textContent = edits.exposureOffset.toFixed(2);
  $('#rgVal').textContent = edits.redGain.toFixed(3);
  $('#bgVal').textContent = edits.blueGain.toFixed(3);
}

// RGB8 bytes to an object URL for display. The browser encodes the picture; the native side sends raw pixels.
async function rgbToUrl(rgb, w, h) {
  const canvas = document.createElement('canvas');
  canvas.width = w; canvas.height = h;
  const ctx = canvas.getContext('2d');
  const img = ctx.createImageData(w, h);
  const out = img.data;
  for (let i = 0, j = 0; i < rgb.length; i += 3, j += 4) {
    out[j] = rgb[i]; out[j + 1] = rgb[i + 1]; out[j + 2] = rgb[i + 2]; out[j + 3] = 255;
  }
  ctx.putImageData(img, 0, 0);
  const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/png'));
  return URL.createObjectURL(blob);
}

async function showPane(kind, mine) {
  const t0 = performance.now();
  const r = await api.render(handle, kind, scale());
  if (mine !== seq) return;               // a newer request has been made since
  const url = await rgbToUrl(r.rgb, r.width, r.height);
  if (mine !== seq) { URL.revokeObjectURL(url); return; }
  const key = kind === 0 ? 'orig' : 'mod';
  if (urls[key]) URL.revokeObjectURL(urls[key]);
  urls[key] = url;
  $(kind === 0 ? '#imgOrig' : '#imgMod').src = url;
  $('#timing').textContent = `Preview 1/${scale()}: ${Math.round(performance.now() - t0)} ms`;
}

// Refreshes the panes. The original only changes when the file, the profile or the scale changes.
async function refresh(modifiedOnly) {
  if (handle === null) return;
  const mine = ++seq;
  try {
    if (!modifiedOnly) await showPane(0, mine);
    await showPane(1, mine);
  } catch (e) {
    setStatus('Render failed: ' + errorText(e));
  }
}

function pushEdits() {
  clearTimeout(timer);
  timer = setTimeout(async () => {
    try {
      await api.setEdits(handle, edits);
      await refresh(true);
    } catch (e) { setStatus('Edit failed: ' + errorText(e)); }
  }, 60);
}

async function syncEdits() {
  edits = await api.getEdits(handle);
  showEdits();
}

async function openDng() {
  const path = await api.openFile();
  if (!path) return;
  await busy('Opening', async () => {
    try {
      if (handle !== null) await api.close(handle);
      const o = await api.open(path);
      handle = o.handle; width = o.width; height = o.height;
      $('#dngPath').value = path;
      $('#refPath').value = ''; reference = null; refFile = null;
      hasBaseProfile = false; $('#dcpPath').value = '';
      edits = { exposureOffset: 0, redGain: 1, blueGain: 1 };
      await api.setEdits(handle, edits);
      showEdits();
      const st = await api.status(handle);
      setStatus(`Opened ${width} x ${height}. Choose a reference JPEG to fit against.`);
      seq++;
      await refresh(false);
      controls();
      return st;
    } catch (e) {
      setStatus('Open failed: ' + errorText(e));
    }
  });
}

async function chooseReference() {
  const path = await api.openImage();
  if (!path) return;
  await loadReference(path);
}

// Loads the reference turned by the dropdown. Called again when the dropdown changes, so a turn applies at once.
async function loadReference(path) {
  await busy('Loading reference', async () => {
    try {
      const bytes = await api.readFile(path);
      const blob = new Blob([bytes], { type: 'image/jpeg' });
      // imageOrientation 'none' and colorSpaceConversion 'none' keep the pixels as stored, as the server's decoder did.
      const bmp = await createImageBitmap(blob, { imageOrientation: 'none', colorSpaceConversion: 'none' });
      const deg = parseInt($('#refDeg').value, 10);
      const turned = deg === 90 || deg === 270;
      const tw = turned ? bmp.height : bmp.width, th = turned ? bmp.width : bmp.height;
      const turn = document.createElement('canvas');
      turn.width = tw; turn.height = th;
      const tctx = turn.getContext('2d');
      tctx.translate(tw / 2, th / 2);
      tctx.rotate((deg * Math.PI) / 180);
      tctx.drawImage(bmp, -bmp.width / 2, -bmp.height / 2);
      // Stretch to the render's size, as the server did (no aspect check: the user supplies the match).
      const full = document.createElement('canvas');
      full.width = width; full.height = height;
      const fctx = full.getContext('2d', { willReadFrequently: true });
      fctx.imageSmoothingEnabled = true;
      fctx.imageSmoothingQuality = 'high';
      fctx.drawImage(turn, 0, 0, width, height);
      const px = fctx.getImageData(0, 0, width, height).data;
      const rgb = new Uint8Array(width * height * 3);
      for (let i = 0, j = 0; i < px.length; i += 4, j += 3) {
        rgb[j] = px[i]; rgb[j + 1] = px[i + 1]; rgb[j + 2] = px[i + 2];
      }
      await api.setReference(handle, rgb, width, height);
      reference = { w: width, h: height };
      $('#refPath').value = path;
      refFile = path;
      setStatus(`Reference loaded (${bmp.width} x ${bmp.height}, turned ${deg}°). Fit exposure, then fit white balance.`);
    } catch (e) {
      setStatus('Reference failed: ' + errorText(e));
    }
  });
}

async function fitExposure() {
  await busy('Fitting exposure', async () => {
    try {
      const r = await api.fitExposure(handle);
      await syncEdits();
      setStatus(`Exposure ${r.exposureOffset.toFixed(3)} stops, mean ΔE ${r.meanDeltaE.toFixed(2)} against the reference.`);
      await refresh(true);
    } catch (e) { setStatus('Exposure fit failed: ' + errorText(e)); }
  });
}

async function fitWhiteBalance() {
  await busy('Fitting white balance', async () => {
    try {
      const r = await api.fitWhiteBalance(handle);
      await syncEdits();
      setStatus(`White balance red ${r.redGain.toFixed(3)}, blue ${r.blueGain.toFixed(3)}, mean ΔE ${r.meanDeltaE.toFixed(2)}.`);
      await refresh(true);
    } catch (e) { setStatus('White-balance fit failed: ' + errorText(e)); }
  });
}

async function loadDcp() {
  const path = await api.openDcp();
  if (!path) return;
  await busy('Loading profile', async () => {
    try {
      await api.loadDcp(handle, path);
      hasBaseProfile = true;
      $('#dcpPath').value = path;
      setStatus('Using the .dcp profile. Fits use the file\'s own profile, so they are off while it is loaded.');
      controls();
      await refresh(false);
    } catch (e) { setStatus('Profile load failed: ' + errorText(e)); }
  });
}

async function clearDcp() {
  await busy('Clearing profile', async () => {
    try {
      await api.clearDcp(handle);
      hasBaseProfile = false;
      $('#dcpPath').value = '';
      setStatus('Using the file\'s own profile.');
      controls();
      await refresh(false);
    } catch (e) { setStatus('Clear failed: ' + errorText(e)); }
  });
}

async function save(kind) {
  const names = { 0: ['profile.dcp', [{ name: 'DCP', extensions: ['dcp'] }]],
                  1: ['edits.json', [{ name: 'JSON', extensions: ['json'] }]],
                  2: ['tuned.dng', [{ name: 'DNG', extensions: ['dng'] }]] };
  const [name, filters] = names[kind];
  const path = await api.saveFile(name, filters);
  if (!path) return;
  await busy('Saving', async () => {
    try {
      await api.exportFile(handle, kind, path);
      setStatus('Saved ' + path);
    } catch (e) { setStatus('Save failed: ' + errorText(e)); }
  });
}

// Probe: the picture is letterboxed inside each pane (object-fit: contain). Find where the click falls on the
// picture, then convert to full-resolution pixels.
function clickToPixel(img, ev) {
  const box = img.getBoundingClientRect();
  const natW = img.naturalWidth, natH = img.naturalHeight;
  if (!natW || !natH) return null;
  const fit = Math.min(box.width / natW, box.height / natH);
  const offX = (box.width - natW * fit) / 2, offY = (box.height - natH * fit) / 2;
  const px = (ev.clientX - box.left - offX) / fit;
  const py = (ev.clientY - box.top - offY) / fit;
  if (px < 0 || py < 0 || px >= natW || py >= natH) return null;
  const s = scale();
  return { x: Math.min(width - 1, Math.floor(px * s)), y: Math.min(height - 1, Math.floor(py * s)) };
}

// Wiring
$('#openDng').onclick = openDng;
$('#loadRef').onclick = chooseReference;
$('#refDeg').onchange = () => { if (refFile && handle !== null) loadReference(refFile); };
$('#fitExp').onclick = fitExposure;
$('#fitWb').onclick = fitWhiteBalance;
$('#loadDcp').onclick = loadDcp;
$('#clearDcp').onclick = clearDcp;
$('#expDcp').onclick = () => save(0);
$('#expJson').onclick = () => save(1);
$('#expDng').onclick = () => save(2);
$('#scale').onchange = () => refresh(false);

$('#exp').oninput = () => { edits.exposureOffset = parseFloat($('#exp').value); showEdits(); pushEdits(); };
$('#rg').oninput = () => { edits.redGain = parseFloat($('#rg').value); showEdits(); pushEdits(); };
$('#bg').oninput = () => { edits.blueGain = parseFloat($('#bg').value); showEdits(); pushEdits(); };
$('#reset').onclick = () => { edits = { exposureOffset: 0, redGain: 1, blueGain: 1 }; showEdits(); pushEdits(); };

document.querySelectorAll('.pane img').forEach((img) => img.addEventListener('click', async (ev) => {
  if (handle === null) return;
  const pt = clickToPixel(img, ev);
  if (!pt) return;
  try {
    const p = await api.probe(handle, pt.x, pt.y);
    $('#probe').textContent = `(${pt.x}, ${pt.y})   original ${p.original.join(', ')}   modified ${p.modified.join(', ')}`;
  } catch (e) { $('#probe').textContent = 'Probe failed: ' + errorText(e); }
}));

showEdits();
controls();
