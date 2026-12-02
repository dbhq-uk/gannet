#!/usr/bin/env bash
# Checks deploy.sh's first-step messages against a fake ssh. Each case makes one remote step fail and asserts the
# message names that step. Run: deploy/docker/test/deploy-preflight.sh
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# A throwaway repository with a clean committed HEAD, holding a copy of the script under test.
mkdir -p "$work/repo/deploy/docker" "$work/bin"
cp "$here/../deploy.sh" "$work/repo/deploy/docker/deploy.sh"
git -C "$work/repo" init -q
git -C "$work/repo" add -A
git -C "$work/repo" -c user.name=t -c user.email=t@example.invalid commit -q -m init

# The fake ssh succeeds unless the remote command contains $FAIL_ON, and never touches the network.
cat > "$work/bin/ssh" <<'FAKE'
#!/usr/bin/env bash
cmd="${*: -1}"
if [[ -n "${FAIL_ON:-}" && "$cmd" == *"$FAIL_ON"* ]]; then exit 1; fi
exit 0
FAKE
chmod +x "$work/bin/ssh"

failures=0
expect() { # expect <FAIL_ON text> <message fragment>
  local out status=0
  out="$(FAIL_ON="$1" PATH="$work/bin:$PATH" "$work/repo/deploy/docker/deploy.sh" fake-host gannet 2>&1)" || status=$?
  if [[ "$status" -eq 0 || "$out" != *"$2"* ]]; then
    echo "FAIL: failing '$1' gave status $status and: $out (wanted: $2)" >&2
    failures=$((failures + 1))
  else
    echo "ok: $2"
  fi
}

expect "true" "Could not connect to fake-host"
expect "test -d" "has no folder ~/gannet"
expect "test -f 'gannet/.env'" "fake-host:~/gannet/.env is missing"
expect "test -f 'gannet/secret.env'" "fake-host:~/gannet/secret.env is missing"
expect "test -f 'gannet/searxng.env'" "fake-host:~/gannet/searxng.env is missing"
expect "stat -c %a 'gannet/secret.env'" "fake-host:~/gannet/secret.env is not mode 600"
expect "mkdir -p" "Could not create ~/gannet/releases/"

exit "$failures"
