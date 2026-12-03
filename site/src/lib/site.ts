// gannet.dbhq.uk - the structured copy for the site.
//
// WHY THIS SITE IS SHAPED THE WAY IT IS. It is a search site, as terraken's is.
// Worldwide Google Ads volume, English, measured 21 Oct 2026 and recorded in
// full in research records kept outside this repository:
//
//   source credibility (and its cluster)     17,180 / month
//   searxng docker, api, query url, ...       9,700
//   open deep research, local deep research   3,380
//   perplexity alternative (and variants)     2,480
//   deep research agent, ai research agent    2,450
//
// THE BRAND TERM IS A BIRD. "gannet" is 49,500 a month and every result in the
// top ten is about the seabird; "gannet ai" is 50. So the home page targets
// "deep research agent", says what the tool is in its first line, and does not
// lean on the name. The phrases that describe Gannet best - "cited answers ai",
// "verify ai citations", "self hosted deep research" - measure near zero.
//
// WHAT MAY BE SAID HERE. Gannet is RELEASED (v1.0.0, a container image at
// ghcr.io/dbhq-uk/gannet and the source on GitHub). So:
//
//   - `status` is shown on every page that describes the tool;
//   - what Gannet does is written as what it does, and every claim is held to
//     the code and the docs in the repository;
//   - a capability that has NOT shipped is still never written as though it
//     had. tests/content.test.mjs fails on phrases that only make sense for a
//     capability Gannet does not have yet (UNSHIPPED in that file); each comes
//     off the list in the PR that ships the thing it names.
//
// A site that oversells a research tool by one feature has spent the thing a
// research tool is selling.

export const REPO = "https://github.com/dbhq-uk/gannet";

export const site = {
  url: "https://gannet.dbhq.uk",
  name: "Gannet",
  tagline: "Dives deep, cites everything",
  lead:
    "Gannet is an open-source deep research agent written in C# by DBHQ. It takes a question, plans the research, searches the web, weighs each source and writes a report in which every claim is cited to a page it actually read.",
  // The sibling cross-link block in the footer. One-way on purpose (Dan, 21 Oct
  // 2026): Gannet lists the other sites, and their footers do not list gannet.
  also: [
    { label: "DBHQ", href: "https://dbhq.uk/", desc: "the practice that publishes this." },
    { label: "skills", href: "https://skills.dbhq.uk/", desc: "free agent skills for Claude Code and Codex." },
    { label: "terraken", href: "https://terraken.dbhq.uk/", desc: "rank a Terraform plan by how much damage it can do." },
    { label: "heliograph", href: "https://docs.heliograph.io/", desc: "debug a remote machine through an operator, using Git." },
  ],
} as const;

// The status line. Its words are pinned by tests/content.test.mjs on the home
// page; change them only when the state they describe changes.
export const status = {
  label: "Released",
  text: "Gannet v1.0.0 is out, and you run it on your own machine.",
  link: { label: "Get Gannet on GitHub", href: REPO },
} as const;

// ---------------------------------------------------------------------------
// Navigation: the four guides. The footer renders the same list, which keeps
// every page one click from every other.
// ---------------------------------------------------------------------------

export interface NavItem {
  path: string;
  label: string;
  crumb: string;
  /** One line for the cards that list the guides. */
  blurb: string;
}

export const nav: readonly NavItem[] = [
  {
    path: "/open-source-deep-research/",
    label: "Open-source deep research",
    crumb: "Open-source deep research",
    blurb: "The open deep research agents compared: what each searches, what it runs on and how it cites.",
  },
  {
    path: "/perplexity-alternative/",
    label: "Perplexity alternatives",
    crumb: "Perplexity alternatives",
    blurb: "Hosted and self-hosted answer engines, and how to tell whether one is a real replacement.",
  },
  {
    path: "/source-credibility/",
    label: "Source credibility",
    crumb: "Source credibility",
    blurb: "What makes a source credible, and the methods fact-checkers actually use to judge one.",
  },
  {
    path: "/searxng-search-api/",
    label: "SearXNG API",
    crumb: "SearXNG search API",
    blurb: "Run SearXNG in Docker, turn on its JSON API and use it as a free search API for an agent.",
  },
];

// ---------------------------------------------------------------------------
// The three rules, shown as glass cards over the hero photograph. Each is true
// of the code; the file that holds it is named on the page.
// ---------------------------------------------------------------------------

export interface Rule {
  h: string;
  p: string;
}

