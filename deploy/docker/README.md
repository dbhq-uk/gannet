# gannet on a server of your own

This folder runs gannet, its own Byparr build and SearXNG on one machine that
you reach over a private network such as Tailscale. It is how the maintainer's
copy runs, written so anyone can copy it.

## What runs

Compose project `gannet` has three services:

- `gannet`: the web app, the REST API and the MCP server. It is the only
  service with a published port, and it signs callers in with API keys.
  It runs one research run at a time.
- `byparr`: a browser that reads pages behind "checking your browser" screens
  (`byparr/README.md`). It is gannet's second reader, after `builtin`: it
  starts a browser for every page, so it only gets the pages the built-in
  reader could not.
- `searxng`: the search service.

There are four networks:

- `default`: gannet only. It carries the published port.
- `back-byparr` (gannet and Byparr) and `back-searxng` (gannet and SearXNG):
  two `internal` networks, so nothing on them reaches the internet. Only
  gannet can call Byparr and SearXNG.
- `egress`: Byparr and SearXNG. This is their way out to the internet.
  Both sit on it, so two things stop Byparr calling SearXNG: the firewall
  script refuses the egress subnet, and the network has
  `com.docker.network.bridge.enable_icc: "false"`, which stops containers on
  it talking to each other.

Byparr and SearXNG fetch pages and search results, and a planted page can try
to steer them into calling something on your network. The firewall script
refuses everything from the `egress` network to private, tailnet,
link-local, loopback and multicast addresses and to the host itself. Public
addresses stay open.

One path stays open: Byparr can still call gannet's own port
(`http://gannet:8080`), because they share `back-byparr`. A planted page could
try to steer Byparr there. ApiKey sign-in is what stops it: gannet refuses a
call without a valid key, and Byparr never holds one.

`deploy.sh` waits for every service to report healthy before it switches to
the new release. If one does not, it starts the previous release again and
leaves `current` on it.

## What the host needs

- Docker with the iptables firewall back end (`docker info` shows
  "Firewall Backend: iptables").
- An address for gannet to listen on: a Tailscale or LAN address. Never
  `0.0.0.0` on a machine the internet can reach.
- Docker Compose 2.24 or later (`env_file` with `required:`).
- A model server that speaks the OpenAI API, reachable from the host.

## The three files on the host

None of them is ever in git. All three are mode 600, in the folder you deploy
to (`~/gannet` unless you choose another):

- `.env`: copy `.env.example` and edit it. No secrets.
- `secret.env`: the API key line from `gannet keys new <name>`
  (`Gannet__Auth__ApiKeys__0__Name` and `Gannet__Auth__ApiKeys__0__Sha256`),
  and any model or reader keys.
- `searxng.env`: one line, `SEARXNG_SECRET=` followed by the output of
  `openssl rand -hex 32`.

The data folder, `GANNET_DATA` in `.env`, must be owned by the container's
user. Set `GANNET_UID` and `GANNET_GID` in `.env` to the folder's owner
(`id -u`, `id -g`) and no chown is needed. If you leave them blank, the user
is the image's own, uid 1654:

```bash
sudo mkdir -p <folder>/data && sudo chown 1654:1654 <folder>/data
```

## Setup

On the host, once, from a clone of this repository:

```bash
sudo deploy/docker/egress-firewall.sh install
```

That copies the script to `/usr/local/sbin` and adds a systemd unit that runs
before Docker, so the rules are in place before any container starts at boot.
The rules are replaced in one step, so re-applying them never opens a gap.
`apply` adds the rules once without the unit; `remove` takes them and the unit
away, and warns that Byparr and SearXNG are then unfiltered.

After install and after a reboot, check `systemctl --failed` and
`sudo iptables -S DOCKER-USER`. The unit does not stop Docker if it fails.

If `GANNET_BIND` is a Tailscale address, add `After=tailscaled.service` to
Docker through a drop-in (`systemctl edit docker.service`), or the bind fails
after a reboot until Compose's restart policy retries.

Then, from a machine with a clone and SSH access to the host:

```bash
deploy/docker/deploy.sh <ssh-host>
```

`deploy.sh` ships the committed HEAD (not the working tree), unpacks it under
`releases/<commit>`, runs `docker compose up -d --build` there, points
`current` at it once every service is healthy and keeps the three newest
releases.

gannet itself runs the published image, `ghcr.io/dbhq-uk/gannet:1.0.0`, which
the host pulls the first time. Byparr is always built on the host, because it
carries gannet's own patch. To build gannet from the deployed code instead,
add this line to `.env` on the host:

```bash
COMPOSE_FILE=compose.yaml:compose.build.yaml
```

## Check the firewall

The first request must succeed and the other three must fail:

```bash
docker run --rm --network gannet_egress --dns 1.1.1.1 curlimages/curl:8.23.0 -sS -m 5 -o /dev/null -w '%{http_code}\n' https://example.com/       # 200
docker run --rm --network gannet_egress curlimages/curl:8.23.0 -sS -m 5 http://192.168.1.1/                                                     # refused
docker run --rm --network gannet_egress curlimages/curl:8.23.0 -sS -m 5 http://172.31.250.1:22/                                                 # refused (the host)
docker exec gannet-byparr-1 /app/.venv/bin/python -c "import urllib.request; urllib.request.urlopen('http://searxng:8080/', timeout=5)"   # fails
```

The network exists once Compose has started the project. Replace
`192.168.1.1` with an address on your own network. The fourth check is Byparr
calling SearXNG, which `enable_icc: "false"` and the firewall both stop; it
must end in an error, not a page.
