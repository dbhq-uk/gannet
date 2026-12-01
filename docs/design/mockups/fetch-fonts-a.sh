#!/usr/bin/env bash
# Fetches the open-licence (OFL) faces used by a-paper.html into vendor/fonts/ (git-ignored).
# Inter (UI), Source Serif 4 (report), JetBrains Mono (tool lines). Latin subset, woff2, plus licences.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
cd "$tmp"
for p in inter source-serif-4 jetbrains-mono; do npm pack --silent @fontsource/$p >/dev/null; done
for f in fontsource-*.tgz; do n="$(echo "${f#fontsource-}" | sed -E "s/-[0-9]+\.[0-9]+\.[0-9]+\.tgz$//")"; mkdir -p "x/$n"; tar -xzf "$f" -C "x/$n"; done
out="$here/vendor/fonts"; rm -rf "$out"; mkdir -p "$out"
for n in inter source-serif-4 jetbrains-mono; do
  mkdir -p "$out/$n"; cp x/$n/package/LICENSE "$out/$n/" 2>/dev/null || true
  cp x/$n/package/files/$n-latin-{400,500,600}-normal.woff2 "$out/$n/" 2>/dev/null || true
  cp x/$n/package/files/$n-latin-400-italic.woff2 "$out/$n/" 2>/dev/null || true
done
ls -R "$out"
