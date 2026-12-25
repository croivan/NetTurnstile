// Blocks of apps, addresses and countries, with real Windows Firewall rules and real traffic from a copy of curl.
// Starts without a country list and downloads one. Removes only the blocks it created itself.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { args, connect, checks, firewall, testApp, sleep } from './lib.mjs';

const page = await connect();
const { js, until, click, clickEl, rightClickEl, set, text, menuLabels, menuItem, dialogOpen } = page;
const { test, finish } = checks(page);

const reach = (url, ...more) => spawnSync(args.curl, ['-s', '-o', 'NUL', '--max-time', '6', ...more, url]).status === 0;
const now = () => Math.floor(Date.now() / 1000);

const ICELAND = 'https://www.hi.is/', ELSEWHERE = 'https://example.com/', SLOW = 'https://speed.cloudflare.com/__down?bytes=400000';
// Keeps the test program talking to a host in Iceland and one elsewhere. After the page from Iceland the same process
// fetches something slowed down on purpose: a program that exits within milliseconds is gone before Windows can say which one it was.
const noise = setInterval(() => spawn(args.curl, ['-s', '--limit-rate', '20k', '--max-time', '6', '-o', 'NUL', ICELAND, '-o', 'NUL', SLOW], { stdio: 'ignore' }).on('error', () => {}), 2500);
const landRow = name => `[...document.querySelectorAll('#landRows tr')].find(tr => tr.querySelector('.nm').textContent === ${JSON.stringify(name)})`;
const ruleRow = part => `[...document.querySelectorAll('#ruleRows tr')].find(tr => tr.textContent.includes(${JSON.stringify(part)}))`;
const rule = (kind, value) => `st.rules.find(r => r.kind === ${JSON.stringify(kind)} && r.value.toLowerCase().endsWith(${JSON.stringify(value.toLowerCase())}))`;
/** Confirms the open dialog, with a duration in minutes when one is given, and returns its title. */
const confirm = async minutes => {
  await dialogOpen();
  if (minutes != null) await set('dtime', minutes);
  const title = await text('dh');
  await click('#yes');
  return title;
};

await test('without the country list: Settings and the Countries view say so', async () => {
  if (await js('st.cfg.countryData')) throw new Error('list already there');
  await click('#tSet');
  const info = await text('geoInfo'), b = await text('geoUpdate');
  if (!info.startsWith('Not installed') || b !== 'Download') throw new Error(info + ' / ' + b);
  await click('#tLive');
  await click('#view [data-v=countries]');
  const empty = await until('message', `!document.getElementById('wait').hidden && document.getElementById('wait').textContent`, 5);
  await click('#view [data-v=apps]');
  if (!empty.includes('isn’t installed')) throw new Error(empty);
  return empty;
});

await test('Settings: Download fetches the country list', async () => {
  await click('#tSet');
  await click('#geoUpdate');
  const busy = await text('geoUpdate'), off = await js(`document.getElementById('geoUpdate').disabled`);
  if (busy !== 'Downloading…' || !off) throw new Error(`button: ${busy} disabled=${off}`);
  const date = await until('list', 'st.cfg.countryData', 180);
  const file = join(args.data, 'countries.csv.gz');
  if (!existsSync(file) || statSync(file).size < 1e6) throw new Error('file missing or small');
  const info = await text('geoInfo'), b = await text('geoUpdate');
  if (!info.includes('From ') || b !== 'Update') throw new Error(info + ' / ' + b);
  return `${date}, ${(statSync(file).size / 1e6).toFixed(1)} MB, toast: ${await text('msg')}`;
});

await test('connections show their country', async () => {
  await click('#tLive');
  await until('the test app', `!!${testApp}`, 40);
  await set('q', 'nt-curl-test');
  await sleep(300);
  await click('#rows tr.app');
  await until('connections', `document.querySelectorAll('#rows tr.conn').length > 0`, 20);
  const subs = await until('a connection in Iceland', `(() => { const s = [...document.querySelectorAll('#rows tr.conn .sub')].map(e => e.textContent); return s.some(t => t.startsWith('Iceland')) && s; })()`, 30);
  return subs.slice(0, 3).join('  /  ');
});

