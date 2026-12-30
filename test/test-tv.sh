#!/usr/bin/env bash
# Checks, on a real Android system, that every place keeps its own banners.
# Usage: test-tv.sh <apk> <output folder>
set -u
APK=$1; OUT=$2; mkdir -p "$OUT"; P=com.drdudu.tvbanners; PORT=38127
W=$(mktemp -d); LOG=$OUT/result.txt; : > "$LOG"
fail() { echo "FAIL $1" | tee -a "$LOG"; echo "::error::$1"; adb logcat -d -s TvBanners AndroidRuntime | tail -40 | tee -a "$LOG"; cat "$W/http.log" >> "$LOG"; exit 1; }
ok() { echo "OK   $1" | tee -a "$LOG"; }
req() { grep -c "$1" "$W/http.log" || true; }
wait_req() { for _ in $(seq 60); do [ "$(req "$1")" -ge "${2:-1}" ] && return 0; sleep 1; done; return 1; }
status() { adb root >/dev/null 2>&1; sleep 2; adb wait-for-device; adb shell cat /data/data/$P/shared_prefs/tvbanners.xml; }

python3 - "$W" <<'PY'
import sys, zlib, struct, os, json
w = sys.argv[1]
def png(path, rgb):
    raw = b''.join(b'\0' + bytes(rgb) * 640 for _ in range(360))
    ch = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    open(path, 'wb').write(b'\x89PNG\r\n\x1a\n' + ch(b'IHDR', struct.pack('>IIBBBBB', 640, 360, 8, 2, 0, 0, 0)) + ch(b'IDAT', zlib.compress(raw)) + ch(b'IEND', b''))
for place, rgb in (('old', (200, 30, 30)), ('friend', (30, 170, 60))):
    os.makedirs(f'{w}/{place}')
    png(f'{w}/{place}/a.png', rgb)
    open(f'{w}/{place}/done', 'w').close()
    json.dump({'settings': {'intervalSeconds': 60, 'durationSeconds': 40, 'widthPercent': 40}, 'items': [{'type': 'image', 'file': 'a.png', 'title': place, 'text': 'שלום'}]}, open(f'{w}/{place}/playlist.json', 'w'))
PY
(cd "$W" && exec python3 -u -m http.server 8099 --bind 127.0.0.1 > "$W/http.log" 2>&1) & SRV=$!
trap 'kill $SRV' EXIT
sleep 1
send() { { adb reverse tcp:$PORT tcp:8099; adb shell am start -n $P/.MainActivity --es feed http://127.0.0.1:$PORT/$1/playlist.json --ez reload true; } 2>&1 | tee -a "$LOG"; }

adb install -r "$APK" || fail "install"
adb shell appops set $P SYSTEM_ALERT_WINDOW allow
adb shell am start -n $P/.MainActivity; sleep 8
status | grep -q "Waiting for banners" || fail "a new TV should start empty"
ok "a new TV starts empty"

send old; wait_req "GET /old/done?ok=1&failed=0" || fail "first list did not arrive"
ok "a list sent by a computer arrives"
adb shell input keyevent HOME; adb shell am start -n $P/.MainActivity --ez show_now true; sleep 4
adb exec-out screencap -p > "$OUT/1-first-list.png"

send friend; wait_req "GET /friend/done?ok=1&failed=0" || fail "second list did not arrive"
adb reverse --remove-all
[ "$(adb shell ls /data/data/$P/files/media | wc -l)" -eq 1 ] || fail "files of the previous list were left on the TV"
ok "the previous list is gone from the TV"
adb shell am start -n $P/.MainActivity --ez show_now true; sleep 4
adb exec-out screencap -p > "$OUT/2-second-list.png"
ok "shown with the computer disconnected"

adb shell am force-stop $P; adb shell am start -n $P/.MainActivity --ez show_now true; sleep 6
adb exec-out screencap -p > "$OUT/3-after-restart.png"
echo '{"items":[]}' > "$W/friend/playlist.json"
send friend; wait_req "GET /friend/done?ok=0&failed=0" || fail "an empty list did not arrive"
ok "removing all banners empties the TV"

# A TV that ran the 1.0 app has no saved address, only the list it already shows.
adb shell am force-stop $P
F=/data/data/$P/shared_prefs/tvbanners.xml
adb shell "sed 's/name=\"feedUrl\"/name=\"unused\"/; s/Waiting for banners/x/' $F > /data/local/tmp/x.xml && cat /data/local/tmp/x.xml > $F"
status | grep 'name="cachedBase"' | grep -q friend || fail "saved list address missing"
adb shell am start -n $P/.MainActivity; sleep 5
status | grep -q "Waiting for banners" && fail "an updated TV lost its list"
ok "a TV updated from 1.0 keeps its list"
echo "ALL PASSED" | tee -a "$LOG"
