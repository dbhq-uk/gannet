#!/usr/bin/env bash
# Vendors Tabler, the Tabler icon font and Geist into src/Gannet.Web/wwwroot/lib/ from exact npm versions.
# Each tarball is checked against a sha512 pinned in this script, not the one the registry reports; a mismatch stops
# the script. To move a package, download its tarball, hash it yourself and review the change before pinning it.
# Needs: npm, curl, openssl, tar. Run from anywhere. Commit the result.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
lib="$root/src/Gannet.Web/wwwroot/lib"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

# fetch <package> <version> <directory> <expected sha512>: download the tarball, verify it against the pinned
# hash, unpack it to <directory>. The registry is trusted for the download address only, never for the hash.
fetch() {
  local pkg="$1" version="$2" dir="$3" expected="$4"
  local tarball actual
  tarball="$(npm view "$pkg@$version" dist.tarball)"
  curl -fsSL "$tarball" -o "$tmp/pkg.tgz"
  actual="sha512-$(openssl dgst -sha512 -binary "$tmp/pkg.tgz" | base64 -w0)"
  if [[ "$expected" != "$actual" ]]; then
    echo "Integrity mismatch for $pkg@$version: pinned $expected, download is $actual" >&2
    exit 1
  fi
  mkdir -p "$dir"
  tar -xzf "$tmp/pkg.tgz" -C "$dir"
  echo "verified $pkg@$version"
}

fetch @tabler/core 1.7.0 "$tmp/core" sha512-f3a18Binkl4soRdzjaf7DhJFCuJXRJ45H1mJxmCFeHvqI2QIAZ6Djq2dVtYc1jJJgYYeIyVc+Rws8dK1yQp+Uw==
fetch @tabler/icons-webfont 3.49.0 "$tmp/icons" sha512-kWgnmEzo17dzQyMqRmlfj+TiGV0clLMYfUtKp2WG7M+TH5418o6fsoaSlrOTK3lwESg0xS7jVfOozYrR02Ryxw==
fetch @fontsource/geist-sans 5.3.0 "$tmp/sans" sha512-AmG7cE1AvE4NHROPaOl1sN+a02cB5xy6pA/ZV76HXqWTCsJTV2SCBc9DTFHfJqnVOODm7HhXIYtUIb75NP5QXQ==
fetch @fontsource/geist-mono 5.3.0 "$tmp/mono" sha512-UtJ1BBBCVpMYdIcW7nEB45UAoAw5M53ZXs2t0ciPW+IokuAAIc56M8+kW5tXbRJCTpDw4XTtU7proT6NdQAHTg==

rm -rf "$lib"
mkdir -p "$lib/tabler" "$lib/tabler-icons/fonts" "$lib/fonts/geist-sans" "$lib/fonts/geist-mono"

cp "$tmp/core/package/dist/css/tabler.min.css" "$tmp/core/package/dist/js/tabler.min.js" "$lib/tabler/"
# @tabler/core ships no LICENSE file. Its package.json says MIT and its CSS banner names the holders, so write the
# standard MIT notice from those two facts.
license="$(node -p "require('$tmp/core/package/package.json').license")"
if [[ "$license" != "MIT" ]]; then
  echo "@tabler/core declares licence $license, not MIT; check before vendoring" >&2
  exit 1
fi
cat > "$lib/tabler/LICENSE-NOTICE.txt" <<'MIT'
Tabler v1.7.0 (https://tabler.io)
Copyright 2018-2026 The Tabler Authors
Copyright 2018-2026 codecalm.net Pawel Kuna

The @tabler/core package declares the MIT licence and ships no licence file. The MIT licence:

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
MIT

cp "$tmp/icons/package/dist/tabler-icons.min.css" "$lib/tabler-icons/"
cp "$tmp/icons/package/dist/fonts/tabler-icons.woff2" "$tmp/icons/package/dist/fonts/tabler-icons.woff" "$lib/tabler-icons/fonts/"
cp "$tmp/icons/package/LICENSE" "$lib/tabler-icons/LICENSE"

for w in 400 500 600; do
  cp "$tmp/sans/package/files/geist-sans-latin-$w-normal.woff2" "$lib/fonts/geist-sans/"
  cp "$tmp/mono/package/files/geist-mono-latin-$w-normal.woff2" "$lib/fonts/geist-mono/"
done
cp "$tmp/sans/package/LICENSE" "$lib/fonts/geist-sans/LICENSE"
cp "$tmp/mono/package/LICENSE" "$lib/fonts/geist-mono/LICENSE"

echo "vendored into $lib"
