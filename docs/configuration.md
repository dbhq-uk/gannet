# Configuration reference

Every setting gannet reads, in one place. `DocsTests` fails when a setting
is added to the code without a line here.

## How to set a setting

All settings live under the `Gannet` section. Write the same key in any of
these ways:

- **appsettings or a JSON file:** nested objects, `"Gannet": { "Runs": {
  "MaxConcurrent": 3 } }`.
- **Environment variable:** replace each `:` with `__`, for example
  `Gannet__Models__local__Provider=Ollama`. This is how `compose.yaml` and
  `.env` set them.
- **User secrets (for `dotnet run`):** `dotnet user-secrets set
  "Gannet:Models:sonnet:ApiKey" "sk-..." --project src/Gannet.Web`.

Keys never go in a file you commit. Marked **secret** below: gannet never
logs or serialises these.

In the names below, `<name>` is a name you choose (a model called `local`, a
search service called `searxng`), and `0` is a list position (0, 1, 2 ...).

## Defaults

- `Gannet:Defaults:Main` (string, none) - the model that plans, searches and
  writes. A key under `Gannet:Models`.
- `Gannet:Defaults:Fast` (string, none) - the model that reads sources. A
  key under `Gannet:Models`. A small, quick model is best here.
- `Gannet:Defaults:Search` (string, none) - the search service. A key under
  `Gannet:Search`. With no search service configured, gannet uses Tavily in
  its keyless mode.
- `Gannet:Defaults:Readers` (list of strings, `builtin`) - reader names, in
  the order to try them. A reader that fails hands the page to the next.
- `Gannet:Defaults:CitationStyle` (string, `apa`) - `apa`, `mla`, `chicago`
  or `ieee`.

## Budget

Limits on one run. A run's own request can lower or raise them within the
bounds shown.

- `Gannet:Budget:MaxSearches` (number, 6) - searches per round, 1 to 30.
- `Gannet:Budget:ResultsPerSearch` (number, 5) - results kept per search, 1
  to 10.
- `Gannet:Budget:MaxPages` (number, 12) - pages read per run, 0 to 40.
  Only pages read are cited. Page text a search service returns with its
  results counts as read and does not use this budget; otherwise this caps
  the sources a report can cite.
- `Gannet:Budget:MaxRounds` (number, 1) - follow-up search rounds, 0 to 3.
- `Gannet:Budget:MaxSections` (number, 8) - sections in the report, 1 to 12.
- `Gannet:Budget:MinCredibility` (number, 40) - sources scored below this,
  0 to 100, are dropped.

## Runs

- `Gannet:Runs:MaxConcurrent` (number, 2) - runs at the same time. The rest
  wait in a queue.
- `Gannet:Runs:ModelConcurrency` (number, 4) - model calls one run makes at
  once (reading sources, writing sections), kept between 1 and 32. Raise it
  on a big local machine, and raise Ollama's `OLLAMA_NUM_PARALLEL` to match.
- `Gannet:Runs:ResumeOnStart` (true or false, true) - pick up runs a
  previous process left queued, running or interrupted. The CLI turns this
  off.

## Storage

- `Gannet:Storage:Kind` (string, `Local`) - `Local` or `S3`.
- `Gannet:Storage:Path` (string, the user's local application data folder
  plus `gannet`) - the folder for run records, event logs, checkpoints and
  the keys that sign cookies (in a `keys` folder inside it). The Docker
  image sets it to `/data`.
- `Gannet:Storage:S3:ServiceUrl` (string, none) - the S3 endpoint, for
  example a Cloudflare R2 or MinIO address.
- `Gannet:Storage:S3:Bucket` (string, none) - the bucket name.
- `Gannet:Storage:S3:AccessKeyId` (string, none, **secret**) - the access
  key ID.
- `Gannet:Storage:S3:SecretAccessKey` (string, none, **secret**) - the
  secret access key.
- `Gannet:Storage:S3:Region` (string, `auto`) - the region.

Storage holds metadata and findings only. It never holds search or reader
result text (see [architecture](architecture.md)).

## Readers

- `Gannet:Readers:MaxCharacters` (number, 8000) - the most page text kept
  from one source.
- `Gannet:Readers:AllowPrivateAddresses` (true or false, false) - lets the
  built-in reader fetch loopback, private and link-local addresses. Page
  addresses come from search results and from the model, so they are not
  trusted. Turn this on only for a self-hosted setup that needs it.
- `Gannet:Readers:Proxy:Url` (string, none) - an HTTP proxy for the
  built-in reader.
- `Gannet:Readers:Proxy:Username` (string, none) - the proxy user.
- `Gannet:Readers:Proxy:Password` (string, none, **secret**) - the proxy
  password.
