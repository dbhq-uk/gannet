# How gannet works

## The shape

gannet's research runs as one workflow, built on Microsoft Agent Framework
Workflows. The four stages (plan, search, synthesise, write) follow the shape
of [deep-research-agent](https://github.com/tarun7r/deep-research-agent),
which inspired gannet. The code is gannet's own.

```
plan -> [mode] -> search-agent | fixed-search -> score -> extract -> gap-check
gap-check -> [search again] -> the same search step   (at most MaxRounds times)
gap-check -> [done] -> write -> assemble -> output
```

- **plan** turns the question into search queries and report sections.
- **search-agent** (agent mode) lets the model drive the search with tools:
  it chooses queries and which pages to read.
- **fixed-search** (fixed mode) runs the planned queries and reads the best
  results with plain code, no tools.
- **score** rates each source's credibility from its domain and type
  (`credibility-rules.json`). Sources below `Gannet:Budget:MinCredibility`
  are dropped.
- **extract** pulls findings out of each kept source whose page was read.
  A source seen only as a search result gives no findings, so it is never
  cited; if a later round reads its page, that round extracts it.
- **gap-check** asks whether the findings answer the question. If not, and
  rounds remain, it searches again.
- **write** writes each section from the findings.
- **assemble** joins the sections, checks the citations and builds the
  reference list.

## Agent and fixed mode

Agent mode needs a main model with tool support and a context window of at
least 16,000 tokens. Smaller or tool-less models run in fixed mode. gannet
chooses on its own; a run can ask for one. In agent mode the model drives the
search, but code holds the evidence: sources are recorded by code when a tool
fetches them, not by what the model says.

## The evidence rule

Every citation points at a source the run fetched.

1. A source gets an ID (`S1`, `S2`) the moment a tool fetches it.
2. The writer cites IDs, not numbers or addresses.
3. `CitationChecker` removes any citation that is not a fetched source's ID.
4. `CitationNumberer` turns IDs into the numbers in the report, in the order
   they first appear, and builds the reference list in the chosen style.

Findings come only from pages the run read, never from search snippets, so
every reference is a page the run read. Snippets help the search step choose
what to read. A run needs findings from at least two sources. With a search
service that returns only snippets, the page budget
(`Gannet:Budget:MaxPages`) sets how many sources a report can cite; page text
a search service returns with its results counts as read without using it.
The writer and the final assembly hold to the same rule, so a run saved
before this rule and resumed later cites no unread source either.

Citation numbers are never read out of model text any other way.

## What is stored

Stored: run records, event logs and checkpoints. They carry metadata (the
question, settings, source addresses and titles, scores, timings) and
findings.

Never stored: search or reader result text. Page text lives in memory for one
run and is written only through `StorePage`. Some providers' terms limit
keeping results (Parallel Customer Terms s.2(b), s.2(c)(xi) and s.4(b)).

API keys never leave configuration.

## Checkpoints and resume

The workflow saves a checkpoint as it goes. If the process stops, a run left
queued, running or interrupted is picked up at start
(`Gannet:Runs:ResumeOnStart`) and carries on from its checkpoint, skipping
sources and sections it has finished. Executor IDs and the saved state's
names are therefore fixed: renaming one breaks every interrupted run.

Page text and snippets live in memory only. After a process restart, a
source whose page was read is read again once, free of the page budget. If
that read fails, Extract gives it no findings and says so in a note.

## Four front ends, one service

The web UI, the REST API, the MCP server and the `gannet` command all call
the same `RunService`. It queues runs, enforces `MaxConcurrent`, records
events and serves reports. The UI shows live progress from the event log. The
CLI runs a run itself, or talks to another instance with `--server`.
