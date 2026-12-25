// Steps for the window of the Mac app. A Debug build runs them itself (see Mac/TestHook.cs), because WebKit has no
// DevTools port. Each step is the body of an async function in the page: it throws when something is wrong.
// run.sh keeps a copy of curl called nt-curl-test busy in the meantime.

// step: 1 activity
window.sleep = ms => new Promise(ok => setTimeout(ok, ms));
window.until = async (what, check, seconds = 30) => { for (let i = 0; i < seconds * 5; i++) { const v = check(); if (v) return v; await sleep(200); } throw new Error('timed out waiting for ' + what); };
window.testErrors = [];
addEventListener('error', e => testErrors.push(e.message));
await until('settings', () => st.cfg);
if (st.cfg.platform !== 'mac' || st.cfg.canBlock) throw new Error(JSON.stringify(st.cfg));
window.testApp = () => st.apps.find(a => a.path.endsWith('nt-curl-test'));
await until('the test app; there is ' + st.apps.map(a => a.name).join(', '), testApp, 60);
await until('traffic of the test app', () => testApp().down > 0);
if (!testApp().path.startsWith('/') || !icons[testApp().id]?.startsWith('data:image/png;base64,')) throw new Error('path or icon: ' + testApp().path);
return st.apps.map(a => a.name).join(', ');

// step: 2 connections
$('q').value = 'nt-curl'; $('q').dispatchEvent(new Event('input', { bubbles: true }));
await sleep(300);
if (st.open !== testApp().id) toggleApp(testApp().id);
const c = await until('a connection with a country', () => [...conns.values()].map(r => r.c).find(c => c.total > 0 && /^[A-Z]{2}$/.test(c.country)));
await sleep(500);
if (c.port !== 443 || c.proto !== 'TCP') throw new Error(JSON.stringify(c));
return `port ${c.port}, ${c.proto}, ${land(c.country)}, ${size(c.total)}`;

// step: 3 nothing offers to block
const seen = e => e.getClientRects().length > 0;
if (seen($('tRules'))) throw new Error('the Blocked tab is shown');
const buttons = [...document.querySelectorAll('button')].filter(b => seen(b) && /block/i.test(b.textContent)).map(b => b.textContent);
if (buttons.length) throw new Error('buttons: ' + buttons);
const labels = [appMenu(testApp()), connMenu([...conns.values()][0].c)].map(items => { openMenu(200, 200, items); const l = [...document.querySelectorAll('.menu button')].map(b => b.textContent); const hr = document.querySelector('.menu').firstChild.tagName; closeMenu(); if (hr === 'HR') throw new Error('divider on top'); return l; });
if (labels.flat().some(l => /block/i.test(l)) || !labels[0].includes('Show in Finder')) throw new Error(labels.join(' / '));
openMenu(300, 300, appMenu(testApp()));
return labels.map(l => l.join(' | ')).join(' / ');

// step: 4 countries
closeMenu();
$('q').value = ''; $('q').dispatchEvent(new Event('input', { bubbles: true }));
document.querySelector('#view [data-v=countries]').click();
await sleep(2500);
const rows = [...document.querySelectorAll('#lands tbody tr')].filter(r => r.getClientRects().length).map(r => r.cells[0].textContent);
if (!rows.length) throw new Error('no countries');
document.querySelector('#view [data-v=apps]').click();
document.querySelector('#view [data-v=countries]').click();
return rows.join(', ');

// step: 5 usage
$('tUsage').click();
const row = await until('the app in the usage list', () => [...document.querySelectorAll('#histRows tr')].find(r => r.title.endsWith('nt-curl-test')));
await sleep(300);
return row.textContent;

// step: 6 connection history
openSeen(testApp(), 'today');
const s = await until('a server', () => { askSeen(); return st.seen?.list?.find(s => s.ports.includes(443)); });
await sleep(500);
if (!(s.down > 0) || !/^[A-Z]{2}$/.test(s.country)) throw new Error(JSON.stringify({ ...s, icon: undefined }));
return `${st.seen.list.length} servers, ${size(s.down)} from ${land(s.country)}`;

// step: 7 settings
$('tSet').click();
await sleep(300);
const text = $('pSet').innerText;
for (const word of ['Same as macOS', 'Open at login', 'menu bar']) if (!$('pSet').textContent.includes(word)) throw new Error('missing: ' + word);
if (/Windows|\bPC\b|block/i.test(text)) throw new Error('found: ' + text.match(/.{0,40}(Windows|\bPC\b|block).{0,40}/i)[0]);
if (!st.cfg.countryData) throw new Error('no country list');
return `country list ${st.cfg.countryData}, version ${st.cfg.version}`;

// step: 8 open at login on
$('s_autostart').click();
await until('the switch', () => st.cfg.autostart === true, 10);
await sleep(2000); // run.sh takes a copy of the file in the meantime
return 'on';

// step: 9 open at login off
$('s_autostart').click();
await until('the switch', () => st.cfg.autostart === false, 10);
return 'off';

// step: 10 dark theme
setting('theme', 'dark');
await until('the setting', () => st.cfg.theme === 'dark', 10);
await until('dark colours', () => matchMedia('(prefers-color-scheme:dark)').matches, 10);
$('tLive').click();
document.querySelector('#view [data-v=apps]').click();
await sleep(500);
return getComputedStyle(document.body).backgroundColor;

// step: 11 light theme
setting('theme', 'light');
await until('light colours', () => !matchMedia('(prefers-color-scheme:dark)').matches, 10);
await sleep(500);
return getComputedStyle(document.body).backgroundColor;

// step: 12 update check
send('checkUpdate');
await until('an answer', () => /latest version|is available|Couldn’t check/.test($('msg').textContent), 25);
return $('msg').textContent;

// step: 13 no script errors
if (testErrors.length) throw new Error(testErrors.join(' | '));
return 'none';
