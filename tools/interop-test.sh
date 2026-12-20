#!/usr/bin/env bash
# Runs the Kotlin protocol client (android/protocol) against the real C# server
# (windows/tools/PhoneBridge.InteropServer) on localhost and checks both sides agree.
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT=$PWD
OUT=$(mktemp -d)
trap 'kill ${SERVER_PID:-0} 2>/dev/null || true; rm -rf "$OUT"' EXIT

TCP=${TCP_PORT:-48270}
UDP=${UDP_PORT:-48271}

echo "== building and starting the C# interop server"
dotnet build -c Release -v quiet --nologo "$ROOT/windows/tools/PhoneBridge.InteropServer" > "$OUT/build.log" 2>&1 || { cat "$OUT/build.log"; exit 1; }
dotnet run -c Release --no-build --project "$ROOT/windows/tools/PhoneBridge.InteropServer" -- "$TCP" "$UDP" > "$OUT/server.log" 2>&1 &
SERVER_PID=$!
for _ in $(seq 1 60); do grep -q "EVENT READY" "$OUT/server.log" 2>/dev/null && break; sleep 0.5; done
grep "EVENT READY" "$OUT/server.log"

echo "== running the Kotlin client"
( cd "$ROOT/android" && PHONEBRIDGE_INTEROP_PORT=$TCP PHONEBRIDGE_INTEROP_UDP=$UDP \
    ./gradlew --no-daemon -q :protocol:test --tests 'dev.phonebridge.protocol.InteropTest' --rerun-tasks ) > "$OUT/client.log" 2>&1 \
  || { echo "client failed:"; grep -v '^Picked up' "$OUT/client.log" | tail -40; echo "server log:"; tail -40 "$OUT/server.log"; exit 1; }
for _ in $(seq 1 20); do grep -q "EVENT FINISHED\|EVENT TIMEOUT" "$OUT/server.log" && break; sleep 0.5; done
# Gradle keeps test stdout in the JUnit report; append it to the client log.
cat "$ROOT/android/protocol/build/test-results/test/TEST-dev.phonebridge.protocol.InteropTest.xml" >> "$OUT/client.log" 2>/dev/null || true

echo "== server events"; grep "^EVENT" "$OUT/server.log"
echo "== client events"; grep -o "EVENT [A-Z_]*=*[0-9]*" "$OUT/client.log" || true

fail=0
expect() { grep -q -- "$1" "$OUT/server.log" || { echo "MISSING on server: $1"; fail=1; }; }
expect "EVENT PAIRED=Kotlin Phone"
expect "EVENT SESSION1_START phone=Kotlin Phone intent=pair"
expect "EVENT STATUS battery=77 sms=True"
expect "EVENT CALLSTATE ringing:+15551234567:Alice"
expect "EVENT SMS from=+15551234567 body=Hello from Kotlin éè"
expect "EVENT CONTACTS=Alice:+15551234567"
expect "EVENT DIAL_ACK"
expect "EVENT ANSWER_ERROR=no_call"
expect "EVENT THREADS=1 first=Bob 😀"
expect "EVENT SESSION1_DONE"
expect "EVENT RECONNECTED paired=1"
expect "EVENT FINISHED"

server_code=$(grep -o "EVENT CODE=[0-9]*" "$OUT/server.log" | cut -d= -f2 || true)
client_code=$(grep -o "EVENT CLIENT_CODE=[0-9]*" "$OUT/client.log" | head -1 | cut -d= -f2 || true)
if [[ -z "$server_code" || "$server_code" != "$client_code" ]]; then
  echo "PAIRING CODES DIFFER: server=$server_code client=$client_code"; fail=1
else
  echo "pairing code matches on both sides: $server_code"
fi
grep -q "EVENT CLIENT_DONE" "$OUT/client.log" || { echo "client did not finish"; fail=1; }
grep -q "Rejected unpaired phone" "$OUT/server.log" || { echo "server did not reject the unpaired phone"; fail=1; }

if [[ $fail -ne 0 ]]; then echo "INTEROP TEST FAILED"; tail -30 "$OUT/server.log"; exit 1; fi
echo "INTEROP TEST PASSED"
