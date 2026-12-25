// Renders the real interface with made-up sample data, so no private traffic ends up in the README.
// Run from the repository root:  node docs/screenshots.mjs
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { setTimeout as sleep } from 'node:timers/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const edge = process.env.BROWSER_PATH ?? 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
const html = readFileSync('ui/index.html', 'utf8');
const MB = 1e6, KB = 1e3;

const icon = (color, glyph) => 'data:image/svg+xml,' + encodeURIComponent(
  `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><rect width="24" height="24" rx="6" fill="${color}"/><g fill="none" stroke="#fff" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${glyph}</g></svg>`);
const app = (name, color, glyph, down, up, todayDown, todayUp, conns, locked = null) => ({
  id: name, name, path: `C:\\Program Files\\${name}\\app.exe`, locked, icon: icon(color, glyph), down, up, todayDown, todayUp, conns });

const apps = [
  app('Web Browser', '#257de0', '<circle cx="12" cy="12" r="6"/><path d="M6 12h12M12 6c3 4 3 8 0 12M12 6c-3 4-3 8 0 12"/>', 4.8 * MB, 212 * KB, 1840 * MB, 96 * MB, 4),
  app('Cloud Backup', '#008a7a', '<path d="M8 17h8a3 3 0 0 0 0-6 4.500 4.500 0 0 0-8.700 1A2.500 2.500 0 0 0 8 17z"/>', 18 * KB, 1.9 * MB, 42 * MB, 760 * MB, 2),
  app('Video Call', '#6a4ce2', '<rect x="5" y="8" width="9" height="8" rx="2"/><path d="m14 11 5-3v8l-5-3"/>', 640 * KB, 580 * KB, 388 * MB, 341 * MB, 3),
  app('Music Player', '#0a9a4a', '<path d="M9 17V7l8-2v10"/><circle cx="7.500" cy="17" r="1.500"/><circle cx="15.500" cy="15" r="1.500"/>', 164 * KB, 3 * KB, 214 * MB, 4 * MB, 2),
  app('Windows services', '#5b6470', '<circle cx="12" cy="12" r="3"/><path d="M12 5v2M12 17v2M5 12h2M17 12h2M7 7l1.500 1.500M15.500 15.500 17 17M17 7l-1.500 1.500M8.500 15.500 7 17"/>', 2.1 * KB, 1.4 * KB, 96 * MB, 18 * MB, 6, 'Protected: blocking it would cut your internet and Remote Desktop.'),
  app('Mail', '#c94f1c', '<rect x="5" y="7" width="14" height="10" rx="2"/><path d="m6 9 6 4 6-4"/>', 0, 0, 38 * MB, 6 * MB, 1),
  app('Game Launcher', '#b83a6b', '<rect x="4" y="8" width="16" height="8" rx="4"/><path d="M8 10.500v3M6.500 12h3M15 11h.01M17 13h.01"/>', 0, 0, 21 * MB, 2 * MB, 0),
  app('Updater', '#8a6a00', '<path d="M17 9a6 6 0 1 0 1 4M17 5v4h-4"/>', 0, 0, 9 * MB, 1 * MB, 0),
];
const conn = (host, ip, port, proto, down, up, total, country) => ({ host, ip, port, proto, down, up, total, country });
const conns = [
  conn('video.example.com', '203.0.113.24', 443, 'UDP', 4.6 * MB, 96 * KB, 1510 * MB, 'NL'),
  conn('images.example.net', '198.51.100.7', 443, 'TCP', 184 * KB, 12 * KB, 212 * MB, 'US'),
  conn(null, '2001:db8:42::1a', 443, 'TCP', 16 * KB, 104 * KB, 38 * MB, 'DE'),
];
const land = (code, names, down, up, conns) => ({ code, apps: names, appCount: names.length, down, up, conns });
const countries = [
  land('NL', ['Web Browser', 'Video Call'], 4.7 * MB, 380 * KB, 5),
  land('US', ['Web Browser', 'Cloud Backup', 'Music Player', 'Mail', 'Windows services'], 420 * KB, 1.9 * MB, 7),
  land('DE', ['Video Call', 'Web Browser'], 310 * KB, 290 * KB, 3),
  land('IE', ['Windows services'], 2.1 * KB, 1.4 * KB, 2),
  land('SE', ['Music Player'], 164 * KB, 3 * KB, 1),
  land('local', ['Windows services'], 0, 0, 2),
];
// The timed block is counted from the moment the pictures are taken.
const soon = Math.floor(Date.now() / 1000) + 45 * 60;
const rules = [
  { id: '1', kind: 'app', name: 'Game Launcher', value: 'C:\\Program Files\\Game Launcher\\app.exe', until: soon },
  { id: '2', kind: 'ip', name: '198.51.100.0/24', value: '198.51.100.0/24', until: null },
  { id: '3', kind: 'country', name: 'Antarctica', value: 'AQ', until: null },
];
const wave = (t, ...parts) => parts.reduce((s, [size, period, shift]) => s + size * (1 + Math.sin(t / period + shift)) / 2, 0);
const start = Date.UTC(2026, 0, 15, 12, 0, 0) / 1000;
const chart = Array.from({ length: 300 }, (_, t) => {
  const burst = Math.exp(-(((t - 95) / 16) ** 2)) * 5.5 + Math.exp(-(((t - 218) / 20) ** 2)) * 3.4 + Math.exp(-(((t - 299) / 22) ** 2)) * 4.1;
  return [start + t, (0.7 + burst + wave(t, [0.9, 7, 0], [0.5, 2.3, 1])) * MB, (0.9 + 1.5 / (1 + Math.exp((165 - t) / 7)) + wave(t, [0.35, 9, 2], [0.2, 3.1, 0])) * MB];
});
chart[299] = [start + 299, 5.6 * MB, 2.7 * MB];

