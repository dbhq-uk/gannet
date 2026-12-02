<p align="center">
  <a href="https://gannet.dbhq.uk/">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="assets/lockup-white.svg">
      <img src="assets/lockup.svg" alt="Gannet" width="320">
    </picture>
  </a>
</p>

# Gannet

**[gannet.dbhq.uk](https://gannet.dbhq.uk/)** - what Gannet does, and guides on
deep research, search APIs and judging sources.

Deep research in C#. Give it a question and it plans the research, searches
the web, weighs each source, and writes a report in which every claim is
cited. You choose the model (a cloud API or a local one through Ollama) and
the search service, and you run it yourself.

![A finished run: the report with its numbered citations](docs/images/run-finished-1440.png)

## Run it

With Compose, Ollama and SearXNG, and no keys. This pulls the published image,
`ghcr.io/dbhq-uk/gannet:1.0.0`:

```
git clone https://github.com/dbhq-uk/gannet.git && cd gannet
cp .env.example .env    # then set SEARXNG_SECRET
docker compose --profile ollama up -d
docker compose exec ollama ollama pull qwen2.5:3b
docker compose exec ollama ollama pull qwen2.5:1.5b
```

To build the image from the checkout instead of pulling it, add
`compose.build.yaml`:

```
docker compose -f compose.yaml -f compose.build.yaml --profile ollama up -d --build
```

Then open <http://127.0.0.1:8080>.

With a cloud model key, from source:

```
dotnet user-secrets set "Gannet:Models:sonnet:ApiKey" "<key>" --project src/Gannet.Web
dotnet run --project src/Gannet.Web
```

From the command line, and as a tool for Claude Code:

```
dotnet run --project src/Gannet.Cli -- research "your question"
claude mcp add gannet -- dotnet run --project src/Gannet.Cli -- mcp
```

## What makes it different

- Citations come from source IDs, never from the model. A claim can cite
  only a page the run fetched.
- No search result text is stored. Page text stays in memory for one run.
- The model drives the search, but code holds the evidence.

## Documentation

Start at [`docs/README.md`](docs/README.md): a tutorial, how-to guides, the
configuration and services reference, and how it works.

## Where it stands

Released as [v1.0.0](CHANGELOG.md). The web UI, the command line, the REST API
and the MCP server all run, with nine search services, eight readers (including
a self-hosted Byparr browser for pages that block plain fetching) and eight
kinds of model. You can try it with no keys at all on Ollama and SearXNG (see
docs/getting-started.md), or on a server of your own with deploy/docker. The
image is multi-architecture (linux/amd64 and linux/arm64).

## Inspired by

Gannet was inspired by
[deep-research-agent](https://github.com/tarun7r/deep-research-agent) by Tarun
Sai Goddu, a Python project on LangGraph. Its default list of trusted domains
for credibility scoring is adapted from that project, which is why its MIT
notice is in [`LICENSE`](LICENSE).

## Credits

The web interface is built on [Tabler](https://tabler.io) and its icon font
(MIT), and is set in [Geist](https://vercel.com/font) (SIL Open Font Licence
1.1). Their files are vendored under `src/Gannet.Web/wwwroot/lib/` by
`scripts/vendor-tabler.sh`, with their licences beside them.

## Licence

MIT. See [`LICENSE`](LICENSE). The exception is `deploy/docker/byparr/`, a
patch and build for [Byparr](https://github.com/ThePhaseless/Byparr), which
is GPL-3.0; its README explains the split.
