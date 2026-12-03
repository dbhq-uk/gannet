# Changelog

Gannet's releases, newest first. Each release is a Git tag and a container
image at `ghcr.io/dbhq-uk/gannet`.

## [Unreleased]

### Changed

- Findings come only from pages the run read, never from search snippets, so
  every reference in a report is a page the run read. A source seen only as a
  search result is a lead for the search step, and is cited only if a later
  round reads its page. When the page budget is spent before two sources are
  read, the run stops and says to raise the page budget. A run saved by 1.0.0
  and resumed extracts its read pages again and cites none of its old
  findings.
- `deploy/docker` runs the published image instead of building gannet on the
  host. `deploy/docker/compose.build.yaml` builds it from the deployed code.

### Fixed

- The release workflow leaves the image's `org.opencontainers.image.version`
  label to metadata-action, which fills it from the tag. It was empty on
  1.0.0.

## [1.0.0] - 3rd December 2026

The first release. Gannet takes a question, plans the research, searches the
web, weighs each source and writes a report in which every claim is cited to a
page the run fetched.

### Research and citations

- The research workflow runs on Microsoft Agent Framework Workflows: plan,
  search, weigh, write. Checkpoints let an interrupted run resume.
- A model with tool support and a context window of at least 16,000 tokens
  drives the search itself (agent mode). Any other model runs a fixed plan
  (fixed mode).
- Every source gets an ID (`S1`, `S2`) when a tool fetches it. The writer
  cites IDs, the citation checker removes any ID the run did not fetch, and
  the numberer turns the rest into numbers and a reference list in APA, MLA,
  Chicago or IEEE.
- Each source gets a credibility score from its domain and path. The rules are
  in `credibility-rules.json` and you can extend them.
- No search or reader result text is written to disk. Page text stays in
  memory for one run. Run records and event logs hold metadata and findings
  only.
- Reports export to Markdown, HTML and plain text.

### Ways to use it

- The web UI: start a run, watch the plan, the searches and each source as
  they arrive, read the report, browse past runs and check the configured
  services.
- The `gannet` command: `research`, `runs` (`list`, `show`, `export`),
  `services`, `keys` and `mcp`. It runs a question itself or talks to a Gannet
  server.
- The REST API under `/api`: start, list, read, cancel, resume and delete
  runs, read a run's events and report, and list the services.
- The MCP server at `/mcp`, and `gannet mcp` for a local client such as Claude
  Code. Its tools are `start_research`, `get_research`, `list_runs` and
  `list_services`.
- Sign-in modes: none (this machine only), API keys, and OpenID Connect.

### Providers

- 8 kinds of model: Ollama, OpenAI, OpenAI-compatible servers (vLLM,
  llama.cpp, NVIDIA NIM, Lemonade), Azure OpenAI, Anthropic, Gemini,
  OpenRouter and DeepSeek.
- 9 search services: SearXNG, Tavily, Brave, Serper, Firecrawl, Parallel, Exa,
  Bright Data and DuckDuckGo (a last resort).
- 8 readers: the built-in reader, Jina, Firecrawl, Tavily Extract, Bright Data
  Unlocker, Byparr, Parallel Extract and Exa Contents. A page that blocks one
  reader falls through to the next.
- Run storage on local disk, or on S3-compatible storage such as Cloudflare
  R2.
- The services reference lists each provider's settings and its terms notes:
  `docs/services.md`.

### Self-hosting

- `compose.yaml` runs Gannet with SearXNG, and with a local Ollama through the
  `ollama` profile, so a first run needs no keys. It uses the published image
  `ghcr.io/dbhq-uk/gannet:1.0.0`. `compose.build.yaml` builds from source
  instead. `compose.nvidia.yaml` and `compose.amd.yaml` add a GPU.
- A Byparr reader build in `deploy/docker/byparr/` reads pages behind
  "checking your browser" screens and reports a missing page's status.
- `deploy/docker/` is a deployment for a server of your own: Gannet, Byparr
  and SearXNG on separate networks, and an outbound firewall script
  (`egress-firewall.sh`) that stops the browser and the search service
  reaching private addresses.
- The image is multi-architecture (linux/amd64 and linux/arm64) and carries an
  SBOM and a provenance attestation.

### Documentation and site

- Documentation in `docs/`: a tutorial, how-to guides, the configuration and
  services references, and how it works.
- [gannet.dbhq.uk](https://gannet.dbhq.uk/): what Gannet does, and four guides
  on deep research, search APIs and judging sources.