// Ninety made-up days: busier at weekends, with a slow upward drift.
const days = Array.from({ length: 90 }, (_, i) => {
  const date = new Date(Date.UTC(2026, 0, 15) - (89 - i) * 864e5), weekend = [0, 6].includes(date.getUTCDay());
  const busy = (weekend ? 1.7 : 1) * (0.75 + i / 240) * (1 + 0.35 * Math.sin(i * 1.9) + 0.2 * Math.sin(i * 0.37));
  return { date: date.toISOString().slice(0, 10), down: Math.round(busy * 2.6e9), up: Math.round(busy * 0.9e9 * (1 + 0.4 * Math.sin(i * 0.8))) };
});
days[89] = { date: days[89].date, down: apps.reduce((s, a) => s + a.todayDown, 0), up: apps.reduce((s, a) => s + a.todayUp, 0) };
const history = n => {
  const list = days.slice(-n), down = list.reduce((s, d) => s + d.down, 0), up = list.reduce((s, d) => s + d.up, 0);
  const share = [[.52, .08], [.03, .58], [.2, .24], [.12, .01], [.06, .04], [.04, .02], [.02, .02], [.01, .01]];
  return { type: 'history', days: n, list, apps: apps.map((a, i) => ({ id: a.id, name: a.name, path: a.path, down: Math.round(down * share[i][0]), up: Math.round(up * share[i][1]), icon: null })),
    month: { down: 61e9, up: 23e9, limit: 100e9 } };
};

// What the browser talked to this week. Times are counted back from the moment the pictures are taken.
const nowS = Math.floor(Date.now() / 1000), TCP = 443, QUIC = 443 + 0x10000;
const bits = (...hours) => hours.reduce((m, h) => m | 1 << h, 0), span = (a, b) => bits(...Array.from({ length: b - a }, (_, i) => a + i));
const server = (host, ip, country, ports, down, up, hours, minutesAgo) => ({ host, ip, country, ports, down, up, hours, first: nowS - 6 * 86400, last: nowS - minutesAgo * 60 });
const servers = [
  server('video.example.com', '203.0.113.24', 'NL', [QUIC, TCP], 9.6e9, 210 * MB, span(19, 24), 2),
  server('images.example.net', '198.51.100.7', 'US', [TCP], 1.9e9, 64 * MB, span(8, 23), 4),
  server('news.example.org', '198.51.100.41', 'US', [TCP, QUIC], 840 * MB, 31 * MB, span(7, 10) | span(12, 14) | span(20, 23), 26),
  server('mail.example.com', '203.0.113.80', 'IE', [TCP, 993], 410 * MB, 96 * MB, span(8, 18), 11),
  server('cdn.example.net', '2001:db8:42::1a', 'DE', [TCP], 388 * MB, 9 * MB, span(8, 24), 3),
  server('shop.example.org', '192.0.2.61', 'SE', [TCP], 122 * MB, 14 * MB, bits(13, 20, 21), 190),
  server('maps.example.com', '192.0.2.140', 'FR', [QUIC], 96 * MB, 6 * MB, bits(9, 17, 18), 1500),
  server('sync.example.net', '203.0.113.5', 'US', [TCP], 14 * MB, 71 * MB, span(0, 24), 1),
  server('192.0.2.200', '192.0.2.200', 'SG', [8443], 3 * MB, 0.4 * MB, bits(3), 2950),
];