export const rules: readonly Rule[] = [
  {
    h: "Every citation points at a page the run fetched",
    p: "Every source gets an ID the moment it is fetched. The writer may cite only those IDs, and the citation checker removes anything else.",
  },
  {
    h: "No search result text is written to disk",
    p: "Page text lives in memory for one run. Run records keep the plan, the report and the source list: URL, title and score.",
  },
  {
    h: "Your model, your search service",
    p: "A cloud model or a local one, and a choice of search service, picked per run. Ollama with self-hosted SearXNG is the path with no keys.",
  },
];

// ---------------------------------------------------------------------------
// The four stages of the research workflow (docs/architecture.md).
// ---------------------------------------------------------------------------

export interface Stage {
  n: string;
  h: string;
  p: string;
}

export const stages: readonly Stage[] = [
  {
    n: "01",
    h: "Plan",
    p: "The main model breaks the question into the searches that would answer it.",
  },
  {
    n: "02",
    h: "Search",
    p: "A search agent runs the plan through the search service chosen for the run, and readers fetch each page, falling back to the next reader when a page blocks one.",
  },
  {
    n: "03",
    h: "Weigh",
    p: "Each source gets a credibility score from its domain and path, and a fast model pulls the findings out of each page.",
  },
  {
    n: "04",
    h: "Write",
    p: "The main model writes the report from the findings, citing source IDs. Unknown IDs are removed, the rest are numbered, and the reference list is set in APA, MLA, Chicago or IEEE.",
  },
];

// The model, search and reader choices, counted from the code and listed in
// docs/services.md: 8 kinds of model, 9 search services and 8 readers.
export const choices = {
  models: ["Ollama", "OpenAI", "OpenAI-compatible (vLLM, llama.cpp)", "Azure OpenAI", "Anthropic", "Gemini", "OpenRouter", "DeepSeek"],
  search: ["SearXNG", "Tavily", "Brave", "Serper", "Exa", "Firecrawl", "Parallel", "Bright Data", "DuckDuckGo"],
  readers: ["Built-in", "Jina", "Firecrawl", "Tavily Extract", "Byparr", "Bright Data Unlocker", "Parallel Extract", "Exa Contents"],
} as const;

// What v1.0.0 ships, and what to know before you start. The limits come from
// docs/large-machines.md, docs/services.md and deploy/docker/README.md.
export const release = {
  shipped: [
    "The research workflow, with checkpoints so an interrupted run can resume",
    "A web UI, a command line, a REST API and an MCP server",
    "Citation checking and numbering, in four reference styles",
    "Credibility scoring, with rules a user can extend",
    "Report export to Markdown, HTML and text",
    "Docker Compose with SearXNG and Ollama, and a deployment with an outbound firewall",
  ],
  limits: [
    "A small local model writes a plain report; a bigger model or a cloud model writes a better one",
    "DuckDuckGo is a last resort: it challenges requests from datacentre addresses",
    "The server deployment runs one research run at a time",
    "The GPU set-up for large machines has not been tested on real hardware",
  ],
} as const;

// ---------------------------------------------------------------------------
// FAQs. Each renders on its page and in that page's structured data, word for
// word: tests/content.test.mjs checks the two agree.
// ---------------------------------------------------------------------------

export interface Faq {
  q: string;
  a: string;
}

export const homeFaqs: readonly Faq[] = [
  {
    q: "Is Gannet released?",
    a: "Yes. Gannet v1.0.0 is released. The container image is at ghcr.io/dbhq-uk/gannet and the source is on GitHub. The web UI, the command line, the REST API and the MCP server all run.",
  },
  {
    q: "Is Gannet free?",
    a: "Yes. Gannet is open source under the MIT licence. It runs on your own machine with your own keys, or with no keys at all on a local model through Ollama and a SearXNG instance you host.",
  },
  {
    q: "How do I run Gannet?",
    a: "Clone the repository, copy .env.example to .env and set SEARXNG_SECRET, then run docker compose --profile ollama up -d. Compose pulls the published image and starts SearXNG and Ollama beside it. Pull the two Ollama models, then open http://127.0.0.1:8080.",
  },
  {
    q: "How is it different from ChatGPT or Gemini deep research?",
    a: "Those are hosted services that use their own model and their own search. Gannet runs where you choose, with the model and search service you choose, and cites only pages the run actually fetched. Anything else is removed before the report is numbered.",
  },
  {
    q: "What is Gannet built with?",
    a: "C# on .NET 10 and Microsoft Agent Framework Workflows, with a Blazor web UI. Models are reached through Microsoft.Extensions.AI, so the provider is configuration rather than code.",
  },
];
