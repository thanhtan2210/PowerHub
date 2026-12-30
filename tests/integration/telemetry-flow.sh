#!/usr/bin/env sh
# End-to-end check of the main flow against the running Compose stack: two real accounts, a
# real device, measured data replayed over MQTT with injected faults, and the public API.
# Run from the repository root. Requires: .NET SDK, curl, python3, docker.
# Exit code 0 means every expectation held. The first run's summary goes to $REPORT.
#
# For a stack on another host, forward ports 8080, 8025 and 1883 and point DOCKER at it:
#   DOCKER="ssh user@host docker" PYTHON=python sh tests/integration/telemetry-flow.sh
set -eu

GATEWAY="${GATEWAY:-http://localhost:8080}"
MAILPIT="${MAILPIT:-http://localhost:8025}"
BROKER="${BROKER:-localhost:1883}"
DOCKER="${DOCKER:-docker}"
TELEMETRY_CONTAINER="${TELEMETRY_CONTAINER:-powerhub-telemetry-1}"
PYTHON="${PYTHON:-python3}"
REPORT="${REPORT:-reports/simulator-run.json}"
PASSWORD="correct horse battery staple"
failures=0

json() { "$PYTHON" -c "import sys,json; print(json.load(sys.stdin)$1)" | tr -d '\r'; }

check() { # check <description> <expected> <actual>
  if [ "$2" = "$3" ]; then echo "ok    $1"; else echo "FAIL  $1 (expected $2, got $3)"; failures=$((failures + 1)); fi
}

sign_in() { # sign_in <email> -> access token of a new, confirmed account
  curl -fsS -o /dev/null -X POST "$GATEWAY/api/v1/auth/register" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1\",\"password\":\"$PASSWORD\",\"displayName\":\"Flow check\"}"
  token=""
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    token=$(MAILPIT="$MAILPIT" EMAIL="$1" "$PYTHON" - <<'PY' | tr -d '\r'
import json, os, re, urllib.request
base = os.environ["MAILPIT"]
for message in json.load(urllib.request.urlopen(base + "/api/v1/messages?limit=50"))["messages"]:
    if message["To"][0]["Address"] == os.environ["EMAIL"]:
        text = json.load(urllib.request.urlopen(base + "/api/v1/message/" + message["ID"]))["Text"]
        print(re.search(r"token=([\w-]+)", text).group(1))
        break
PY
)
    [ -n "$token" ] && break
    sleep 1
  done
  curl -fsS -o /dev/null -X POST "$GATEWAY/api/v1/auth/email/confirm" -H 'Content-Type: application/json' -d "{\"token\":\"$token\"}"
  curl -fsS -X POST "$GATEWAY/api/v1/auth/sign-in" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1\",\"password\":\"$PASSWORD\"}" | json "['accessToken']"
}

register() { # register <token> <name>
  curl -fsS -X POST "$GATEWAY/api/v1/devices" -H "Authorization: Bearer $1" -H 'Content-Type: application/json' \
    -d "{\"name\":\"$2\",\"kind\":\"meter\"}"
}

status() { # status <token> <device> <path>
  curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $1" "$GATEWAY/api/v1/telemetry/devices/$2/$3"
}

range() { "$PYTHON" -c "
import datetime as d
n=d.datetime.now(d.timezone.utc); f='%Y-%m-%dT%H:%M:%SZ'
print(f'readings?measurement=powerW&interval=1h&from={(n-d.timedelta(days=5)).strftime(f)}&to={(n+d.timedelta(days=1)).strftime(f)}')" | tr -d '\r'; }

stored() { # stored <token> <device> -> number of readings
  curl -fsS -H "Authorization: Bearer $1" "$GATEWAY/api/v1/telemetry/devices/$2/$(range)" |
    "$PYTHON" -c "import sys,json; print(sum(p['count'] for p in json.load(sys.stdin)['points']))" | tr -d '\r'
}

wait_for() { # wait_for <expected> <command...>: polls for up to two minutes, prints the last answer
  expected="$1"; shift; answer=""
  for _ in $(seq 60); do
    answer=$("$@" 2>/dev/null || true)
    [ "$answer" = "$expected" ] && break
    sleep 2
  done
  echo "$answer"
}

simulate() { # simulate <owner token or empty> <options...>
  reader="$1"; shift
  POWERHUB_DEVICE_ID="$a_id" POWERHUB_DEVICE_CREDENTIAL="$a_secret" POWERHUB_ACCESS_TOKEN="$reader" \
    dotnet run --no-restore --project tools/device-simulator/PowerHub.DeviceSimulator -- \
    --fixture tools/device-simulator/fixtures/uci-appliances-2016-01-12.csv --broker "$BROKER" --api "$GATEWAY" "$@"
}

stamp="$(date +%s)-$$"
owner=$(sign_in "owner-$stamp@example.test")
other=$(sign_in "other-$stamp@example.test")
a=$(register "$owner" "Kitchen meter"); a_id=$(echo "$a" | json "['device']['id']"); a_secret=$(echo "$a" | json "['credential']")

echo "--- replay with faults"
faults="--duplicates 10 --malformed 8 --late 12 --dropped 6 --disconnects 2"
# shellcheck disable=SC2086 # the options are meant to be split
simulate "$owner" --run "first-$stamp" $faults --report "$REPORT" >/dev/null
field() { json "['$1']" <"$REPORT"; }
check "the broker acknowledged every message"         "$(field messagesSent)" "$(field acknowledgedByBroker)"
check "each unique valid reading is stored once"      282 "$(field newlyStored)"

# shellcheck disable=SC2086
repeated=$(simulate "$owner" --run "first-$stamp" $faults | json "['newlyStored']")
check "repeating the run stores nothing new"          0 "$repeated"

echo "--- isolation"
check "the owner reads the latest measurement"        200 "$(status "$owner" "$a_id" latest)"
check "the owner reads the series"                    200 "$(status "$owner" "$a_id" "$(range)")"
check "another user gets not found for the latest"    404 "$(status "$other" "$a_id" latest)"
check "another user gets not found for the series"    404 "$(status "$other" "$a_id" "$(range)")"
check "no token is refused"                           401 "$(status "" "$a_id" latest)"
check "the gateway does not route /internal"          405 "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$GATEWAY/internal/v1/events")"

echo "--- Telemetry Service is away"
$DOCKER stop "$TELEMETRY_CONTAINER" >/dev/null
b_id=$(register "$owner" "Registered during the outage" | json "['device']['id']")
simulate "" --run "second-$stamp" --speed 0 >/dev/null
$DOCKER start "$TELEMETRY_CONTAINER" >/dev/null
check "the registration event arrives afterwards"     200 "$(wait_for 200 status "$owner" "$b_id" latest)"
check "the broker kept all 288 readings"              570 "$(wait_for 570 stored "$owner" "$a_id")"

echo
if [ "$failures" -eq 0 ]; then echo "All telemetry flow checks passed."; else echo "$failures check(s) failed."; exit 1; fi