const messages = [
  { type: 'settings', theme: 'system', closeToTray: true, notifyNew: true, bits: false, autostart: true, compact: false, sortKey: 'today', sortDesc: true, chartRange: 300,
    monthlyLimitGb: 100, keepDays: 90, keepConnections: true, dataDir: 'C:\\Users\\you\\AppData\\Local\\NetTurnstile', countryData: '2026-01-12', platform: 'windows', canBlock: true, checkUpdates: true, update: null, updateChecked: '2026-01-15T09:30:00Z', version: readFileSync('NetTurnstile.csproj', 'utf8').match(/<Version>(.+?)</)[1] },
  { type: 'data', apps, chart, full: true, expanded: null, conns: null },
  { type: 'rules', rules },
];
const stub = `<script>{const l=[];const w={addEventListener:(_,f)=>l.push(f),postMessage:m=>{
  if(m.cmd==='ready')setTimeout(()=>${JSON.stringify(messages)}.forEach(data=>l.forEach(f=>f({data}))));
  if(m.cmd==='history')setTimeout(()=>l.forEach(f=>f({data:${JSON.stringify(Object.fromEntries([7, 30, 90].map(n => [n, history(n)])))}[m.value]})));
  if(m.cmd==='connHistory')setTimeout(()=>l.forEach(f=>f({data:{type:'connHistory',id:m.value.id,period:m.value.period,count:${servers.length},list:${JSON.stringify(servers)}}})));
  if(m.cmd==='view')setTimeout(()=>l.forEach(f=>f({data:${JSON.stringify({ type: 'data', apps, chart, full: true, expanded: null, conns: null, countries })}})));
  if(m.cmd==='expand')setTimeout(()=>l.forEach(f=>f({data:${JSON.stringify({ type: 'data', apps, chart, full: true, expanded: 'Web Browser', conns })}})))}};
  window.chrome??={};Object.defineProperty(window.chrome,'webview',{value:w})}</script>`;

// The Mac version: monitoring only, and addresses where Windows knows names.
const macStub = stub.replaceAll('"platform":"windows","canBlock":true', '"platform":"mac","canBlock":false').replaceAll('Windows services', 'mDNSResponder')
  .replaceAll(JSON.stringify(conns), JSON.stringify(conns.map(c => ({ ...c, host: null })))).replaceAll(/"locked":"[^"]*"/g, '"locked":null');

const shots = {
  apps: `document.querySelector('tr.app').click()`,
  countries: `document.querySelector('#view [data-v="countries"]').click()`,
  usage: `document.getElementById('tUsage').click();document.querySelector('#period [data-v="30"]').click()`,
  history: `document.getElementById('tUsage').click();setTimeout(()=>{document.querySelector('#histRows tr').click();document.querySelector('#aPeriod [data-v="7"]').click();document.activeElement.blur()},50)`,
  blocked: `document.getElementById('tRules').click()`,
  settings: `document.getElementById('tSet').click()`,
  mac: `document.querySelector('tr.app').click()`,
};
// Edge returns before the picture is written, so wait until the file exists and stops growing.
async function written(file) {
  for (let i = 0, last = -1; i < 100; i++, await sleep(150)) {
    const size = existsSync(file) ? statSync(file).size : 0;
    if (size > 0 && size === last) return;
    last = size;
  }
  throw new Error(`No screenshot was written: ${file}`);
}
const dir = mkdtempSync(join(tmpdir(), 'netturnstile-'));
try {
  for (const [name, action] of Object.entries(shots))
    for (const theme of ['dark', 'light']) {
      const output = resolve('docs', `${name}-${theme}.png`);
      rmSync(output, { force: true });
      const page = join(dir, `${name}-${theme}.html`);
      writeFileSync(page, html.replace('(prefers-color-scheme:dark)', theme === 'dark' ? 'all' : 'not all').replace('<script>', () => (name === 'mac' ? macStub : stub) + '<script>')
        .replace('</body>', () => `<script>setTimeout(()=>{${action};document.activeElement.blur()},100)</script></body>`));
      execFileSync(edge, ['--headless=new', '--do-not-de-elevate', `--user-data-dir=${join(dir, `profile-${name}-${theme}`)}`, '--no-first-run', '--hide-scrollbars', '--force-device-scale-factor=1.5', '--window-size=1120,760',
        '--virtual-time-budget=1500', `--screenshot=${output}`, pathToFileURL(page).href], { stdio: 'ignore' });
      await written(output);
    }
} finally { rmSync(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }); }
