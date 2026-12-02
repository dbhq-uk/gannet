# Services reference

What gannet can talk to: model providers, search services and readers. Set
each under `Gannet:Models`, `Gannet:Search` and `Gannet:Readers:Services`
(see [configuration](configuration.md)). `gannet services` and the Services
page in the web UI list what is configured and can check each one.

## Model providers

Set `Gannet:Models:<name>:Provider` to one of these.

- `Ollama` - a local Ollama server. `Endpoint` defaults to
  `http://localhost:11434`; no `ApiKey`. gannet reads the model's trained
  context and its tool support from Ollama, caps the window at 32,768 tokens
  unless you set `ContextWindow`, and sends that window as `num_ctx` on
  every request.
- `OpenAI` - the OpenAI API. `ApiKey` required; no `Endpoint`.
- `OpenAICompatible` - any server that speaks the OpenAI chat format (vLLM,
  llama.cpp, NVIDIA NIM, Lemonade). `Endpoint` required, for example
  `http://host:8080/v1`; `ApiKey` is optional. gannet asks the server for
  the context it is running with. Tool support is not reported by these
  servers, so set `SupportsTools` to true once tool calling is on in the
  server. llama.cpp needs `--jinja` for that.
  - Lemonade: set `Endpoint` to its API root, for example
    `http://host:13305/api/v1`. gannet reads the context window from
    `<Endpoint>/health` (`ctx_size` of the loaded model whose name matches
    `Model`; the model must be loaded, so load it first). Set
    `SupportsTools` to true for agent mode, and only with a model that
    supports tool calling (Lemonade labels these `tool-calling`).
- `AzureOpenAI` - Azure OpenAI. `Endpoint` required, ending
  `/openai/v1/`; `ApiKey` required.
- `Anthropic` - the Claude API. `ApiKey` required.
- `Gemini` - the Gemini Developer API. `ApiKey` required.
- `OpenRouter` - OpenRouter. `ApiKey` required. The window and tool support
  come from OpenRouter's own catalogue.
- `DeepSeek` - the DeepSeek API. `ApiKey` required. Thinking is switched
  off, because the API wants the reasoning sent back on every request.

### Context window and tool rules

`ContextWindow` and `SupportsTools` in configuration always win. Otherwise:

- `Ollama`: the window is the model's trained context, capped at 32,768
  tokens; tool support is what Ollama reports.
- `OpenAICompatible`: the window is what the server reports it is running
  with. If the server does not answer, gannet falls back to its table of
  documented windows for that model ID, then 8,192 tokens. Tool support is
  `false` unless you set it, because these servers do not report it. The
  table never decides tool support here, even when the window is pinned or
  the server did not answer.
- `OpenRouter`: the window and tool support are what OpenRouter's catalogue
  reports; if it does not answer, 8,192 tokens and no tools.
- `OpenAI`, `AzureOpenAI`, `Anthropic`, `Gemini` and `DeepSeek`: gannet's
  table of documented windows and tool support for the model ID, then 8,192
  tokens and no tools for an ID the table does not list.

gannet runs in **agent mode** (the model drives the search with tools) only
when the main model supports tools and has a window of at least 16,000
tokens. Otherwise it runs in **fixed mode**. See
[architecture](architecture.md).

## Search services

Set `Gannet:Search:<name>:Type` (or name the entry after the type). The
notes under each are gannet's own terms notes, from the code.

- `searxng` - your own SearXNG. Set `Endpoint`. Free. Needs `html` and
  `json` in SearXNG's `search.formats`, or it answers 403 to gannet; the
  file in `deploy/searxng/settings.yml` does this. The terms of the engines
  it queries still apply.
- `tavily` - `ApiKey`, or no key for its keyless mode. Keyless mode is rate
  limited and best effort; add a key or run SearXNG for more. Tavily may use
  inputs to its AI features to train models (its terms s.6.5).
- `brave` - `ApiKey`. Transient storage only, and results may not be used to
  train or evaluate AI models (Search API Terms, 1st September 2026).
