// Self-test: drives the real window through its buttons, with the file dialogs answered from environment
// variables. Run with PCN_SELFTEST=1 PCN_TEST_DNG, PCN_TEST_JPG and PCN_TEST_OUT set (see package.json).
// Prints each step's result and exits 0 when every step passes, 1 otherwise.
const { dialog } = require('electron');

function stubDialogs() {
  const pick = (ext) => {
    if (ext === 'dng') return process.env.PCN_TEST_DNG;
    if (ext === 'jpg' || ext === 'jpeg') return process.env.PCN_TEST_JPG;
    return null;
  };
  dialog.showOpenDialog = async (opts) => {
    const ext = opts.filters[0].extensions[0];
    return { canceled: false, filePaths: [pick(ext)] };
  };
  dialog.showSaveDialog = async () => ({ canceled: false, filePath: process.env.PCN_TEST_OUT });
}

async function run(win) {
  const results = [];
  const step = (name, ok, detail) => {
    results.push(ok);
    console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${detail ? ' | ' + detail : ''}`);
  };
  const js = (code) => win.webContents.executeJavaScript(code);
  const waitFor = async (expr, ms) => {
    const end = Date.now() + ms;
    while (Date.now() < end) {
      if (await js(expr)) return true;
      await new Promise((r) => setTimeout(r, 500));
    }
    return false;
  };
  const status = () => js("document.querySelector('#status').textContent");

  try {
    await waitFor("document.readyState === 'complete'", 10000);
    stubDialogs();

    await js("document.querySelector('#openDng').click()");
    const opened = await waitFor("document.querySelector('#status').textContent.startsWith('Opened')", 60000);
    step('open DNG', opened, await status());
    if (!opened) return results;

    await js("document.querySelector('#loadRef').click()");
    const refOk = await waitFor("document.querySelector('#status').textContent.startsWith('Reference loaded')", 60000);
    step('load reference (turned)', refOk, await status());
    if (!refOk) return results;

    // The dropdown must reload the reference at once, not only on the next Load.
    await js("(() => { const s = document.querySelector('#refDeg'); s.value = '270'; s.dispatchEvent(new Event('change')); })()");
    const turned270 = await waitFor("document.querySelector('#status').textContent.includes('turned 270')", 60000);
    step('rotation 270 reloads reference', turned270, await status());
    await js("(() => { const s = document.querySelector('#refDeg'); s.value = '90'; s.dispatchEvent(new Event('change')); })()");
    const turned90 = await waitFor("document.querySelector('#status').textContent.includes('turned 90')", 60000);
    step('rotation 90 reloads reference', turned90, await status());
    if (!turned90) return results;

    await waitFor("!document.querySelector('#fitExp').disabled", 60000);
    await js("document.querySelector('#fitExp').click()");
    const expOk = await waitFor("document.querySelector('#status').textContent.startsWith('Exposure ')", 300000);
    const expStatus = await status();
    step('exposure fit', expOk, expStatus);

    await waitFor("!document.querySelector('#fitWb').disabled", 60000);
    await js("document.querySelector('#fitWb').click()");
    const wbOk = await waitFor("document.querySelector('#status').textContent.startsWith('White balance')", 300000);
    const wbStatus = await status();
    step('white-balance fit', wbOk, wbStatus);

    await js("(() => { const r = document.querySelector('#imgMod').getBoundingClientRect(); " +
             "document.querySelector('#imgMod').dispatchEvent(new MouseEvent('click', { clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, bubbles: true })); })()");
    const probed = await waitFor("document.querySelector('#probe').textContent.startsWith('(')", 30000);
    step('probe', probed, await js("document.querySelector('#probe').textContent"));

    await js("document.querySelector('#expDng').click()");
    const saved = await waitFor("document.querySelector('#status').textContent.startsWith('Saved')", 300000);
    step('save DNG', saved, await status());
  } catch (e) {
    step('exception', false, e.message);
  }
  return results;
}

module.exports = { run };
