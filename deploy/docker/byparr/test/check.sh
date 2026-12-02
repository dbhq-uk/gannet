#!/usr/bin/env bash
# Runs the patched Byparr image against a local two-route fixture and checks the status Byparr reports for each.
#   deploy/docker/byparr/test/check.sh [<suffix>]
# Everything runs on a private Docker network with a local fixture, never a public site; the suffix
# (default "ci") names the image, network and containers, so two runs on one machine do not clash.
# The cleanup removes the containers and the network on any exit.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
suffix="${1:-ci}"
image="gannet-byparr:$suffix"
net="gannet-byparr-net-$suffix"
fixture="gannet-byparr-fixture-$suffix"
byparr="gannet-byparr-check-$suffix"

cleanup() {
  docker rm -f "$byparr" "$fixture" >/dev/null 2>&1 || true
  docker network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT
cleanup

docker build -t "$image" "$here/.."
docker network create "$net" >/dev/null

# The fixture runs on the Byparr image's own Python, so no other image is pulled.
docker run -d --name "$fixture" --network "$net" -v "$here/fixture.py:/fixture.py:ro" \
  --entrypoint /app/.venv/bin/python "$image" /fixture.py 0.0.0.0:8000 >/dev/null
docker run -d --name "$byparr" --network "$net" -p 127.0.0.1::8191 --memory 2g "$image" >/dev/null
port="$(docker port "$byparr" 8191/tcp | head -n 1 | rev | cut -d: -f1 | rev)"
base="http://127.0.0.1:$port"

# curl's own retry is the bounded loop: one attempt a second, at most 60 attempts, no fixed sleep.
ready=0
if curl -fsS -m 2 -o /dev/null --retry 59 --retry-delay 1 --retry-all-errors --retry-connrefused "$base/openapi.json" 2>/dev/null; then
  ready=1
fi
if [[ "$ready" -ne 1 ]]; then
  echo "Byparr did not answer in 60 attempts; its logs:" >&2
  docker logs "$byparr" >&2 || true
  exit 1
fi

status_of() { # status_of <url>: the status Byparr reports for the page
  curl -fsS -m 90 -X POST "$base/v1" -H 'Content-Type: application/json' \
    -d "{\"cmd\":\"request.get\",\"url\":\"$1\",\"maxTimeout\":60000}" \
    | python3 -c 'import sys, json; print(json.load(sys.stdin)["solution"]["status"])'
}

failed=0
for pair in "http://$fixture:8000/=200" "http://$fixture:8000/missing=404"; do
  url="${pair%=*}"; want="${pair##*=}"
  got="$(status_of "$url" || echo error)"
  if [[ "$got" == "$want" ]]; then echo "ok: $url reported $got"; else echo "FAIL: $url reported $got, wanted $want" >&2; failed=1; fi
done
if [[ "$failed" -ne 0 ]]; then docker logs "$byparr" >&2 || true; fi
exit "$failed"