- `serper` - `ApiKey`. Google results collected by scraping; Serper's terms
  give no legal shield.
- `firecrawl` - `ApiKey`, or keyless. 1,000 free credits a month; keyless
  use has an unpublished daily cap per IP address.
- `parallel` - `ApiKey`. Results may go into a report for the person who
  asked, but never into a cache for later queries (Customer Terms s.2(b),
  s.2(c)(xi) and s.4(b)).
- `exa` - `ApiKey`. Terms s.4.2(a) restrict copying or displaying results
  without written permission; gannet keeps them in memory for the one
  report.
- `brightdata` - `ApiKey` and `Zone`; `Country` is a two-letter code
  (default `gb`). Bright Data "may retain data Client has collected and may
  use it for its own purposes in its sole discretion": avoid it for
  confidential questions.
- `duckduckgo` - no key. The last resort: no API terms, robots.txt
  disallows `/html`, and requests from datacentre addresses are often
  challenged. In a live check on 1st December 2026 it answered every search
  from a datacentre address with a bot challenge, so use SearXNG or a keyed
  service instead.

## Readers

A reader turns a page address into text. List the ones you want, in order,
in `Gannet:Defaults:Readers`. `builtin` is always there and needs no
configuration.

A 404 or 410 from a reader ends the chain: the page is gone, so no browser or
paid reader is tried for it.

- `builtin` - fetches the page from this machine; no third party sees the
  address. It refuses private addresses unless
  `Gannet:Readers:AllowPrivateAddresses` is true.
- `jina` - Jina Reader. Always configured; `ApiKey` is optional. The most
  permissive terms found (no restriction on output, s.4.3; no training on
  inputs). Keyless: 20 pages a minute per address.
- `firecrawl` - renders JavaScript pages. One credit per page; keyless use
  has a per-address daily cap.
- `tavily-extract` - keyless mode is rate limited and best effort.
- `brightdata-unlocker` - `ApiKey` and `Zone`. Bright Data "may retain data
  Client has collected and may use it for its own purposes in its sole
  discretion": avoid it for confidential questions.
- `byparr` - a self-hosted headless browser with FlareSolverr's HTTP API
  ([Byparr](https://github.com/ThePhaseless/Byparr), GPL-3.0). It gets past
  "checking your browser" pages that the built-in reader cannot. `Endpoint`
  is required, such as `http://byparr:8191`; `TimeoutSeconds` (60) and
  `MaxConcurrent` (2) are optional. Self-hosted: no third party sees the
  address, but some sites' terms forbid automated access, so read gently.
  Each page starts a browser, so list it after `builtin` and before
  `brightdata-unlocker`: `builtin`, `byparr`, `brightdata-unlocker`. A 404 or
  410 from the built-in reader ends the chain, so a site that answers a bot
  with 404 never reaches Byparr. To report a missing page (404 or 410) Byparr
  needs gannet's own build (`deploy/docker/byparr/`); stock Byparr does not
  pass the page's status on. Run Byparr on a network that cannot reach
  private addresses: gannet checks the address it sends, but the browser
  follows redirects and runs page script itself. The service check starts a
  real browser and reads `https://example.com/`.
- `parallel-extract` - output may go into this report only, never into a
  cache for later queries (Customer Terms s.2(b), s.2(c)(xi) and s.4(b)).
- `exa-contents` - terms s.4.2(a) restrict copying or displaying output
  without written permission; kept in memory for this report only.

### Proxy

`Gannet:Readers:Proxy:Url`, with `Username` and `Password`, sends the
built-in reader's requests through an HTTP proxy.

## Why results are never stored

Some providers' terms limit keeping their results. Parallel's Customer Terms
s.2(c)(xi) bars making outputs from previous queries available for future
uses, and s.4(b) bars copying, caching or storing them in connection with AI
and data-selling services. So gannet holds page text in memory for one run and
writes only metadata and findings to disk.
