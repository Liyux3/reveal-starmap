#!/bin/bash
# Record trailer footage from the neutral save at real speed, with LiveProbe's GPU frame recorder.
# usage: design/trailer/footage.sh RUN_NAME   (on the Mac that has the game; launch it detached)
# Takes the shared ONI lock through tests/native-session.py, so it may wait for other projects.
set -u
cd "$(dirname "$0")/../.."
export LIVE_TEST_ROOT=$PWD/artifacts/$1 LIVE_TEST_TIMEOUT_SECONDS=300
R=$LIVE_TEST_ROOT; mkdir -p "$R"
DOTNET_BIN=${DOTNET_BIN:-$PWD/.tooling/dotnet/dotnet} ./tests/build-live-probe.sh > "$R/probe-build.log" 2>&1 || { echo PROBE-BUILD-FAILED; exit 1; }
nohup python3 tests/native-session.py artifacts/neutral/galaxy.sav 25 > "$R/session.log" 2>&1 < /dev/null &
SESSION=$!
c() { echo "== $(date +%T) $1"; tests/live-command.sh "$1" | cut -c1-200; echo; }
ok() { for b in $(tests/live-command.sh '{"action":"ui"}' | jq -r '.result[] | select(.text | test("^(OK|确定|確定)$")) | .id'); do c "{\"action\":\"click\",\"button\":$b}"; done; }
{
until tests/live-command.sh '{"action":"snapshot"}' >/dev/null 2>&1; do kill -0 $SESSION 2>/dev/null || { echo SESSION-GONE; exit 1; }; sleep 10; done
c '{"action":"load","name":"galaxy.sav"}'
sleep 20; for i in $(seq 1 90); do tests/live-command.sh '{"action":"snapshot"}' 2>/dev/null | grep -q '"loading"' || break; sleep 5; done
sleep 12; ok; sleep 4
# Store and trailer material is for every player: English mod text for this test profile only.
c '{"action":"options"}'; sleep 3; c '{"action":"option","field":"Language","value":"English"}'; sleep 1; ok; sleep 4
# r1: the whole starmap at its widest zoom, then revealed.
c '{"action":"show-map"}'; sleep 4; c '{"action":"starmap-zoom","zoom":50}'; sleep 3
c '{"action":"record","name":"r1-starmap","seconds":9}'; sleep 3; c '{"action":"starmap"}'; sleep 8
c '{"action":"starmap"}'; sleep 2; c '{"action":"show-map"}'; sleep 3
# r2: an unexplored asteroid, then its preview.
c '{"action":"switch","world":1}'; sleep 6
c '{"action":"record","name":"r2-asteroid","seconds":9}'; sleep 3; c '{"action":"world","world":1}'; sleep 8
c '{"action":"world","world":1}'; sleep 3; c '{"action":"switch","world":0}'; sleep 6
# r3: the whole canvas.
c '{"action":"record","name":"r3-canvas","seconds":8}'; sleep 2.5; c '{"action":"canvas"}'; sleep 7
c '{"action":"canvas"}'; sleep 4
# r4: printing a card from the previewed asteroid; then the whole set from the canvas.
c '{"action":"world","world":1}'; sleep 6
c '{"action":"record","name":"r4-print","seconds":6}'; sleep 2; c '{"action":"export"}'; sleep 20
c '{"action":"world","world":1}'; sleep 4
c '{"action":"canvas"}'; sleep 6; c '{"action":"export"}'; sleep 45; c '{"action":"canvas"}'; sleep 4
c '{"action":"quit"}'
} > "$R/driver.log" 2>&1
wait $SESSION
E="$HOME/Library/Application Support/unity.Klei.Oxygen Not Included/RevealStarMap"
mkdir -p "$R/exports" && mv "$E/exports/"*.png "$R/exports/" 2>/dev/null; rmdir "$E/exports" "$E" 2>/dev/null
echo FOOTAGE-DONE
