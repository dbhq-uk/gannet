#!/usr/bin/env bash
# Fetches Geist and Geist Mono (SIL OFL 1.1) from @fontsource into vendor/fonts/geist/ for c-research-console.html.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
out="$here/vendor/fonts/geist"
tmp="$(mktemp -d)"; trap 'rm -rf "$tmp"' EXIT
(cd "$tmp" && npm pack --silent @fontsource/geist-sans @fontsource/geist-mono >/dev/null)
mkdir -p "$tmp/s" "$tmp/m" "$out"
tar -xzf "$tmp"/fontsource-geist-sans-*.tgz -C "$tmp/s"
tar -xzf "$tmp"/fontsource-geist-mono-*.tgz -C "$tmp/m"
for w in 400 500 600; do
  cp "$tmp/s/package/files/geist-sans-latin-$w-normal.woff2" "$out/"
  cp "$tmp/m/package/files/geist-mono-latin-$w-normal.woff2" "$out/"
done
cp "$tmp/s/package/LICENSE" "$out/LICENSE-geist-sans.txt"
cp "$tmp/m/package/LICENSE" "$out/LICENSE-geist-mono.txt"
echo "fonts ready in $out"
