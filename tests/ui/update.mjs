// The check for new versions. A server in this script answers in place of GitHub
// (run.ps1 points the app at it with NETTURNSTILE_UPDATE_URL), except in the phase "real".
import { createServer } from 'node:http';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { args, connect, checks, sleep } from './lib.mjs';

const phase = args.phase;
let answer = { status: 200, body: JSON.stringify({ tag_name: 'v9.9.9' }) };
const requests = [];
const server = createServer((req, res) => {
  requests.push({ url: req.url, agent: req.headers['user-agent'] });
  res.writeHead(answer.status, { 'content-type': 'application/json' });
  res.end(answer.body);
});
await new Promise(ok => server.listen(9444, '127.0.0.1', ok));
const reply = (status, body) => { answer = { status, body: typeof body === 'string' ? body : JSON.stringify(body) }; };

const page = await connect();
const { js, until, click, text, hidden } = page;
const { test, finish } = checks(page);
const saved = () => JSON.parse(readFileSync(join(args.data, 'settings.json'), 'utf8'));
const version = await js('st.cfg.version');

/** Presses Check now and returns the message shown once the answer is in. */
async function checkNow() {
  await js(`document.getElementById('msg').textContent = ''`);
  const before = requests.length;
  await click('#checkUpdate');
  await until('an answer', `!st.checkingUpdate && document.getElementById('msg').textContent`, 30);
  if (requests.length !== before + 1) throw new Error(`requests sent: ${requests.length - before}`);
  return text('msg');
}

if (phase === 'main') {
  await test('checks by itself shortly after starting and shows the new version', async () => {
    if (await js('st.cfg.update')) throw new Error('a version was shown before any check');
    await until('new version', `st.cfg.update === '9.9.9'`, 50);
    const r = requests[0];
    if (requests.length !== 1 || r.url !== '/latest' || !/^NetTurnstile/.test(r.agent)) throw new Error(JSON.stringify(requests));
    const label = await text('upd');
    if (await hidden('upd') || label !== 'Version 9.9.9 is available') throw new Error('button: ' + label);
    const s = saved();
    if (s.UpdateSeen !== '9.9.9' || s.UpdateNotified !== '9.9.9' || !s.UpdateChecked) throw new Error(JSON.stringify(s));
    return `1 request as “${r.agent}”; “${label}”; notification recorded for 9.9.9`;
  });
  await test('Settings shows both versions and a way to get the new one', async () => {
    await click('#tSet');
    const info = await text('verInfo');
    if (info !== `Version 9.9.9 is available. You have ${version}.` || await hidden('getUpdate') || !await js(`document.getElementById('s_checkUpdates').checked`)) throw new Error(info);
    return info;
  });
  await test('Check now: same version as installed', async () => {
    reply(200, { tag_name: 'v' + version });
    const toast = await checkNow(), info = await text('verInfo');
    if (toast !== 'You have the latest version' || !await hidden('upd') || !await hidden('getUpdate') || !info.startsWith(`You have ${version}, the latest version. Checked `)) throw new Error(`${toast} / ${info}`);
    return `${toast}; ${info}`;
  });
  const nothingNew = async () => { const t = await checkNow(); if (t !== 'You have the latest version' || !await hidden('upd')) throw new Error(t); return t; };
  await test('Check now: an older version is not offered', () => { reply(200, { tag_name: 'v0.1.0' }); return nothingNew(); });
  await test('Check now: nothing published yet', () => { reply(404, { message: 'Not Found' }); return nothingNew(); });
  await test('Check now: a tag that is not a version is ignored', () => { reply(200, { tag_name: 'nightly' }); return nothingNew(); });
  await test('Check now: a newer version', async () => {
    reply(200, { tag_name: 'v9.9.9' });
    const t = await checkNow();
    if (t !== 'Version 9.9.9 is available' || await hidden('upd')) throw new Error(t);
    return t;
  });
  await test('Check now: server error says so and keeps what was known', async () => {
    reply(500, 'oops');
    const t = await checkNow(), b = await text('checkUpdate');
    if (!t.startsWith('Couldn’t check for a new version') || b !== 'Check now' || await hidden('upd') || saved().UpdateSeen !== '9.9.9') throw new Error(`${t} / ${b}`);
    return t;
  });
  const failure = async () => { const t = await checkNow(); if (!t.startsWith('Couldn’t check for a new version')) throw new Error(t); return t; };
  await test('Check now: an answer that is not JSON says so too', () => { reply(200, '<html>'); return failure(); });
  await test('Check now: no tag in the answer', () => { reply(200, { name: 'x' }); return failure(); });
  await test('the button opens the download page without an error', async () => {
    await js(`document.getElementById('msg').textContent = ''`);
    await click('#upd'); // opens the releases page in the default browser
    await sleep(2500);
    const t = await text('msg');
    if (t) throw new Error('message: ' + t);
    return 'no error shown';
  });
  await test('the switch is saved', async () => {
    await click('#s_checkUpdates');
    await until('saved', `st.cfg.checkUpdates === false`, 5);
    if (saved().CheckUpdates !== false) throw new Error('not saved');
    return 'CheckUpdates: false';
  });
} else if (phase === 'real') {
  // No stand-in: the copy asks GitHub itself.
  await test('asks the real GitHub and copes with its answer', async () => {
    await click('#tSet');
    await js(`document.getElementById('msg').textContent = ''`);
    await click('#checkUpdate');
    await until('an answer', `!st.checkingUpdate && document.getElementById('msg').textContent`, 40);
    const t = await text('msg'), info = await text('verInfo');
    if (requests.length || !/^(You have the latest version|Version \d+(\.\d+)+ is available)$/.test(t) || !saved().UpdateChecked) throw new Error(`${t} / ${info} / local requests ${requests.length}`);
    return `${t}; ${info}`;
  });
} else {
  // Later starts: what happens in the first 35 seconds, given what run.ps1 wrote into settings.json:
  // the check switched off, done an hour ago ("recent"), or done two days ago ("old").
  await test(`start with the check ${phase}`, async () => {
    const shown = await js('st.cfg.update');
    await sleep(35000);
    const want = { off: 0, recent: 0, old: 1 }[phase];
    if (requests.length !== want) throw new Error(`requests: ${requests.length}, expected ${want}`);
    if (phase !== 'old' && (shown !== '9.9.9' || await hidden('upd'))) throw new Error('the version found earlier is not shown: ' + shown);
    return `${requests.length} request(s) in 35 s; version shown at start: ${shown}`;
  });
}
server.close();
await finish();