- `Gannet:Readers:Services:<name>:Type` (string, the entry's name) - which
  reader this entry is. See [services](services.md).
- `Gannet:Readers:Services:<name>:ApiKey` (string, none, **secret**) - the
  service's key. Without one, services that have a keyless mode use it.
- `Gannet:Readers:Services:<name>:Endpoint` (string, the service's own
  address) - use another address, for a self-hosted or compatible server.
  Required for `byparr`, such as `http://byparr:8191`.
- `Gannet:Readers:Services:<name>:Zone` (string, none) - the Bright Data
  zone.
- `Gannet:Readers:Services:<name>:TimeoutSeconds` (whole number from 1 to
  600, 60) - for `byparr`: how long one page may take, in seconds. A page
  waits up to this long for a free browser, then Byparr gets this long plus
  15 seconds to answer, so the worst case is twice this plus 15 seconds.
- `Gannet:Readers:Services:<name>:MaxConcurrent` (whole number, 2) - for
  `byparr`: how many pages it loads at once, for the whole process and per
  Byparr address. Each page is a browser. The first entry started for an
  address sets the cap for that address.
- `Gannet:Readers:Services:<name>:Keyless` (true or false, false) - use the
  service without its key, even when one is set.
- `Gannet:Readers:Services:<name>:Country` (string, none) - a two-letter
  country code, where the service takes one.

## Models

One entry per model you want to choose from. The entry's name is what
`Defaults:Main` and `Defaults:Fast` refer to.

- `Gannet:Models:<name>:Provider` (string, required) - `Ollama`, `OpenAI`,
  `OpenAICompatible`, `AzureOpenAI`, `Anthropic`, `Gemini`, `OpenRouter` or
  `DeepSeek`.
- `Gannet:Models:<name>:Endpoint` (string, the provider's own address) -
  where the server is. Needed for `OpenAICompatible` and `AzureOpenAI`;
  Ollama defaults to `http://localhost:11434`.
- `Gannet:Models:<name>:Model` (string, required) - the model ID the
  provider knows, such as `qwen2.5:3b` or `claude-sonnet-5-5`.
- `Gannet:Models:<name>:ApiKey` (string, none, **secret**) - the provider's
  key. Not needed for Ollama.
- `Gannet:Models:<name>:ContextWindow` (number, found automatically) - the
  context window in tokens. Overrides what gannet finds. Ollama's window is
  capped at 32,768 unless you set this.
- `Gannet:Models:<name>:SupportsTools` (true or false, found automatically)
  - whether the model can call tools. Agent mode needs this and a window of
  at least 16,000 tokens.
- `Gannet:Models:<name>:MaxOutputTokens` (number, 4096) - the most tokens
  the model writes in one reply. Only the `Anthropic` provider reads it; the
  others use their own limits.

## Search

One entry per search service. The entry's name is what `Defaults:Search`
refers to.

- `Gannet:Search:<name>:Type` (string, the entry's name) - which service
  this is: `tavily`, `searxng`, `brave`, `serper`, `firecrawl`, `parallel`,
  `exa`, `brightdata` or `duckduckgo`.
- `Gannet:Search:<name>:ApiKey` (string, none, **secret**) - the service's
  key.
- `Gannet:Search:<name>:Endpoint` (string, the service's own address) - use
  another address. SearXNG needs this: `http://searxng:8080` in Compose.
- `Gannet:Search:<name>:Zone` (string, none) - the Bright Data zone.
- `Gannet:Search:<name>:Keyless` (true or false, false) - use the service
  without its key, even when one is set.
- `Gannet:Search:<name>:TimeoutSeconds` (whole number, none) - not used by
  any search service; it is shared with the readers' `byparr` entry.
- `Gannet:Search:<name>:MaxConcurrent` (whole number, none) - not used by any
  search service; it is shared with the readers' `byparr` entry.
- `Gannet:Search:<name>:Country` (string, `gb` for Bright Data) - a
  two-letter country code, where the service takes one.

## Sign-in

See [sign-in](sign-in.md) for how to choose a mode.

- `Gannet:Auth:Mode` (string, `None`) - `None`, `ApiKey` or `Oidc`.
- `Gannet:Auth:AllowUnauthenticatedNetwork` (true or false, false) - lets
  `None` mode answer beyond this machine. For a container whose port is
  published on `127.0.0.1` only.
- `Gannet:Auth:ApiKeys:0:Name` (string, required) - the key's name, which is
  also the owner of the runs it starts. Not `local`.
- `Gannet:Auth:ApiKeys:0:Sha256` (string, required) - the SHA-256 hash of
  the key, 64 hexadecimal characters. `gannet keys new <name>` makes both.
- `Gannet:Auth:Admins` (list of strings, none) - owners (emails or key
  names) who can see every user's runs.
- `Gannet:Auth:Oidc:Authority` (string, none) - the OpenID Connect issuer
  address. Needed in `Oidc` mode.
- `Gannet:Auth:Oidc:ClientId` (string, none) - the client ID. Needed in
  `Oidc` mode.
- `Gannet:Auth:Oidc:ClientSecret` (string, none, **secret**) - the client
  secret.

## Endpoints

Switch off any way in that you do not use.

- `Gannet:Endpoints:Ui` (true or false, true) - the web UI.
- `Gannet:Endpoints:Api` (true or false, true) - the REST API at `/api`.
- `Gannet:Endpoints:Mcp` (true or false, true) - the MCP server at `/mcp`.

## Other

- `Gannet:PromptsDirectory` (string, none) - a folder of prompt files that
  replace gannet's built-in prompts, by file name.
- `Gannet:CredibilityRulesFile` (string, none) - a JSON file that replaces
  the built-in credibility rules (the trusted-domain list and the scores).
- `Gannet:PublicUrl` (string, none) - the address people reach this
  instance at. Used for live links in API and MCP answers. When it starts
  with `https://`, sign-in cookies are always Secure and the Oidc redirect
  uses it, which a proxy that ends TLS needs.