await test('a connection’s menu offers to block its country; Cancel blocks nothing', async () => {
  const conn = `[...document.querySelectorAll('#rows tr.conn')].find(tr => tr.querySelector('.sub').textContent.startsWith('Iceland'))`;
  await rightClickEl(conn);
  const labels = await menuLabels();
  if (!labels.includes('Block Iceland…')) throw new Error(labels.join(', '));
  await menuItem('Block Iceland…');
  await dialogOpen();
  const title = await text('dh'), timed = !(await js(`document.getElementById('dfor').hidden`));
  await click('#no');
  await sleep(400);
  if (title !== 'Block Iceland?' || !timed) throw new Error(`${title} timed=${timed}`);
  if (await js('st.rules.length')) throw new Error('something was blocked');
  await click('#rows tr.app');
  await set('q', '');
  return labels.join(', ');
});

await test('Countries view lists Iceland with the app that talks to it', async () => {
  await click('#view [data-v=countries]');
  await until('countries', 'st.lands.length > 0', 10);
  await until('Iceland row', `!!${landRow('Iceland')}`, 20);
  const apps = await js(`${landRow('Iceland')}.querySelector('.apps-in').textContent`);
  if (!apps.includes('The curl executable')) throw new Error('apps: ' + apps);
  const ph = await js(`document.getElementById('q').placeholder`);
  if (ph !== 'Search countries (Ctrl+F)') throw new Error(ph);
  const count = await text('count');
  if (!/^\d+ countr(y|ies)$/.test(count)) throw new Error(count);
  const code = await js(`${landRow('Iceland')}.querySelector('.code').textContent`);
  if (code !== 'IS') throw new Error(code);
  return `${count}; Iceland: ${apps}`;
});

await test('Local network cannot be blocked as a country', async () => {
  if (!await js(`!!${landRow('Local network')}`)) return 'no local connections right now, skipped';
  if (!await js(`${landRow('Local network')}.querySelector('.acts button').disabled`)) throw new Error('Block is enabled');
  return 'Block is disabled';
});

await test('Countries: sort by name both ways, then by connections', async () => {
  const names = () => js(`[...document.querySelectorAll('#landRows .nm')].map(e => e.textContent)`);
  const sorted = (a, desc) => a.every((x, i) => !i || (desc ? a[i - 1].localeCompare(x, 'en') >= 0 : a[i - 1].localeCompare(x, 'en') <= 0));
  await click('#lands th[data-k=name] button');
  const up = await names();
  if (!sorted(up, false)) throw new Error('asc: ' + up.join());
  await click('#lands th[data-k=name] button');
  const down = await names();
  if (!sorted(down, true)) throw new Error('desc: ' + down.join());
  await click('#lands th[data-k=conns] button');
  const c = await js(`[...document.querySelectorAll('#landRows tr')].map(tr => +tr.children[4].textContent || 0)`);
  if (!c.every((x, i) => !i || c[i - 1] >= x)) throw new Error('conns: ' + c.join());
  return `${up.length} rows; A–Z starts with ${up[0]}; by connections ${c.slice(0, 4).join(', ')}`;
});

await test('Countries: search', async () => {
  await set('q', 'icel');
  await sleep(300);
  const n = await js(`[...document.querySelectorAll('#landRows .nm')].map(e => e.textContent)`), count = await text('count');
  await set('q', 'zzzz');
  await sleep(300);
  const none = await js(`!document.getElementById('wait').hidden && document.getElementById('wait').textContent`);
  await set('q', '');
  await sleep(200);
  if (n.join() !== 'Iceland' || !/^1 of \d+$/.test(count) || !String(none).includes('No countries match')) throw new Error(`${n.join()} / ${count} / ${none}`);
  return `${count}; ${none}`;
});

