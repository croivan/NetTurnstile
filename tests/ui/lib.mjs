// Shared by the UI tests. They drive the window of a Debug build through its DevTools port
// (a Debug build opens one when NETTURNSTILE_DEBUG_PORT is set) with real mouse and key events.
// Needs Node 22 or newer, and nothing from npm.
import { spawnSync } from 'node:child_process';
import { parseArgs } from 'node:util';
import { setTimeout as sleep } from 'node:timers/promises';

export { sleep };

/** --port, --data, --curl and --phase, as run.ps1 passes them. */
export const args = parseArgs({ options: { port: { type: 'string' }, data: { type: 'string' }, curl: { type: 'string' }, phase: { type: 'string', default: 'main' } } }).values;

/** Connects to the window and waits until its page has its settings. */
export async function connect() {
  const targets = await (await fetch(`http://127.0.0.1:${args.port}/json`)).json();
  const ws = new WebSocket(targets.find(t => t.type === 'page').webSocketDebuggerUrl);
  await new Promise((ok, fail) => { ws.onopen = ok; ws.onerror = fail; });
  let seq = 0;
  const pending = new Map(), errors = [];
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text);
    pending.get(m.id)?.(m);
    pending.delete(m.id);
  };
  const cdp = (method, params = {}) => new Promise(res => { pending.set(++seq, res); ws.send(JSON.stringify({ id: seq, method, params })); })
    .then(m => { if (m.error) throw new Error(`${method}: ${m.error.message}`); return m.result; });
  await cdp('Runtime.enable');

  /** Evaluates an expression in the page and returns its value. */
  async function js(expression) {
    const r = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text);
    return r.result.value;
  }

  /** Waits until an expression is truthy and returns its value. */
  async function until(what, expression, seconds = 15) {
    for (let i = 0; i < seconds * 5; i++) { const v = await js(expression); if (v) return v; await sleep(200); }
    throw new Error('timed out waiting for: ' + what);
  }

  async function mouse(expression, button, fromLeft) {
    const p = await js(`(() => { const e = ${expression}; if (!e || e.hidden) return null; e.scrollIntoView({ block: 'center' }); const r = e.getBoundingClientRect(); return { x: ${fromLeft ? `r.left + ${fromLeft}` : 'r.left + r.width / 2'}, y: r.top + r.height / 2 }; })()`);
    if (!p) throw new Error('no visible element: ' + expression);
    await cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', ...p });
    await cdp('Input.dispatchMouseEvent', { type: 'mousePressed', ...p, button, clickCount: 1 });
    await cdp('Input.dispatchMouseEvent', { type: 'mouseReleased', ...p, button, clickCount: 1 });
    await sleep(200);
  }

  const page = {
    js, until, errors,
    /** Clicks the element an expression returns. */
    clickEl: expression => mouse(expression, 'left'),
    rightClickEl: expression => mouse(expression, 'right', 60),
    click: selector => mouse(`document.querySelector(${JSON.stringify(selector)})`, 'left'),
    /** Puts a value into a field the way typing or choosing would. */
    set: (id, value) => js(`(() => { const e = document.getElementById(${JSON.stringify(id)}); e.value = ${JSON.stringify(String(value))}; e.dispatchEvent(new Event(e.tagName === 'SELECT' || e.type === 'number' ? 'change' : 'input', { bubbles: true })); })()`),
    text: id => js(`document.getElementById(${JSON.stringify(id)}).textContent`),
    hidden: id => js(`document.getElementById(${JSON.stringify(id)}).hidden`),
    menuLabels: () => js(`[...document.querySelectorAll('.menu button')].map(b => b.textContent)`),
    menuItem: label => js(`(() => { const b = [...document.querySelectorAll('.menu button')].find(b => b.textContent === ${JSON.stringify(label)}); if (!b) return false; b.click(); return true; })()`),
    key: async k => {
      await cdp('Input.dispatchKeyEvent', { type: 'keyDown', key: k, code: k, windowsVirtualKeyCode: k === 'Escape' ? 27 : 13 });
      await cdp('Input.dispatchKeyEvent', { type: 'keyUp', key: k, code: k });
    },
    dialogOpen: () => until('dialog', `document.getElementById('dlg').open`, 5),
    close: () => ws.close(),
  };
  await until('the page', `typeof st !== 'undefined' && !!st.cfg`, 30);
  return page;
}

/** Runs named checks one after another and reports each on a line of its own. */
export function checks(page) {
  let passed = 0, failed = 0;
  async function test(name, run) {
    try {
      const note = await run();
      passed++;
      console.log(`PASS  ${name}${note ? '  — ' + note : ''}`);
    } catch (e) {
      failed++;
      console.log(`FAIL  ${name}  — ${e.message.split('\n')[0]}`);
      await page.js(`document.getElementById('dlg').open && document.getElementById('dlg').close()`).catch(() => {}); // an open dialog would be in the way of the next check
    }
  }
  /** Ends the run: the page must not have thrown anything, and the exit code says whether all passed. */
  async function finish() {
    await test('no script errors', async () => { if (page.errors.length) throw new Error(page.errors.join(' | ')); });
    console.log(`${passed} passed, ${failed} failed`);
    page.close();
    process.exit(failed ? 1 : 0);
  }
  return { test, finish };
}

const ps = script => spawnSync('powershell.exe', ['-NoProfile', '-Command', script], { encoding: 'utf8' }).stdout.trim();

/** Windows Firewall as it is, not as the app reports it. */
export const firewall = {
  run: ps,
  /** Name and description of the rules of one block. */
  rules: id => ps(`Get-NetFirewallRule -Group NetTurnstile -ErrorAction SilentlyContinue | Where-Object DisplayName -like 'NetTurnstile-${id}-*' | ForEach-Object { $_.DisplayName + '|' + $_.Description }`).split(/\r?\n/).filter(Boolean),
  /** How many rules the app's group holds. run.ps1 sets the user's own blocks aside first, so these are the test's. */
  count: () => +ps(`@(Get-NetFirewallRule -Group NetTurnstile -ErrorAction SilentlyContinue).Count`),
};

/** The app in the page's list that the test's own copy of curl shows up as. */
export const testApp = `st.apps.find(a => a.path.toLowerCase().endsWith('nt-curl-test.exe'))`;
