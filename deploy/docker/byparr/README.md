# Byparr for gannet

Byparr (https://github.com/ThePhaseless/Byparr) is a small web service that
opens a page in a real browser and returns what the browser saw. gannet uses
it as a reader (the `byparr` reader, docs/services.md) for pages that block
the built-in reader with a "checking your browser" screen.

## What the patch changes

Stock Byparr always answers `"status": 200` in `solution.status`, even when
the page was a 404. gannet reads that field to tell a missing page (404 or
410, which ends the reader chain) from a good one, so with stock Byparr a
missing page would look like a good page.

`apply_patch.py` runs once at image build. It records the status of every
main-frame document load and returns the last one: a challenge answers 403
first and the page that replaces it 200; a missing page answers 404. It
touches `src/endpoints.py`, in `read_item` only.

Each edit asserts that its anchor text appears exactly once. A Byparr release
that moved that code fails the build, instead of shipping an unpatched image.

## Licence

Byparr is GPL-3.0, and the image built here contains it, so this folder is
GPL-3.0 too (`COPYING`, the licence text from the pinned image). The rest of
gannet is MIT. gannet talks to Byparr over HTTP only and does not link to it.

## Moving to a new release

1. Find the digest of the new release:
   `docker buildx imagetools inspect ghcr.io/thephaseless/byparr:<version> --format '{{json .Manifest.Digest}}'`
2. Put it in the `FROM` line of `Dockerfile`, and update the release number
   in the comment above it.
3. Build the image (below). If an anchor has moved, fix the anchor in
   `apply_patch.py`. Never remove or loosen the assert.
4. Run the check below and expect `200`, then `404`.

## Checking a build

```bash
docker build -t gannet-byparr:dev deploy/docker/byparr
docker run -d --rm --name gannet-byparr-check -p 127.0.0.1:8191:8191 --memory 2g gannet-byparr:dev
sleep 20
for u in https://example.com/ https://example.com/this-page-does-not-exist; do
  curl -s -X POST http://127.0.0.1:8191/v1 -H 'Content-Type: application/json' \
    -d "{\"cmd\":\"request.get\",\"url\":\"$u\",\"maxTimeout\":60000}" | python3 -c 'import sys,json; s=json.load(sys.stdin)["solution"]; print(s["status"])'
done
docker stop gannet-byparr-check
```

Expected: `200`, then `404`.

CI runs the same check against a local fixture instead of example.com:
`test/check.sh [<suffix>]` builds the image, starts the fixture and Byparr on
a private Docker network, waits for Byparr and asserts `200` then `404`. The
suffix names the image, network and containers, so runs do not clash.