let icelandId;
await test('block Iceland for 1 hour', async () => {
  const v6 = reach(ICELAND, '-6'); // not every network has IPv6
  if (!reach(ICELAND, '-4')) throw new Error('the test host is not reachable before blocking');
  await clickEl(`${landRow('Iceland')}.querySelector('.acts button')`);
  await dialogOpen();
  const body = await text('dp');
  const title = await confirm(60);
  const r = await until('rule', rule('country', 'IS'), 30);
  icelandId = r.id;
  const left = r.until - now();
  if (!(left > 3500 && left <= 3600)) throw new Error('until is ' + left + ' s away');
  const toast = await text('msg');
  if (!toast.startsWith('Blocked until ')) throw new Error('toast: ' + toast);
  const rules = firewall.rules(r.id);
  if (rules.length !== 2 || !rules.every(x => x.endsWith(`|country@${r.until}>IS>Iceland`))) throw new Error('firewall: ' + rules.join(' ; '));
  const has = firewall.run(`((Get-NetFirewallRule -DisplayName 'NetTurnstile-${r.id}-out' | Get-NetFirewallAddressFilter).RemoteAddress -contains '130.208.0.0-130.208.255.255')`);
  if (has !== 'True') throw new Error('range missing in the rule: ' + has);
  await sleep(1500);
  if (reach(ICELAND, '-4')) throw new Error('IPv4 still reaches Iceland');
  if (v6 && reach(ICELAND, '-6')) throw new Error('IPv6 still reaches Iceland');
  if (!reach(ELSEWHERE)) throw new Error('other countries are cut off too');
  const badge = await js(`${landRow('Iceland')}.querySelector('.badge').textContent`), btn = await js(`${landRow('Iceland')}.querySelector('.acts button').textContent`);
  if (!/^Blocked until \d\d:\d\d$/.test(badge) || btn !== 'Unblock') throw new Error(`${badge} / ${btn}`);
  if (!body.includes('connected there right now') || !body.includes('The curl executable')) throw new Error('dialog text: ' + body);
  return `${title} → ${toast}; ${badge}; Iceland unreachable over IPv4${v6 ? ' and IPv6' : ' (no IPv6 here)'}, ${ELSEWHERE} fine`;
});

await test('Countries: filter Blocked', async () => {
  await click('#filter [data-v=blocked]');
  const n = await js(`[...document.querySelectorAll('#landRows .nm')].map(e => e.textContent)`);
  await click('#filter [data-v=all]');
  if (n.join() !== 'Iceland') throw new Error(n.join());
  return n.join();
});

await test('Blocked tab shows the country, its type and when it ends', async () => {
  await click('#tRules');
  const cells = await js(`[...${ruleRow('Iceland')}.children].map(td => td.textContent)`), pill = await text('ruleCount');
  if (cells[0] !== 'Iceland' || cells[1] !== 'Country' || !/^In (59|60) min$/.test(cells[2]) || pill !== '1') throw new Error(cells.join(' | ') + ' pill ' + pill);
  return cells.slice(0, 3).join(' | ');
});

await test('updating the list renews the country block and keeps its end time', async () => {
  const before = await js(rule('country', 'IS'));
  await click('#tSet');
  await click('#geoUpdate');
  const after = await until('renewed rule', `(() => { const r = ${rule('country', 'IS')}; return r && r.id !== ${JSON.stringify(before.id)} && !st.updatingGeo && r; })()`, 180);
  icelandId = after.id;
  const toast = await text('msg');
  if (after.until !== before.until) throw new Error(`until changed ${before.until} → ${after.until}`);
  if (firewall.rules(before.id).length) throw new Error('old rules left');
  if (firewall.rules(after.id).length !== 2) throw new Error('new rules: ' + firewall.rules(after.id).length);
  if (reach(ICELAND, '-4')) throw new Error('Iceland reachable after the update');
  return toast;
});

await test('unblock Iceland from the Blocked tab', async () => {
  await click('#tRules');
  await clickEl(`${ruleRow('Iceland')}.querySelector('button')`);
  await until('no rules', 'st.rules.length === 0', 15);
  if (firewall.rules(icelandId).length) throw new Error('firewall rules left');
  await sleep(1500);
  if (!reach(ICELAND, '-4')) throw new Error('Iceland still unreachable');
  return 'reachable again';
});

await test('block an app for 4 hours from its menu', async () => {
  await click('#tLive');
  await click('#view [data-v=apps]');
  await set('q', 'nt-curl-test');
  await sleep(400);
  await click('#rows tr.app .more');
  if (!await menuItem('Block…')) throw new Error('no Block… item');
  await confirm(240);
  const r = await until('rule', rule('app', 'nt-curl-test.exe'), 10), left = r.until - now();
  if (!(left > 14300 && left <= 14400)) throw new Error('until is ' + left + ' s away');
  const rules = firewall.rules(r.id);
  if (rules.length !== 2 || !rules.every(x => x.includes(`|app@${r.until}>`))) throw new Error(rules.join(' ; '));
  const badge = await js(`document.querySelector('#rows tr.app .badge').textContent`);
  if (!/^Blocked until \d\d:\d\d$/.test(badge)) throw new Error(badge);
  if (reach(ELSEWHERE)) throw new Error('program still online');
  await click('#tRules');
  const ends = await js(`${ruleRow('nt-curl-test')}.children[2].textContent`);
  if (!/^\d\d:\d\d$/.test(ends)) throw new Error('Ends: ' + ends);
  await clickEl(`${ruleRow('nt-curl-test')}.querySelector('button')`);
  await until('no rules', 'st.rules.length === 0', 10);
  await sleep(800);
  if (!reach(ELSEWHERE)) throw new Error('still offline after Unblock');
  return `${badge}; Ends ${ends}; online again after Unblock`;
});

