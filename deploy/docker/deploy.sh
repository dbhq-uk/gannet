#!/usr/bin/env bash
# Deploys this repository's committed HEAD to a Docker host over SSH and starts it with compose.yaml.
#   deploy/docker/deploy.sh <ssh-host> [<folder on the host, default gannet>]
# The host folder holds .env, secret.env and searxng.env (never in git) and data/. Each deploy unpacks the code
# under releases/<commit>, starts it and waits for every service to be healthy, and only then points current at
# it. If the new release does not come up healthy, the previous release is started again and current stays on it.
# Pruning keeps the three most recently deployed releases, and never current or the previous one.
set -euo pipefail

HOST="${1:?usage: deploy.sh <ssh-host> [folder]}"
DIR="${2:-gannet}"
REPO="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
SHA="$(git -C "$REPO" rev-parse --short=12 HEAD)"

git -C "$REPO" diff --quiet HEAD -- || { echo "Commit first: deploy.sh ships the committed HEAD, not the working tree." >&2; exit 1; }
# Each check is its own ssh call, so a failure says which step failed. The folder and commit are meant to expand
# here, on this machine.
remote() { # remote <failure message> <command on the host>
  # shellcheck disable=SC2029
  ssh "$HOST" "cd ~ && $2" >/dev/null 2>&1 || { echo "$1" >&2; exit 1; }
}
remote "Could not connect to $HOST over ssh." "true"
remote "$HOST has no folder ~/$DIR (deploy/docker/README.md says what goes in it)." "test -d '$DIR'"
for f in .env secret.env searxng.env; do
  remote "$HOST:~/$DIR/$f is missing (deploy/docker/README.md)." "test -f '$DIR/$f'"
done
for f in .env secret.env searxng.env; do
  remote "$HOST:~/$DIR/$f is not mode 600; run chmod 600 on it (deploy/docker/README.md)." "test \"\$(stat -c %a '$DIR/$f')\" = 600"
done
remote "Could not create ~/$DIR/releases/$SHA on $HOST." "mkdir -p '$DIR/releases/$SHA'"
# shellcheck disable=SC2029
git -C "$REPO" archive --format=tar HEAD | ssh "$HOST" "tar -x -C ~/'$DIR/releases/$SHA'"

# The script below runs on the host. Its arguments are the folder and the new release's name.
ssh "$HOST" bash -s -- "$DIR" "$SHA" <<'REMOTE' || { echo "Deploy of $SHA failed; see the messages above for what is running now." >&2; exit 1; }
set -euo pipefail
dir="$1"; sha="$2"
cd ~/"$dir"
previous="$(readlink current || true)"
# The release's modification time is its deploy time, which is what pruning orders by.
touch "releases/$sha"
for f in .env secret.env searxng.env; do ln -sf ../../../../"$f" "releases/$sha/deploy/docker/$f"; done

if (cd "releases/$sha/deploy/docker" && docker compose up -d --build --remove-orphans --wait --wait-timeout 300 </dev/null); then
  ln -sfn "releases/$sha" current
  (cd current/deploy/docker && docker compose ps)
else
  echo "Release $sha did not come up healthy." >&2
  if [ "$previous" = "releases/$sha" ]; then
    echo "This was a redeploy of the release already current; there is nothing earlier to go back to." >&2
  elif [ -n "$previous" ] && [ -d "$previous/deploy/docker" ]; then
    echo "Starting the previous release, $previous, again. current stays on it." >&2
    (cd "$previous/deploy/docker" && docker compose up -d --build --remove-orphans --wait --wait-timeout 300 </dev/null) \
      || echo "The previous release did not come up healthy either: check docker compose logs in $dir/$previous/deploy/docker." >&2
  else
    echo "There is no previous release to go back to; the failed one is left as it is." >&2
  fi
  exit 1
fi

# Newest first by deploy time; keep three, and never the current or the previous release.
now="$(readlink current)"
ls -1dt releases/* | tail -n +4 | while read -r old; do
  [ "$old" = "$now" ] || [ "$old" = "$previous" ] || rm -rf "$old"
done
REMOTE
echo "deployed $SHA to $HOST:~/$DIR"
