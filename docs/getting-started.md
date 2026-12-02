# Getting started

This tutorial takes you from a clean machine to a finished, cited report. It
has three parts: Compose with local models (no keys), a cloud model, and the
command line with Claude Code.

You need Docker with Compose, and about 6 GB of free disk for the models.

## 1. Run gannet with Compose and Ollama

Get the code and make your settings file:

```
git clone https://github.com/dbhq-uk/gannet.git
cd gannet
cp .env.example .env
```

Open `.env` and set `SEARXNG_SECRET` to a long random string. One way to
make it:

```
openssl rand -hex 32
```

Start gannet, SearXNG and Ollama:

```
docker compose --profile ollama up -d
```

This pulls the published image, `ghcr.io/dbhq-uk/gannet:1.0.0`. To build it
from the code you cloned instead, add `compose.build.yaml`:

```
docker compose -f compose.yaml -f compose.build.yaml --profile ollama up -d --build
```

Pull the two models gannet uses by default, a main model and a fast one:

```
docker compose exec ollama ollama pull qwen2.5:3b
docker compose exec ollama ollama pull qwen2.5:1.5b
```

Check that gannet is running:

```
curl http://127.0.0.1:8080/healthz
```

You should see `{"status":"ok"}`. Open <http://127.0.0.1:8080>, type a
question on the New research page and start the run. The Run page shows the
plan, the searches and each source as it is read. When it finishes you have a
report with numbered citations and a reference list. Export it as Markdown,
HTML or text.

Small local models write plain reports. For better ones, use a bigger model
(see [large machines](large-machines.md)) or a cloud model (next section).

gannet runs here in None sign-in mode, and Compose publishes its port on
`127.0.0.1` only. To use it from another machine, choose a sign-in mode
first: [sign-in](sign-in.md).

Search runs through SearXNG, which Compose starts for you. gannet prefers it
over DuckDuckGo, which challenges requests from datacentre addresses
([services](services.md)).

## 2. The same with one cloud model

You need the .NET 10 SDK and a key. Put the key in user secrets, never in a
file you commit:

```
dotnet user-secrets set "Gannet:Models:sonnet:Provider" "Anthropic" --project src/Gannet.Web
dotnet user-secrets set "Gannet:Models:sonnet:Model" "claude-sonnet-5-5" --project src/Gannet.Web
dotnet user-secrets set "Gannet:Models:sonnet:ApiKey" "<your key>" --project src/Gannet.Web
dotnet user-secrets set "Gannet:Defaults:Main" "sonnet" --project src/Gannet.Web
dotnet user-secrets set "Gannet:Defaults:Fast" "sonnet" --project src/Gannet.Web
dotnet run --project src/Gannet.Web
```

Set a search service too, for example a SearXNG you host, or a keyed one:

```
dotnet user-secrets set "Gannet:Search:tavily:ApiKey" "<your key>" --project src/Gannet.Web
dotnet user-secrets set "Gannet:Defaults:Search" "tavily" --project src/Gannet.Web
```

Open the address `dotnet run` prints. Every setting is in
[configuration](configuration.md).

## 3. The command line and Claude Code

`gannet` below is the command line program. Nothing puts it on your PATH for
you. From a clone, run `dotnet run --project src/Gannet.Cli --` wherever you
see `gannet`; or publish it once
(`dotnet publish src/Gannet.Cli -c Release -o ~/gannet-cli`) and run
`~/gannet-cli/gannet`. Inside the Compose container it is
`docker compose exec gannet dotnet /app/cli/gannet.dll`.

Ask a question from the terminal:

```
dotnet run --project src/Gannet.Cli -- research "How do heat pumps compare with gas boilers?" --out report.md
```

`--model`, `--fast-model`, `--search`, `--reader`, `--rounds`, `--style` and
`--format` choose models, services and the report's form. Past runs:
`gannet runs list`, `gannet runs show <id>`, `gannet runs export <id>`.

Give Claude Code gannet as a tool over MCP. For a local one, over standard
input and output:

```
claude mcp add gannet -- dotnet run --project /path/to/gannet/src/Gannet.Cli -- mcp
```

Over standard input and output `Gannet:Runs:ResumeOnStart` is off, so a run
interrupted by the client closing is not resumed. Start it again, or run the
server.

For a remote instance, with an API key ([sign-in](sign-in.md)):

```
claude mcp add --transport http gannet https://<host>/mcp --header "Authorization: Bearer gnt_..."
```

## On a server of your own

To run gannet on one machine that you reach over a private network such as
Tailscale, with its own Byparr reader and SearXNG, and an outbound firewall
so those two cannot reach your network, follow
[deploy/docker/README.md](../deploy/docker/README.md).

## Next

- [Configuration](configuration.md) for every setting.
- [Services](services.md) for models, search services and readers.
- [Architecture](architecture.md) for how it works.
