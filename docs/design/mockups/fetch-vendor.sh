#!/usr/bin/env bash
# Re-creates docs/design/mockups/vendor/ from the npm packages at their exact versions.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
out="$here/vendor"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
(cd "$tmp" && npm pack --silent @tabler/core@1.7.0 @tabler/icons-webfont@3.49.0 >/dev/null)
mkdir -p "$tmp/core" "$tmp/icons"
tar -xzf "$tmp"/tabler-core-1.7.0.tgz -C "$tmp/core"
tar -xzf "$tmp"/tabler-icons-webfont-3.49.0.tgz -C "$tmp/icons"
rm -rf "$out"
mkdir -p "$out/tabler/css" "$out/tabler/js" "$out/tabler-icons/fonts"
cp "$tmp"/core/package/dist/css/tabler.min.css "$tmp"/core/package/dist/css/tabler-vendors.min.css "$out/tabler/css/"
cp "$tmp"/core/package/dist/js/tabler.min.js "$out/tabler/js/"
cp "$tmp"/icons/package/dist/tabler-icons.min.css "$out/tabler-icons/"
cp "$tmp"/icons/package/dist/fonts/tabler-icons.woff2 "$tmp"/icons/package/dist/fonts/tabler-icons.woff "$out/tabler-icons/fonts/"
echo "vendor ready in $out"
