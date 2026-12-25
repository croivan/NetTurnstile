#!/bin/bash
# Tests a Debug build of the Mac app with real traffic: first what it measures, then its window.
#   dotnet build Mac/NetTurnstile.Mac.csproj && tests/mac/run.sh
# Settings and history of the copy under test live in a folder of their own. The one thing it touches outside is
# ~/Library/LaunchAgents, where "Open at login" is switched on and off again; it refuses to run when that is in use.
# Results and pictures of the window end up in tests/mac/out.
set -uo pipefail
cd "$(dirname "$0")/../.."
app=${1:-Mac/bin/Debug/net10.0-macos26.0/NetTurnstile.app}
exe="$app/Contents/MacOS/NetTurnstile"
out=tests/mac/out
agent="$HOME/Library/LaunchAgents/io.github.croivan.netturnstile.plist"
[ -x "$exe" ] || { echo "No Debug build at $app"; exit 1; }
[ ! -e "$agent" ] || { echo "Switch off 'Open at login' in NetTurnstile first; the test would remove it."; exit 1; }
rm -rf "$out"; mkdir -p "$out/data"
work=$(mktemp -d)
failed=0
pass() { echo "PASS  $1"; }
fail() { echo "FAIL  $1"; failed=$((failed + 1)); }

# A program of our own to watch, so nothing else on this Mac is mixed up with it. A copy of Apple's curl has to be signed again.
curl="$work/nt-curl-test"
cp /usr/bin/curl "$curl"
codesign --force --timestamp=none --sign - "$curl" 2>/dev/null
url=https://speed.cloudflare.com/__down?bytes=

echo "== nettop as it is"
/usr/bin/nettop -L 1 -n -x -J bytes_in,bytes_out > "$out/nettop.csv" 2> "$out/nettop.err"
head -1 "$out/nettop.csv"
echo "$(wc -l < "$out/nettop.csv") lines"

echo "== measuring"
"$exe" --selftest "$out/measured.json" 24 > "$out/selftest.log" 2>&1 &
tester=$!
sleep 6
# nettop is read once a second, so what arrives right before a connection closes is lost. A slow second download over the
# same connection keeps it open until the first one has been counted in full.
got=$("$curl" -s -o /dev/null -w '%{size_download}' --limit-rate 3M --max-time 15 "${url}20000000" --next -s -o /dev/null --limit-rate 20k --max-time 10 "${url}100000")
wait $tester || { fail "the self test ended with an error"; cat "$out/selftest.log"; }
python3 - "$out/measured.json" "$got" <<'END' && pass "a download is counted" || fail "a download is counted"
import json, sys
got = int(sys.argv[2])
apps = json.load(open(sys.argv[1]))['apps']
print('  apps:', ', '.join(a['app']['name'] for a in apps))
mine = [a for a in apps if a['app']['path'].endswith('nt-curl-test')]
if not mine: sys.exit('  the test program is not listed')
down, up = mine[0]['app']['todayDown'], mine[0]['app']['todayUp']
print(f'  downloaded {got} bytes, counted {down} down and {up} up ({down / max(got, 1):.3f})')
sys.exit(0 if got > 1e6 and got <= down <= got * 1.1 and 0 < up < got * 0.1 else 1)
END

echo "== window"
cp tests/mac/page.js "$out/page.js"
# The list that was packed into the disk image when there is one, or else a few of the addresses used here.
packed=Mac/bin/Release/net10.0-macos26.0/NetTurnstile.app/Contents/Resources/countries.csv.gz
if [ -f "$packed" ]; then cp "$packed" "$out/data/countries.csv.gz"; else gzip -c > "$out/data/countries.csv.gz" <<'END'
# 2026-01-01
104.16.0.0,104.31.255.255,US
162.158.0.0,162.159.255.255,US
172.64.0.0,172.71.255.255,US
2606:4700::,2606:4700:ffff:ffff:ffff:ffff:ffff:ffff,US
END
fi
while :; do "$curl" -s -o /dev/null --limit-rate 200k --max-time 8 "${url}4000000"; sleep 1; done &
noise=$!
NETTURNSTILE_TEST_SCRIPT="$PWD/$out/page.js" "$exe" --data "$out/data" > "$out/window.log" 2>&1 &
window=$!
agent_seen=no
for _ in $(seq 240); do
  kill -0 $window 2>/dev/null || break
  if [ "$agent_seen" = no ] && [ -f "$agent" ]; then agent_seen=yes; cp "$agent" "$out/agent.plist"; fi
  sleep 0.5
done
if kill -0 $window 2>/dev/null; then fail "the app did not quit by itself"; kill -9 $window; elif ! grep -q "^0 failed" "$out/window.log"; then fail "the window"; fi
kill $noise 2>/dev/null
grep -E '^(PASS|FAIL)' "$out/window.log" || cat "$out/window.log"
if [ $agent_seen = yes ] && plutil -lint -s "$out/agent.plist"; then pass "opening at login is written for macOS"; else fail "opening at login is written for macOS"; fi
[ ! -e "$agent" ] && pass "and removed again" || { fail "and removed again"; rm -f "$agent"; }
sleep 1
pgrep -x nettop > /dev/null && fail "nettop is still running" || pass "nettop ended with the app"
[ -s "$out/data/settings.json" ] && ls "$out"/data/usage-*.json > /dev/null 2>&1 && pass "settings and usage are saved" || fail "settings and usage are saved"
"$exe" --data "$out/data" --export "$out/usage.csv" && [ "$(wc -l < "$out/usage.csv")" -gt 1 ] && pass "export from the command line" || fail "export from the command line"

image=$(ls dist/NetTurnstile-*-Mac.dmg 2>/dev/null | tail -1)
if [ -n "$image" ]; then
  echo "== the app from $image"
  hdiutil attach -quiet -nobrowse -readonly -mountpoint "$work/disk" "$image"
  cp -R "$work/disk/NetTurnstile.app" "$work/"
  hdiutil detach -quiet "$work/disk"
  codesign --verify --deep --strict "$work/NetTurnstile.app" && pass "its signature is intact" || fail "its signature is intact"
  lipo -archs "$work/NetTurnstile.app/Contents/MacOS/NetTurnstile"
  [ -f "$work/NetTurnstile.app/Contents/Resources/countries.csv.gz" ] && pass "the country list is inside" || fail "the country list is inside"
  # Opened the way the Finder does it. It saves what it counted every 30 seconds.
  open -n "$work/NetTurnstile.app" --args --data "$work/released"
  sleep 40
  screencapture -x "$out/screen.png" || true
  pgrep -f "$work/NetTurnstile.app/Contents/MacOS/NetTurnstile" > /dev/null && pass "it opens and keeps running" || fail "it opens and keeps running"
  ls "$work"/released/usage-*.json > /dev/null 2>&1 && pass "it counts traffic" || fail "it counts traffic"
  pkill -f "$work/NetTurnstile.app/Contents/MacOS/NetTurnstile"
  sleep 2
fi

rm -rf "$work"
echo "$failed failed"
[ $failed = 0 ]
