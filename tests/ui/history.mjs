// Connection history, with real traffic from a copy of curl. Creates no firewall rules.
// Phase "main" fills and uses the history; phase "restart" runs after the app was closed and started again.
import { spawn } from 'node:child_process';
import { readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { args, connect, checks, firewall, testApp, sleep } from './lib.mjs';

const page = await connect();
const { js, until, click, clickEl, rightClickEl, set, text, hidden, menuLabels, menuItem, key, dialogOpen } = page;
const { test, finish } = checks(page);

const connFiles = () => readdirSync(args.data).filter(f => /^conns-.*\.json$/.test(f));
const stamp = d => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

// The download is slowed down on purpose: a program that exits within milliseconds is gone before Windows can say which one it was.
const SITE = 'speed.cloudflare.com', URL = 'https://speed.cloudflare.com/__down?bytes=400000';
let noise = null;
const startNoise = () => noise ??= setInterval(() => spawn(args.curl, ['-s', '-o', 'NUL', '--limit-rate', '20k', '--max-time', '6', URL], { stdio: 'ignore' }).on('error', () => {}), 2500);
const stopNoise = () => { clearInterval(noise); noise = null; };

const server = name => `st.seen?.list?.find(s => s.name === ${JSON.stringify(name)})`;
const row = name => `[...document.querySelectorAll('#seenRows tr')].find(r => r.cells[0].firstChild.childNodes[0].textContent === ${JSON.stringify(name)})`;
const usageRow = `[...document.querySelectorAll('#histRows tr')].find(r => r.title.toLowerCase().endsWith('nt-curl-test.exe'))`;
const notes = join(args.data, 'history-test.json'); // what the first phase leaves for the second

if (args.phase === 'main') {
  startNoise();
  await test('the Activity menu opens the history of an app', async () => {
    await click('#tLive');
    await until('the test app', `!!${testApp}`, 40).catch(async e => { throw new Error(e.message + '; apps: ' + await js('st.apps.map(a => a.name).join("; ")')); });
    await set('q', 'nt-curl-test');
    await sleep(300);
    await rightClickEl(`document.querySelector('#rows tr.app')`);
    const labels = await menuLabels();
    if (!await menuItem('Connection history')) throw new Error('menu: ' + labels.join(' | '));
    await until('history view', `st.tab === 'usage' && !!st.seen?.list`, 10);
    const name = await text('aName');
    if (await hidden('aBar') || !await hidden('uBar') || !await hidden('uScroll') || await hidden('aCard')) throw new Error('wrong parts shown');
    return `“${name}”, period ${await js('st.seen.period')}`;
  });
  const located = !!await js('st.cfg.countryData'); // without a country list the Country column stays empty
  await test('today lists the site with country, amounts, ports, hour and time', async () => {
    const s = await until('the site', `(() => { askSeen(); return ${server(SITE)}; })()`, 30);
    const hour = new Date().getHours(), now = Math.floor(Date.now() / 1000);
    if (!(s.down > 0 && s.up > 0) || (located && !/^[A-Z]{2}$/.test(s.country)) || !s.ports.includes(443) || s.hours !== 1 << hour || Math.abs(now - s.last) > 60 || s.first > s.last) throw new Error(JSON.stringify(s));
    const cells = await until('its row', `(() => { const r = ${row(SITE)}; return r && [...r.cells].map(c => c.textContent).concat(r.querySelectorAll('.hours i.on').length, r.querySelector('.hours').title); })()`, 10);
    if (!cells[0].includes(s.ip) || !cells[0].includes('TCP 443') || (located && !cells[1]) || !/^\d\d:\d\d$/.test(cells[6]) || cells[8] !== 1) throw new Error(cells.join(' | '));
    return cells.slice(0, 7).join(' | ') + ' | ' + cells[9] + (located ? '' : ' (no country list, country not checked)');
  });
  await test('the totals keep growing by themselves', async () => {
    const before = (await js(server(SITE))).down;
    const after = await until('growth without asking', `(${server(SITE)}?.down > ${before}) && ${server(SITE)}.down`, 45);
    return `${before} → ${after} bytes`;
  });
  await test('search and sorting', async () => {
    await set('aq', 'zzz');
    const none = await text('noSeen');
    if (none !== 'No servers match “zzz”.' || !await hidden('seen')) throw new Error(none);
    await set('aq', 'CLOUDFLARE');
    if (!await js(`!!${row(SITE)}`)) throw new Error('search by name found nothing');
    await set('aq', '');
    await click('#seen th[data-k=name] button');
    const sort = await js(`document.querySelector('#seen th[data-k=name]').getAttribute('aria-sort')`);
    if (sort !== 'ascending') throw new Error(sort);
    await click('#seen th[data-k=total] button');
    return `${none}; sorted by name ${sort}`;
  });
  const id = await js(`st.seen.id`);
  await test('yesterday and the week come from the saved days', async () => {
    const y = new Date(Date.now() - 864e5), at = new Date(y.getFullYear(), y.getMonth(), y.getDate(), 23, 10).getTime() / 1000;
    writeFileSync(join(args.data, `conns-${stamp(y)}.json`), JSON.stringify({ [id]: [{ Host: 'saved.example', Ip: '203.0.113.77', Ports: [443, 0x10000 + 51820], Down: 5e6, Up: 1e6, First: at - 600, Last: at, Hours: 1 << 23 }] }));
    await click('#aPeriod [data-v=yesterday]');
    await until('yesterday', `st.seen.period === 'yesterday' && !!st.seen.list`, 10);
    const names = await js(`st.seen.list.map(s => s.name)`);
    if (names.join() !== 'saved.example') throw new Error('yesterday: ' + names);
    const cells = await js(`[...${row('saved.example')}.cells].map(c => c.textContent)`);
    if (cells[6] !== 'Yesterday 23:10' || !cells[0].includes('TCP 443, UDP 51820') || cells[4] !== '6 MB') throw new Error(cells.join(' | '));
    const sum = await text('aSum');
    await click('#aPeriod [data-v="7"]');
    await until('week', `st.seen.period === '7' && !!st.seen.list`, 10);
    const week = await js(`st.seen.list.map(s => s.name).sort()`);
    if (!week.includes('saved.example') || !week.includes(SITE)) throw new Error('week: ' + week);
    return `yesterday: ${cells.slice(0, 7).join(' | ')} (${sum}); week: ${week.join(', ')}`;
  });
  await test('a server can be blocked from here; cancelling leaves everything alone', async () => {
    await rightClickEl(row('saved.example'));
    const plain = await menuLabels();
    await key('Escape');
    await rightClickEl(row(SITE));
    const labels = await menuLabels(), want = located ? 4 : 3; // with a country known there is also "Block <country>…"
    if (plain.join('|') !== 'Block address…|Copy server name|Copy address' || labels.length !== want || (located && !/^Block .+…$/.test(labels[1]))) throw new Error(`${plain.join('|')} / ${labels.join('|')}`);
    const ip = (await js(server(SITE))).ip;
    await menuItem('Block address…');
    await dialogOpen();
    const title = await text('dh');
    if (title !== `Block ${ip}?`) throw new Error(title);
    await click('#no');
    await sleep(500);
    const rules = await js('st.rules.length'), fw = firewall.count();
    if (rules || fw) throw new Error(`rules ${rules}, firewall ${fw}`);
    return `${labels.join(' | ')}; dialog “${title}”; no rule made`;
  });
  await test('back to the overview and in again from the Usage list', async () => {
    await key('Escape');
    await until('overview', `!st.seen`, 5);
    if (await hidden('uBar') || !await hidden('aBar') || !await hidden('aCard')) throw new Error('overview not shown');
    await until('usage row', `!!${usageRow}`, 10);
    await clickEl(usageRow);
    await until('history again', `!!st.seen?.list`, 10);
    const period = await js('st.seen.period');
    await click('#aBack');
    await until('overview', `!st.seen`, 5);
    await click('#tLive');
    await click('#tUsage');
    if (await hidden('uBar')) throw new Error('overview lost after switching tabs');
    return `reopened with period ${period}`;
  });
  stopNoise();
  await sleep(7000); // the last downloads finish
  await clickEl(usageRow);
  await until('history', `!!st.seen?.list`, 10);
  const s = await until('site', server(SITE), 10);
  writeFileSync(notes, JSON.stringify({ id, down: s.down, up: s.up }));
  console.log(`noted before closing: ${s.down} down, ${s.up} up`);
} else {
  const was = JSON.parse(readFileSync(notes, 'utf8'));
  await test('today is still there after closing and starting again', async () => {
    if (!connFiles().includes(`conns-${stamp(new Date())}.json`)) throw new Error('no file for today: ' + connFiles());
    await click('#tUsage');
    await until('usage row', `!!${usageRow}`, 15);
    await clickEl(usageRow);
    const s = await until('site', server(SITE), 10);
    if (s.down !== was.down || s.up !== was.up) throw new Error(`${s.down}/${s.up}, was ${was.down}/${was.up}`);
    return `${s.down} down, ${s.up} up, as before`;
  });
  await test('switching it off asks first; Cancel keeps it on', async () => {
    await click('#tSet');
    await click('#s_keepConnections');
    await dialogOpen();
    const title = await text('dh');
    await click('#no');
    await sleep(400);
    if (title !== 'Turn off connection history?' || !await js(`document.getElementById('s_keepConnections').checked`) || !await js('st.cfg.keepConnections') || !connFiles().length) throw new Error(title);
    return title;
  });
  await test('switched off: saved days are deleted and nothing new is kept', async () => {
    await click('#s_keepConnections');
    await dialogOpen();
    await click('#yes');
    await until('off', `st.cfg.keepConnections === false`, 10);
    const toast = await text('msg');
    await sleep(500);
    if (connFiles().length) throw new Error('files left: ' + connFiles());
    startNoise();
    await sleep(9000);
    await click('#tUsage');
    await js('askSeen()');
    await sleep(800);
    const n = await js('st.seen.list.length'), none = await text('noSeen');
    if (n || !none.startsWith('Connection history is turned off')) throw new Error(`${n} / ${none}`);
    if (JSON.parse(readFileSync(join(args.data, 'settings.json'), 'utf8')).KeepConnections !== false) throw new Error('setting not saved');
    return `${toast}; “${none}”`;
  });
  await test('switched on again: it starts from nothing', async () => {
    await click('#tSet');
    await click('#s_keepConnections');
    await until('on', `st.cfg.keepConnections === true`, 10);
    await click('#tUsage');
    const s = await until('site', `(() => { askSeen(); return ${server(SITE)}; })()`, 30);
    if (s.down >= was.down) throw new Error(`${s.down} is not less than ${was.down}`);
    return `${s.down} bytes so far`;
  });
  await test('Delete history removes connections too', async () => {
    stopNoise();
    await sleep(7000);
    await click('#tSet');
    await click('#clearHistory');
    await dialogOpen();
    const title = await text('dh');
    await click('#yes');
    await sleep(1500);
    await click('#tUsage');
    await sleep(500);
    const left = connFiles(), n = await js('st.seen ? st.seen.list?.length : -1');
    if (left.length || n > 0) throw new Error(`files ${left}, servers ${n}`);
    return `${title}; no files, ${n} servers listed`;
  });
}
await test('no firewall rules were made', async () => { const n = firewall.count(); if (n) throw new Error(`${n} rules`); });
stopNoise();
await finish();