await test('a block without a duration still has no end', async () => {
  await click('#tLive');
  await click('#rows tr.app .acts button');
  await confirm(null);
  const r = await until('rule', rule('app', 'nt-curl-test.exe'), 10);
  if (r.until != null) throw new Error('until: ' + r.until);
  const rules = firewall.rules(r.id);
  if (!rules.every(x => x.includes('|app>'))) throw new Error(rules.join(' ; '));
  const badge = await js(`document.querySelector('#rows tr.app .badge').textContent`);
  await click('#tRules');
  const ends = await js(`${ruleRow('nt-curl-test')}.children[2].textContent`);
  await click('#tLive');
  await click('#rows tr.app .acts button');
  await until('no rules', 'st.rules.length === 0', 10);
  await set('q', '');
  if (badge !== 'Blocked' || ends !== 'When you unblock it') throw new Error(`${badge} / ${ends}`);
  return `${badge}; Ends: ${ends}`;
});

await test('an address that is not one is refused with a reason', async () => {
  await click('#tRules');
  await set('ip', '203.0.113'); // Windows would read this as 203.0.0.113
  await click('#ipForm button');
  await confirm(null);
  const toast = await until('a message', `document.getElementById('msg').textContent.includes('valid IP address') && document.getElementById('msg').textContent`, 10);
  if (await js('st.rules.length') || firewall.count()) throw new Error('a rule was made');
  return toast;
});

await test('block an address for 1 hour from the Blocked tab', async () => {
  await click('#tRules');
  await set('ip', '203.0.113.9');
  await click('#ipForm button');
  const title = await confirm(60);
  const r = await until('rule', rule('ip', '203.0.113.9'), 10), left = r.until - now();
  if (!(left > 3500 && left <= 3600)) throw new Error('until ' + left);
  const cells = await js(`[...${ruleRow('203.0.113.9')}.children].map(td => td.textContent)`);
  if (cells[1] !== 'Address' || !/^In (59|60) min$/.test(cells[2])) throw new Error(cells.join(' | '));
  return `${title} → ${cells.slice(0, 3).join(' | ')}`;
});

await test('a block whose time is up is removed by itself', async () => {
  // A rule that ends in 25 seconds, made behind the app's back the way the app makes them.
  const end = now() + 25;
  firewall.run(`$p = New-Object -ComObject HNetCfg.FwPolicy2; foreach ($d in @(2,'out'),@(1,'in')) { $x = New-Object -ComObject HNetCfg.FWRule; $x.Name = "NetTurnstile-expiretest01-$($d[1])"; $x.Description = 'ip@${end}>203.0.113.200>203.0.113.200'; $x.Grouping = 'NetTurnstile'; $x.Direction = $d[0]; $x.Action = 0; $x.Profiles = 2147483647; $x.RemoteAddresses = '203.0.113.200'; $x.Enabled = $true; $p.Rules.Add($x) }`);
  if (firewall.rules('expiretest01').length !== 2) throw new Error('could not create the test rule');
  // The app re-reads the firewall after any change of its own; unblocking the address from the previous test is one.
  await clickEl(`${ruleRow('203.0.113.9')}.querySelector('button')`);
  await until('the app sees the rule', `st.rules.some(r => r.id === 'expiretest01' && r.until === ${end})`, 10);
  const shown = await js(`${ruleRow('203.0.113.200')}.children[2].textContent`);
  await until('the rule to go', `!st.rules.some(r => r.id === 'expiretest01')`, 45);
  const late = now() - end, toast = await text('msg');
  if (firewall.rules('expiretest01').length) throw new Error('firewall rules left');
  if (toast !== 'Block ended: 203.0.113.200') throw new Error('toast: ' + toast);
  if (late < 0 || late > 8) throw new Error(`removed ${late} s after its end`);
  return `shown as “${shown}”, removed ${late} s after its end; ${toast}`;
});

await test('nothing of the test is left behind', async () => {
  const n = await js('st.rules.length'), f = firewall.count();
  if (n || f) throw new Error(`rules in app ${n}, in firewall ${f}`);
  return 'no rules in the app, none in the firewall group';
});

clearInterval(noise);
await finish();
