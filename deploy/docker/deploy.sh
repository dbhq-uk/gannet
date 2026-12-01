#!/usr/bin/env bash
# Deploys this repository's committed HEAD to a Docker host over SSH and starts it with compose.yaml.
#   deploy/docker/deploy.sh <ssh-host> [<folder on the host, default services/gannet>]
# The host folder holds .env, secret.env and searxng.env (never in git) and data/. Each deploy unpacks the code
# under releases/<commit>, points current at it, and keeps the three newest releases.
set -euo pipefail

HOST="${1:?usage: deploy.sh <ssh-host> [folder]}"
DIR="${2:-services/gannet}"
REPO="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
SHA="$(git -C "$REPO" rev-parse --short=12 HEAD)"

git -C "$REPO" diff --quiet HEAD -- || { echo "Commit first: deploy.sh ships the committed HEAD, not the working tree." >&2; exit 1; }
# shellcheck disable=SC2029 # the folder and commit are meant to expand here, on this machine
ssh "$HOST" "cd ~ && test -f '$DIR/.env' && test -f '$DIR/secret.env' && test -f '$DIR/searxng.env' && mkdir -p '$DIR/releases/$SHA'" \
  || { echo "$HOST:~/$DIR needs .env, secret.env and searxng.env first (deploy/docker/README.md)." >&2; exit 1; }
# shellcheck disable=SC2029
git -C "$REPO" archive --format=tar HEAD | ssh "$HOST" "tar -x -C ~/'$DIR/releases/$SHA'"
# shellcheck disable=SC2029
ssh "$HOST" "set -e
  cd ~/'$DIR'
  for f in .env secret.env searxng.env; do ln -sf ../../../../\$f releases/$SHA/deploy/docker/\$f; done
  ln -sfn releases/$SHA current
  cd current/deploy/docker
  docker compose up -d --build --remove-orphans
  docker compose ps
  cd ~/'$DIR' && ls -1dt releases/* | tail -n +4 | xargs -r rm -rf"
echo "deployed $SHA to $HOST:~/$DIR"
