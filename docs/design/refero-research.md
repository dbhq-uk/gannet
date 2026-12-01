# Gannet UI: Refero research and three directions

Researched on 1st December 2026 with the live Refero MCP (styles, then screens, then one flow). Raw results are kept in `docs/design/research/refero-raw-results.md`.
Fixed by Dan: built on Tabler 1.7.0 with CSS variable overrides; the look is not the DBHQ brand; the wordmark (`assets/lockup.svg`, `assets/lockup-white.svg`) is the only brand element; British English, no em or en dashes, no full stop on headings, labels or buttons.

## What was judged not good enough in round one

I opened `mockups/v1/shots/a-paper-1440.png` and `c-research-console-1440.png`. Both are stock Tabler with a different background. Cards everywhere, the same rounded boxes at every level, small grey type, a one-line search strip that looks like three more cards, and a report that is a narrow column in an empty page. Nothing says "research tool", and the report, which is the product, gets the least design. The three directions below differ in structure, not in theme: how the page is divided, how the four chats read, and how a citation behaves.

## How Refero shaped the brief

- Refero styles only cover marketing pages. They were used for visual language (type, colour discipline, surfaces, rules). Product behaviour came from screens and the one flow.
- No Refero reference shows four parallel chats side by side. That layout is Gannet's own. The closest evidence is the three-column research workspaces (R7, R17) and the four-column board (R15), which prove that narrow parallel columns with status headers are readable when each has a fixed header and its own scroll.
- Every research product in the set puts sources in a side panel or a drawer, with source name, title and a snippet (R7, R8, R9). Gannet adds a score and the reader, so the reference row is richer than any of those.
- The one complete research flow (R17) shows: a progress card with a stop control, a live list of reads with a running source count, a closing status line ("Research completed in 3m, 16 sources, 23 searches"), then the answer and a Sources block. Gannet's run header copies that closing line pattern as counters.

## References

| # | Refero ID | Title | Source URL | Preview image | What it shows |
|---|---|---|---|---|---|
| R1 | 7400d6a2-31ca-4885-92c3-b051003a002a | Style: Paradigm, editorial workflow theatre | https://paradigmai.com | https://images.refero.design/videos/paradigmai.com/68764fca-ab68-4e3b-a8ae-f62f7e331894/keyframes/0.jpg | Cool paper, midnight ink, 0.5px ruled chassis, 4px flat cards, fine serif for headings, 12px uppercase eyebrows, electric blue only for focus and underlines |
| R2 | 65cb9c89-e617-4393-b0e0-e473c907b4d0 | Style: Firecrawl, embers on graph paper | https://firecrawl.dev | https://images.refero.design/videos/firecrawl.dev/12c7e7bb-d3a1-4393-b144-7dff5a990840/keyframes/0.jpg | Workbench canvas, contiguous ruled cells, numbered mono chapter markers, one orange accent, compact 36px controls |
| R3 | d26e085c-fb77-4a28-9416-2b9edc580be9 | Style: Reflag, the developer workbench | https://reflag.com | https://images.refero.design/videos/reflag.com/9e663c3e-c973-457e-a4da-a9ff1be13747/keyframes/0.jpg | Near-black canvas, 1px #22232a borders, no shadows, left rail, right annotation gutter, green status dot only |
| R4 | 9ac1d116-0743-490c-acae-0feb6c3d2785 | Style: Readwise, paper in sunlight | https://readwise.io | https://images.refero.design/videos/readwise.io/49fbfbc1-a2b5-4435-8cf4-cbd91ebec2cd/keyframes/0.jpg | Highlighter-yellow annotation marks on a reading surface |
| R5 | 640095e2-c865-4916-8d6b-c4f885d6d406 | Style: Neon, phosphor signal machinery | https://neon.com | https://images.refero.design/videos/neon.com/0280fcf6-7d38-45dd-83d5-d1a6ea79719d/keyframes/0.jpg | Terminal strips and mono banners on black (considered for C, not chosen: green wash too strong for long reading) |
| R6 | 927152b9-0309-47aa-aeb4-06a4c1b946ef | Style: Warp, executable field notes | https://warp.dev | https://images.refero.design/videos/warp.dev/7c0629f0-8363-4693-bd9d-06ad8ac5402c/keyframes/0.jpg | Light technical paper, semi-mono headings, fine ruled frames (considered for B) |
| R7 | cfabfb60-e991-4ba6-9772-a6686fbe3e40 | Screen: Meta AI, thinking state with steps and sources drawer | https://www.meta.ai/prompt/348ab1d9-8995-495c-a40f-7ab2ff396d87 | https://images.refero.design/screenshots/meta.ai/desktop/cfabfb60-e991-4ba6-9772-a6686fbe3e40_preview.jpg | Three-column research view: nav, query, right drawer of steps and sources |
| R8 | ac31df3b-1a8e-4870-862e-b3ba51b41329 | Screen: Perplexity, "17 sources" panel | https://www.perplexity.ai/search/tell-me-about-metacognition-NYKZg9lqQTe2ucYh5IXqZg?0=d | https://images.refero.design/screenshots/perplexity.ai/desktop/2d465201-cc83-4f03-bf73-7f6e6c54c79d_preview.jpg | Source cards with name, title and snippet in a right panel |
| R9 | a05beb24-37ec-4d63-b9a4-5db889d8ec3e | Screen: Delphi, dark citations drawer | https://www.delphi.ai/jimgoetz/chat/c9775754-1f2e-4d06-a99e-699b6dd85c42 | https://images.refero.design/screenshots/delphi.ai/desktop/a05beb24-37ec-4d63-b9a4-5db889d8ec3e_preview.jpg | One featured source plus stacked supporting references, expand and open |
| R10 | 460a871f-0c2e-4558-9cfd-6bf2459cb7c2 | Screen: Parallel, chat answer with source links | https://platform.parallel.ai/play/chat | https://images.refero.design/screenshots/parallel.ai/desktop/b5ded2aa-394a-4bd8-8dc3-8546ea884fa3_preview.jpg | Answer with summary and sources, speed dropdown beside the send button (start-page option pattern) |
| R11 | 797144d1-abb3-4ec9-95dc-8f63166d6658 | Screen: Factory, collapsible thinking and terminal panels | https://app.factory.ai/sessions/ymd2wPcJi6iZ1lV0sk8I | https://images.refero.design/screenshots/factory.ai/desktop/67e27dd9-32d9-4217-a696-0acf8c899b5c_preview.jpg | Dark agent chat where tool calls and reasoning collapse into panels |
| R12 | f92a4464-4b51-4b58-8a9c-ff6b09f99237 | Screen: Gladia, live session with Control and Logs tabs | https://app.gladia.io/live/new | https://images.refero.design/screenshots/gladia.io/desktop/f92a4464-4b51-4b58-8a9c-ff6b09f99237_preview.jpg | Dark live view: timestamped stream in the centre, log filters and a stop pill at the side |
| R13 | a09f3c65-c0a6-421d-8bf8-71c57485e4d4 | Screen: Cofounder, flow logs with filter | https://app.cofounder.co/flows/e50d03af-50d0-45d2-b8d5-ecf86ad033f2/edit | https://images.refero.design/screenshots/cofounder.co/desktop/4af7fcd1-68bd-49a9-9d46-fcd4c1efed3a_preview.jpg | Light timestamped log list under tabs and a filter control |
| R14 | 1141e627-682d-4219-a1bd-9efc6e15fcee | Screen: Weights & Biases, run page | https://wandb.ai/wandb/wandb_example/runs/3g582h4m?workspace=user-refero | https://images.refero.design/screenshots/wandb.ai/desktop/136bc4e7-7b95-422e-a02e-c0716af92850_preview.jpg | Dense run page: collapsible sections, config tables, modular grid, dark top bar |
| R15 | ccd45807-fab1-4351-b660-6b02c06fce97 | Screen: Linear, four-column board | https://linear.app/refero-design/team/REF/all | https://images.refero.design/screenshots/linear.app/desktop/5958e161-e2cf-48d2-9216-1e5715e416b0_preview.jpg | Four status columns with compact cards, sidebar, top filter bar |
| R16 | 2bd9706e-ef90-49d8-bd65-013f614ea68a | Screen: Grok, cited analysis | https://grok.com/chat/fcb2cf9d-04ec-49bd-bab8-9396d85aeaab | https://images.refero.design/screenshots/grok.com/desktop/4ec6f727-86ec-4f11-bde4-95e5baa920aa_preview.jpg | Reading column with a "key citations" list and an action icon on each citation |
| R17 | flow 6892 (screens 1b6875c7-428c-4e42-a862-087457cd5cdc, f7c193ff-555f-4d6d-ba01-579ee690600b, 3f1b6b3e-22ea-4a8c-958e-c6149af3993f) | Flow: ChatGPT, Sourced Research Session | https://refero.design/flows/6892 | https://images.refero.design/screenshots/chatgpt.com/desktop/8790424a-e47a-4841-b3be-8ea741c97f5f_thumb.jpg | Progress card with stop, live Activity and Sources pane, closing line "3m, 16 sources, 23 searches", answer with Sources block |
| R18 | 13c1edc1-aecb-4052-aa4b-49f51c7b9556 | Screen: OpenAI, deep research article | https://openai.com/index/introducing-deep-research/ | https://images.refero.design/screenshots/openai.com/desktop/6f3a1aed-ef26-4a93-9401-89dbd08a8007_preview.jpg | Long research read with a left section menu and single reading column |
| R19 | 7341d6cc-3aea-446d-acad-ee345983ceb2 | Screen: Parallel, result with collapsible numbered citations | https://platform.parallel.ai/play/find-all | https://images.refero.design/screenshots/parallel.ai/desktop/e8fde9f7-8b02-4623-831c-293ce4f0322a_preview.jpg | Highlighted confirmed text, reasoning, numbered citations that expand |
| R20 | 4e0e28f9-0d69-45bc-bb99-fb059834d1ae | Screen: Claude, new chat start page | https://claude.ai/new | https://images.refero.design/screenshots/claude.ai/desktop/b5dfbe6f-dc4b-494f-a55a-649fb39a030f_preview.jpg | One large prompt box with options, suggestions below |
| R21 | 2f7b7260-195f-42fd-8f55-06205933bc75 | Screen: Microsoft Copilot start page | https://copilot.microsoft.com/chats/M7ERWSy1CVDaNmKuBeknx | https://images.refero.design/screenshots/microsoft.com/desktop/ead11369-b182-4204-ab4e-d0e351e31774_preview.jpg | Rounded prompt with mode dropdown and shortcut chips |
| R22 | 6861042a-ae47-4dde-963f-ed6f3eea8528 | Screen: Slite, knowledge-base answer | https://referojohndoe.slite.com/app/filters/catchup/docs | https://images.refero.design/screenshots/slite.com/desktop/70a12833-aad0-401a-a6e9-0909672ccb97_preview.jpg | Question bar, answer, source band with "n sources" note |
| R23 | dccf4ae1-4098-4f4d-b61b-ab257f45caf9 | Screen: Hark, dark research workspace | https://hark.com/project/cdcacaa6-15ed-4141-96d6-492b29552bb3 | https://images.refero.design/screenshots/hark.com/desktop/dccf4ae1-4098-4f4d-b61b-ab257f45caf9_preview.jpg | Project rail, stacked conversation, compact composer in dark |

R1 to R6 are style references. R7 to R23 are product screens or the flow. 23 in all, of which 6 styles, 16 screens and 1 flow. Three further styles (Content Architecture bb8d08f3-45eb-4c9c-b4f2-e8918fc3b2d6, Turso 9db9d621-acc9-42b7-bfff-efad81836a25, Sourcegraph 243e5bba-b6bc-483d-9a0b-6413968ba15c) were read at search level and are in the raw file.

## Shared rules for all three directions

These come from the brief, the rulings and the craft references, and apply whichever direction Dan picks.

- **Structure of the Run page, top to bottom**: run header (question, state, stop), counters, live search strip, four chat columns, finished report. The report sits last and is the most carefully set part of the page. The run header copies R17's closing line as counters: searches, pages read, sections, tokens.
- **Streaming text is a live region**: each streaming entry is `aria-live="polite"` with `aria-atomic="false"`, and a finished entry stops being live. A caret marks the live entry. Under `prefers-reduced-motion: reduce` the caret is a static bar and no dot pulses.
- **Redaction is visible**: the saved twin of a live entry replaces it and reads "page text not kept". Style that line as a normal muted line, never an error.
- **Citation numbers are links** with a 24 by 24 px minimum target, `aria-label="Reference 2: Plunge"`, and they jump to the reference row.
- **A removed citation** (`citation-removed`) is a notice inside the Write column and again, once, above the report. It uses text plus an icon, never colour alone.
- **Focus**: 2px outline, 2px offset, always visible, colour chosen per direction and checked at 3:1 or better against the surface it sits on.
- **Narrow form (390 px)**: the four chats become Tabler tabs (`nav-tabs`, 44px high targets, a live dot on the tab that is streaming); the search strip collapses to the current search with a "3 searches, 4 sources" disclosure; the report column is full width.
- **No full stop on headings, labels, buttons or tab names. No em or en dashes.**

---

## Direction 1: Ledger

One sentence: a printed research ledger. Dark bookend navbar, cool paper page, hairline-ruled columns instead of cards, and a serif only where the reader reads, in the report.

### Reference lock

- **Primary: R1 Paradigm.** Preserve: cool paper canvas with white and sunken bands separated by 0.5px rules; vertical rails that frame the working span; flat 4px bordered panels with no shadow; 12px uppercase eyebrows at 0.14em; electric blue used only for links, focus and short underlines; dark navbar bookend.
- **Borrow only from R8 and R9**: the sources panel row (name, title, snippet) becomes the reference row (number, title, URL, reader, score badge, one-line extract). Taken: row anatomy only, not the drawer.
- **Borrow only from R4 Readwise**: the soft yellow annotation mark `#f9ed9e`. Used for exactly one job: the cited sentence and its reference row light up together when either is hovered or focused.
- **Borrow only from R18**: the left section menu beside a long research read, as a sticky outline at 1440 px.
- **Role rules**: blue is link, focus and active-tab underline only, never a fill except the one primary button. Serif is for the report title, section headings and report body, never for navigation, labels or the run page. Yellow is highlight only.
- **Reject**: Paradigm's blue gradient stages and macro hero (no product film to show), cream or earth palettes, italic or colour-swapped headline words, rounded cards, shadows on columns.
- **Why a serif here, as the anti-slop guide asks**: Gannet's product is a long cited report that a person reads for minutes. A serif at 19 px with a 66 character measure reads better over length than UI sans, R1 itself sets its voice in serif, and it is confined to the one place where it earns its keep. It is not on a landing page, so it is not the "calm editorial on autopilot" pattern.

### Tokens

Colour (Tabler variable in brackets):
- Canvas `#f6f7f8` (`--tblr-body-bg`), raised `#ffffff` (`--tblr-bg-surface`), sunken `#f0f0f2` (`--tblr-bg-surface-secondary`)
- Ink `#080b12` (`--tblr-body-color`), muted `#606167` (`--tblr-secondary-color`)
- Rule (decorative) `rgba(8,8,23,.16)`, about `#d0d1d4` (`--tblr-border-color`); control border `#868990`
- Accent `#0a33ff` (`--tblr-primary`, `--tblr-link-color`); highlight `#f9ed9e`
- Navbar `#080b12`, navbar text `#b7b7bb`, white wordmark
- Status text on tint: success `#1a6b3a` on `#e8f5ec`, danger `#a8201a` on `#fdecea`, warning `#7a4a00` on `#fff4d6`, running `#0a33ff` on `#e7ebff`

Type (system faces only, no network fonts):
- UI: `system-ui` stack (Tabler default), Inter where installed. 14/1.5 body, 12/1.67 uppercase eyebrow at 0.14em, 16/1.5 lead, 500 weight for emphasis, never 700
- Display and report: `ui-serif, "Iowan Old Style", "Palatino Linotype", Georgia, serif`, weight 400, report title 40/1.15 at -0.02em, section heading 28/1.2, report body 19/1.65, measure 66ch
- Mono (tool calls, URLs): `ui-monospace` stack 13/1.5
- Numerals: `font-variant-numeric: tabular-nums` on scores, counters, tokens

Spacing: 4, 8, 12, 16, 24, 32, 48, 80. Section padding 48 on the run page, 80 around the report.
Radius: 4px panels, inputs, badges 2px, buttons 0 (R1 rectangular 44px actions; Tabler `--tblr-border-radius: 4px`, `.btn` radius 0 override).
Borders: 0.5px hairlines (1px at 1x display for legibility) between columns; no card boxes.
Elevation: none. Only the open dropdown and modal take Tabler's shadow.

### Run page at 1440 px

- Dark navbar 64px: lockup-white left, links, run token counter right. Page span 1360px with vertical rails.
- Run header: eyebrow "RUN 7F3A, STARTED 02:40" above the question set in the serif at 40px; state chip and a rectangular "Stop run" outline button at the right. Under it a four-cell ruled strip of counters (searches 3 of 3, pages read 3 of 4, sections 1 of 2, tokens), numbers 28px tabular, labels as eyebrows.
- Search strip: three ruled cells in one row, one per search. Each: eyebrow "ROUND 0, SEARCH 1" with a state word at the right, query in 16px 500, reason in 14px muted ("Why: start with the main topic"), then rows of sources: 20px square id marker (S1) in ink on sunken, title, host in mono, reader, then score as number plus word ("78 high"), never colour alone. A not-yet-scored source shows "waiting for a reader".
- Four chat columns: four equal columns separated by rules, 640px tall with independent scroll, sticky header "01 PLAN" with state. Entries are ledger rows: kind as an eyebrow ("INPUT", "TOOL CALL", "REPLY"), body 14px sans; tool calls and results sit in a 13px mono line on the sunken tint. Streaming entry: 2px blue left rule, caret, live region.
- Report band: full-bleed white with rails, 80px padding. Left sticky outline (200px), reading column 680px, nothing on the right. This leaves the band calm.

### Run page at 390 px

Navbar collapses to the wordmark and a menu button. Header stacks. Counters become a 2 by 2 ruled grid. Strip shows the active search with a disclosure for the rest. Tabs row "Plan, Search, Read, Write", each 44px high, the streaming tab carries a blue dot and "live" in its accessible name. Each tab shows its chat at full width, unscrolled (the page scrolls). Report 18px/1.6 serif, outline becomes a "Sections" disclosure.

### Four columns and the search strip

Columns are not cards: they are ruled vertical strips, the way a ledger has columns, so the page reads as one document with four lanes. The strip is the same ledger language turned sideways. Parallel read chats (S1 to S4) are collapsed rows in the Read column with a state word; the live one is expanded.

### How the report reads

Serif title 40px, a one-line summary in sans muted ("4 sources across 2 sections, citation coverage 100%"), copy and download as rectangular buttons. Numbered objectives, then sections at 28px. Citation `[1]` is blue 14px sans superscript with a 24px target. Hover or focus on a citation, or on a reference row, marks the sentence and the row in `#f9ed9e`. References: a ruled list, number, title as link, URL in mono 13px, a score badge ("55 medium") and a one-line extract. Removed-citation notice sits above the title in the warning tint.

### WCAG 2.2 AA, computed

| Pair | Ratio | Needs |
|---|---|---|
| Ink `#080b12` on canvas `#f6f7f8` | 18.35 | 4.5 |
| Ink on white | 19.68 | 4.5 |
| Muted `#606167` on canvas | 5.75 | 4.5 |
| Muted on sunken `#f0f0f2` | 5.42 | 4.5 |
| Accent `#0a33ff` on canvas | 6.68 | 4.5 |
| White on accent (primary button) | 7.17 | 4.5 |
| Control border `#868990` on white | 3.50 | 3 |
| Focus ring `#0a33ff` on canvas | 6.68 | 3 |
| Ink on highlight `#f9ed9e` | 16.53 | 4.5 |
| Success `#1a6b3a` on `#e8f5ec` | 5.83 | 4.5 |
| Danger `#a8201a` on `#fdecea` | 6.36 | 4.5 |
| Warning `#7a4a00` on `#fff4d6` | 6.83 | 4.5 |
| Running `#0a33ff` on `#e7ebff` | 6.05 | 4.5 |
| Decorative rule `#d0d1d4` on canvas | 1.42 | not needed (never the only boundary of a control) |

Paradigm's own hairline fails 3:1, so it is used for layout rules only. Every input, select and checkbox takes the `#868990` border.

### Decision ledger

| Decision | Source | Role preserved | Why |
|---|---|---|---|
| Cool paper canvas with white and sunken bands | R1 colours | Canvas and surfaces only | Light, neutral, not cream, so long reading stays crisp |
| Hairline-ruled columns, no cards | R1 "flat cards, border is sufficient"; anti-slop guide #2 | Structure | Fixes round one's "cards everywhere" |
| Dark navbar with white wordmark | R1 navigation | Navigation only | Gives the page a bookend and shows the wordmark at full contrast |
| Serif confined to the report and the run title | R1 type; brief (the report is the product) | Display and long-form only | Reading comfort over minutes |
| Blue only for links, focus, active underline, one primary button | R1 "blue is scenery, not decoration" | Interaction | One colour with one meaning |
| 12px uppercase eyebrows for kind labels and chapter names | R1 eyebrow recipe | Labels | Lets entry kinds scan without icons |
| Reference row: number, title, URL, reader, score, extract | R8, R9 | Row anatomy | Matches what every research tool shows, plus Gannet's score |
| Yellow mark links a citation to its reference | R4 | Highlight only | A single memorable detail that teaches the numbering |
| Sticky section outline beside the report at 1440 | R18 | Navigation | Long report needs a place marker |
| Counters as a closing summary | R17 | Status | "n sources, n searches" is what a researcher wants first |
| Tabs at 390 px with a live dot | Brief; R15 (columns as status groups) | Mobile | Brief mandates tabs |
| Control borders darker than the rules | WCAG 2.2 AA (1.4.11) | Accessibility | Paradigm's hairline is 1.42:1 |

### Tabler overrides

```css
:root,[data-bs-theme=light]{
  --tblr-body-bg:#f6f7f8; --tblr-bg-surface:#fff; --tblr-bg-surface-secondary:#f0f0f2;
  --tblr-body-color:#080b12; --tblr-secondary-color:#606167;
  --tblr-border-color:rgba(8,8,23,.16);
  --tblr-primary:#0a33ff; --tblr-primary-rgb:10,51,255; --tblr-link-color:#0a33ff;
  --tblr-border-radius:4px; --tblr-border-radius-sm:2px; --tblr-border-radius-lg:4px;
  --tblr-card-box-shadow:none; --tblr-focus-ring-color:#0a33ff;
}
.btn{--tblr-btn-border-radius:0}
.report{font-family:ui-serif,"Iowan Old Style","Palatino Linotype",Georgia,serif;font-size:19px;line-height:1.65;max-width:66ch}
```

---

## Direction 2: Workbench

One sentence: an instrument panel on graph paper. Side navigation, numbered chapters, dense tables, mono markings, one hot accent used for outcomes.

### Reference lock

- **Primary: R2 Firecrawl.** Preserve: one continuous `#f9f9f9` canvas with contiguous ruled cells (shared lines, square corners) rather than separate cards; numbered mono chapter markers "[ 01 / 04 ] PLAN" with an accent index; 500-weight sans, never 700; compact 36px controls with 10px radius; one accent (heat) reserved for outcomes and the primary action; a small status signal at the foot of the page; elevation only on the one usable instrument (the start-research form).
- **Borrow only from R14 and R15**: the density of the run page and the four equal status columns with a sticky header per column. Taken: row height (32px), collapsible sections, sticky headers.
- **Borrow only from R13**: the timestamped log row (time at the left, text, state at the right) for the chat entries.
- **Borrow only from R8**: a sticky right-hand sources panel that follows the reader through the report.
- **Role rules**: heat is for the active chapter index, the primary button and key outcome numbers (sources included, citation coverage); never for body links. Mono is for markings, ids, URLs and tool calls, not prose. Blue `#2a6dfb` is the status dot only.
- **Reject**: ASCII topographies and the orange character-art band (no product reason, and it would reduce legibility), the 60px display headline, orbiting globes, large radii on every cell.
- **Adaptation forced by contrast**: Firecrawl's orange `#fa5d19` is 3.00:1 on its canvas and its annotation grey `#b5b5b5` is 1.95:1, so both fail as text. Orange stays for fills and large marks; text uses a deeper heat `#b93a0a` and annotations use `#6b6b6b`. This keeps the look and passes AA.

### Tokens

Colour:
- Canvas `#f9f9f9` (`--tblr-body-bg`), surface white `#ffffff` for inputs and the start form only, selected `#eaeaea`, control `#efefef`
- Ink `#262626`, support `#616161`, muted `#727272`, annotation (adapted) `#6b6b6b`
- Rule `#ededed` (layout only); control border `#8c8c8c`
- Heat `#fa5d19` (fills, marks), deep heat `#b93a0a` (text, primary button fill, focus ring), status blue `#2a6dfb` (dot only)
- Status text on tint: success `#1f6b2e` on `#eaf6ec`, danger `#a8201a` on `#fdecea`, warning `#7a4a00` on `#fff4d6`

Type: `system-ui` stack at 500 for headings (Inter if installed), 14/20 labels and entries, 16/1.5 report body, page title 28/1.2, run title 32/1.15 at -0.01em; mono `ui-monospace` 12/16 uppercase for chapter markers, 13/1.5 for tool calls and URLs; tabular numerals everywhere numbers sit in columns.
Spacing: 4, 8, 12, 16, 24, 32, 56. Table row 32px, entry row padding 8 12.
Radius: 0 on ruled cells, 6px small tabs, 10px buttons and inputs, 20px only on the start form.
Borders: 1px `#ededed` shared rules; controls 1px `#8c8c8c`.
Elevation: the start form gets Firecrawl's layered white shadow; nothing else has a shadow.

### Run page at 1440 px

- Tabler vertical navbar, 208px, same canvas as the page, wordmark at the top, groups below, a status line with a blue dot at the foot ("server connected").
- Main 1232px, 24px inset. Breadcrumb row, then title 32px 500 with state tag and "Stop run" secondary button at the right.
- Counters: a four-cell contiguous strip, mono 12px labels, 28px numbers; deep heat only on the number that is the outcome ("sources included").
- Search strip: a single dense table, 32px rows, sticky header. Columns: round, search (query), why, source id, title, host, reader, score, state. Searches group their sources under a spanning row. This is the clearest way to compare scores and readers across sources.
- Chat columns: four contiguous ruled cells with no gaps. Header "[ 02 / 04 ]  SEARCH" with the index in deep heat and the state at the right. Entries are timestamp rows (R13): time in mono at the left, kind tag, text. Tool calls in a mono code panel `#f9f9f9` with a 1px rule; the saved result under it. Each column 560px tall, scrolls on its own.
- Report: story column 768px on the left, sticky sources rail 360px on the right showing every reference with number, title, host and score, with the current section's references marked. Footnote ids in mono.

### Run page at 390 px

The vertical navbar becomes Tabler's offcanvas, opened by a 44px menu button. The counters become a 2 by 2 grid. The search table becomes a list: one row per source with the id, title and score, host under the title, grouped under the query; the full table remains a "Table view" toggle that scrolls sideways inside a labelled region. Sticky tabs "01 Plan, 02 Search, 03 Read, 04 Write". The report is one column; the sources rail becomes a "References" section after the text and each citation jumps to it.

### Four columns and the search strip

Chapters, not boxes: Plan to Write are numbered 01 to 04, which matches the order the work happens, so the page reads left to right as progress. The strip is a data table because scoring and reader comparison is a table task (R14). A source row turns from "waiting for a reader" to "read, builtin, 280 chars" to a score in place, with no layout shift.

### How the report reads

Sans 16px/1.6 at 768px, title 32px 500, objectives as a numbered list. Citations are mono `[1]` in deep heat with a 24px target. The right rail highlights the matching reference when a citation is focused. Reference rows: number, title link, URL in mono, score badge, extract. A closing line in R17's form: "Finished in 3 min 12 s, 4 sources, 2 sections, citation coverage 100%".

### WCAG 2.2 AA, computed

| Pair | Ratio | Needs |
|---|---|---|
| Ink `#262626` on canvas `#f9f9f9` | 14.37 | 4.5 |
| Support `#616161` on canvas | 5.88 | 4.5 |
| Muted `#727272` on canvas | 4.57 | 4.5 |
| Annotation `#6b6b6b` on canvas | 5.06 | 4.5 |
| Deep heat `#b93a0a` text on canvas | 5.43 | 4.5 |
| White on deep heat (primary button) | 5.72 | 4.5 |
| Control border `#8c8c8c` on white | 3.36 | 3 |
| Focus ring deep heat on canvas | 5.43 | 3 |
| Ink on selected `#eaeaea` | 12.58 | 4.5 |
| Success `#1f6b2e` on `#eaf6ec` | 5.90 | 4.5 |
| Danger `#a8201a` on `#fdecea` | 6.36 | 4.5 |
| Warning `#7a4a00` on `#fff4d6` | 6.83 | 4.5 |
| Firecrawl heat `#fa5d19` on canvas | 3.00 | fails for text, so fills and large marks only |
| Firecrawl annotation `#b5b5b5` on canvas | 1.95 | fails, replaced by `#6b6b6b` |
| Status blue `#2a6dfb` on canvas | 4.26 | fails for text, so the 6px dot only |

### Decision ledger

| Decision | Source | Role preserved | Why |
|---|---|---|---|
| One continuous `#f9f9f9` canvas, ruled cells | R2 surfaces | Structure | Removes the card boxes that round one overused |
| Numbered mono chapter markers for the four columns | R2 chapter marker | Labels | Order of work is meaningful, so numbering is honest |
| Vertical navbar on the page canvas | R2 header; brief (B side navigation) | Navigation | Gives the run page its full 1232px |
| Search strip as a dense table | R14, R15 | Density | Scores and readers are compared, so a table beats cards |
| 32px rows, sticky headers, per-column scroll | R14, R15 | Density | Long sessions, brief asks "more on screen at once" |
| Timestamp rows in chats | R13 | Log row | Reads as a run log, easy to scan |
| Heat only for outcomes and the primary action | R2 "orange reserved for outcomes" | Accent | One accent with one job |
| Deep heat for text, annotations darkened | WCAG 2.2 AA | Accessibility | Both originals fail AA |
| Sticky sources rail beside the report | R8, R9 | Panel | Reader keeps provenance in view |
| 500-weight type, no 700 | R2 "do not turn 500 into 700" | Type | Keeps it a quiet instrument |
| Status dot at the foot of the navbar | R2 system status | Status | Free, and matches "Keys stay on the server" tone |
| Shadow only on the start form | R2 "reserve elevation for the instrument" | Elevation | The one control the user uses |

### Tabler overrides

```css
:root,[data-bs-theme=light]{
  --tblr-body-bg:#f9f9f9; --tblr-bg-surface:#f9f9f9; --tblr-bg-surface-secondary:#eaeaea;
  --tblr-body-color:#262626; --tblr-secondary-color:#616161;
  --tblr-border-color:#ededed;
  --tblr-primary:#b93a0a; --tblr-primary-rgb:185,58,10; --tblr-link-color:#b93a0a;
  --tblr-border-radius:0; --tblr-border-radius-sm:6px; --tblr-border-radius-lg:10px;
  --tblr-card-box-shadow:none; --tblr-focus-ring-color:#b93a0a;
  --tblr-font-weight-bold:500; --tblr-font-monospace:ui-monospace,"Geist Mono",SFMono-Regular,Menlo,monospace;
}
.form-control,.form-select{border-color:#8c8c8c;background:#fff;border-radius:10px}
.start-form{border-radius:20px;box-shadow:0 0 0 1px rgba(0,0,0,.05),0 16px 24px -12px rgba(0,0,0,.03),0 32px 32px -20px rgba(0,0,0,.03)}
```

---

## Direction 3: Console

One sentence: a dark developer console. Left rail, recessed panels with 1px edges, monospace for what the machine says, and the report with a right-hand annotation gutter that shows each source beside the claim it supports.

### Reference lock

- **Primary: R3 Reflag.** Preserve: near-black `#09090b` canvas with `#0e0e11` recessed panels and 1px `#22232a` edges, 8px radius, no shadows; a persistent 176px left rail; the 224px right annotation gutter with a short connecting rule; white 35px pill as the only primary action; monospace for annotations; green only as a 6px status dot.
- **Borrow only from R12 Gladia**: live stream presentation with a filter bar (kind filters: input, tool call, result, reply) and a stop pill. Taken: the filter checklist as toggle chips above each column.
- **Borrow only from R11 Factory**: collapsible reasoning and tool panels, so long instructions and tool results fold to one line.
- **Borrow only from R9 Delphi**: the dark citations drawer behaviour, used at 390 px for the gutter notes.
- **Role rules**: green is the status dot only (running, connected), never a fill. Links are white with an underline. Amber and red appear only inside notices and failures, as text and 1px edges on a panel.
- **Reject**: Neon's mint-green wash (R5, too tinted for long reading), glow, gradients, glass blur, coloured glow rims, the 80px display type, serif quotations.
- **Why dark is acceptable here**: the first brief asked for a dark research console, and the anti-slop guide allows dark when the brief asks for it. The Gannet run is a live, watch-it-happen session, which suits it.

### Tokens

Colour (Tabler dark theme, `data-bs-theme="dark"`):
- Canvas `#09090b`, panel `#0e0e11`, media backing `#101114`, rule `#22232a` (layout only), control border `#6b6f85`
- Text white `#ffffff` (headings, links), body silver `#d8d9df`, muted `#8f92a3`, subtle `#787c91`; `#65687b` is not used for text
- Status green `#48bb78` (dot, and "live" word beside it), amber `#e0a43a` (notices), red `#f08a8a` (errors)
- Primary button: fill `#ffffff`, text `#09090b`, hover `#e9e9ed`

Type: `system-ui` 14/1.5 body, 17/1.5 navigation, 600 weight headings with -0.01em, run title 32/1.15, report 18/1.6 in silver on canvas (measure 66ch); mono `ui-monospace` 13/1.5 for entries, tool calls, URLs, ids, 14/1.4 for gutter annotations at -0.014em.
Spacing: 8-based, 8, 16, 24, 32, 48, 64. Entry padding 8 12, panel padding 16.
Radius: 8px panels and inputs, 48px pill buttons (35px high), 4px small badges, 50% dots.
Borders: 1px `#22232a`; inputs and checkboxes 1px `#6b6f85`.
Elevation: none; open menus take a 1px edge, no blur.

### Run page at 1440 px

- Rail 176px: wordmark (lockup-white) at the top, grouped links (New research, Runs, Reports, Settings), footer line with the green dot and "keys stay on the server" in mono. Main 1264px with 32px insets.
- Header: title 32px 600; state as a green dot and "writing, section 2 of 2" in mono; "Stop run" as an outlined 35px pill. Counters as one mono line: `3 searches / 3 pages read 3/4 / sections 1/2 / tokens 80 in, 40 out`.
- Search strip: one recessed panel that reads like stdout. Each search is a line `R0.1  gannet diving` with the reason beneath in muted, then its sources indented with a tree guide: `S1  Diving   a.example/dive   builtin 280 ch   78 high`. The newest line carries a caret. Because it is one panel with lines, the strip looks nothing like the four chat columns below it.
- Chat columns: four recessed panels (8px, 1px edge), gap 16px, each about 288px wide, 600px tall with own scroll, sticky header with state. Above each: toggle chips for entry kinds (R12). Entries are mono 13px: a kind label, then text. Instructions, tool results and the redacted twin fold to one line (R11) and open on demand. The live entry has a green dot and a caret; the others are still.
- Report: reading column 680px at the left of the main area, annotation gutter 224px to its right (R3), the remaining width is empty on purpose.

### Run page at 390 px

Rail collapses to a 44px top bar with a menu button. Counters wrap to two mono lines. The strip shows the live search and a "2 more searches" disclosure. Tabs "Plan, Search, Read, Write" 44px high with a green dot on the live one. The report is full width at 17px/1.6; each paragraph's gutter note moves directly below it as a collapsed `<details>` "Sources for this paragraph" (R3's own responsive rule), styled as a Delphi-style drawer row.

### Four columns and the search strip

The strip is a log, the columns are conversations. That separation is the idea: what the system did (searches, reads, scores) versus what each agent said. Mono carries the machine voice in both; prose in the report is the only proportional text at length. Folding long input and result entries keeps four narrow columns readable.

### How the report reads

Title 32px 600 white, then silver body at 18px/1.6. Each citation is a white `[1]` with underline, 24px target. In the gutter, beside the paragraph that cites it, a 168px annotation: `[1] Diving`, host in mono, `78 high`, `HTTPS, known publisher`, joined to the claim by a short 1px rule (R3). References below the text as a mono table: number, title link, URL, reader, score. Hover or focus on a citation draws a 2px white left rule on its gutter note and reference row; no colour change, so no contrast risk.

### WCAG 2.2 AA, computed

| Pair | Ratio | Needs |
|---|---|---|
| White on canvas `#09090b` | 19.90 | 4.5 |
| Silver `#d8d9df` on canvas | 14.13 | 4.5 |
| Silver on panel `#0e0e11` (code, entries) | 13.68 | 4.5 |
| Muted `#8f92a3` on canvas | 6.45 | 4.5 |
| Muted on panel | 6.25 | 4.5 |
| Subtle `#787c91` on canvas | 4.82 | 4.5 |
| Green `#48bb78` on panel | 7.94 | 4.5 (and 3 for the dot) |
| Amber `#e0a43a` on panel | 8.76 | 4.5 |
| Red `#f08a8a` on panel | 7.99 | 4.5 |
| Control border `#6b6f85` on panel | 3.89 | 3 |
| Control border `#6b6f85` on canvas | 4.01 | 3 |
| Canvas on white pill | 19.90 | 4.5 |
| Focus ring white on canvas | 19.90 | 3 |
| Rule `#22232a` on canvas | 1.27 | not needed (layout only) |
| Reflag utility `#65687b` on canvas | 3.62 | fails for text, not used |

### Decision ledger

| Decision | Source | Role preserved | Why |
|---|---|---|---|
| Near-black canvas with recessed panels and 1px edges, no shadow | R3 surfaces | Surfaces | Flat, legible, and nothing glows |
| 176px left rail | R3 layout | Navigation | Frees full height for four tall columns |
| Right annotation gutter at 1440 in the report | R3 gutter annotation | Marginalia | Shows score and rules beside the claim they support |
| Gutter note moves under the paragraph at 390 | R3 responsive transfer; R9 | Mobile | Same content, no horizontal squeeze |
| Mono for entries, tool calls, ids and URLs | R3 mono-as-voice | Machine voice | Separates what the system says from prose |
| Green only as a 6px status dot | R3 status rule | Status | Live state at a glance, no coloured fills |
| White pill as the only primary action | R3 button | Action | One clear next step on every page |
| Kind filter chips above each column | R12 | Filter | Four narrow columns need a way to cut noise |
| Fold instructions, results and redacted twins | R11 | Disclosure | Keeps columns scannable |
| Search strip as an indented stdout block | R12 stream, R3 mono | Strip | Looks different from the chat panels below |
| Control borders `#6b6f85`, rules stay `#22232a` | WCAG 2.2 AA | Accessibility | Reflag's edge is 1.27:1 |
| Counters on one mono line | R17 closing line | Status | Compact, matches the console voice |

### Tabler overrides

```css
[data-bs-theme=dark]{
  --tblr-body-bg:#09090b; --tblr-bg-surface:#0e0e11; --tblr-bg-surface-secondary:#101114;
  --tblr-body-color:#d8d9df; --tblr-secondary-color:#8f92a3; --tblr-heading-color:#fff;
  --tblr-border-color:#22232a;
  --tblr-primary:#fff; --tblr-primary-rgb:255,255,255; --tblr-primary-fg:#09090b; --tblr-link-color:#fff;
  --tblr-border-radius:8px; --tblr-border-radius-pill:48px; --tblr-card-box-shadow:none;
  --tblr-focus-ring-color:#fff; --tblr-success:#48bb78; --tblr-warning:#e0a43a; --tblr-danger:#f08a8a;
}
.form-control,.form-select,.form-check-input{border-color:#6b6f85}
.btn{border-radius:48px;height:35px}
.entry{font-family:ui-monospace,"Geist Mono",SFMono-Regular,Menlo,monospace;font-size:13px}
```

---

## Which to pick

Recommendation: **Ledger** if Dan values the report most, as the report is the product and Ledger is the only direction that sets it for sustained reading. **Console** if the live watching matters most. **Workbench** is the safest for very long sessions with many sources, because its table and sticky sources rail hold up best at 20 or more sources. I would build Ledger first and give it Console as its dark theme (`data-bs-theme="dark"`), since both use the same four-lane structure.

## Concerns

- Refero has no reference for four parallel chat columns; that layout is Gannet's own and rests on adjacent evidence (R7, R15, R17).
- No network fonts, so the Atacama, Neue Montreal, suisse, Geist and Overused Grotesk of the references are replaced by system faces. The look depends on the weights, tracking and rules, which carry over, but the builders must not expect a Paradigm serif; they get `ui-serif`.
- Three reference colours failed AA as text (R2 orange and annotation grey, R3 utility slate) and one hairline fails as a control boundary (R1); each is adapted above and the original is kept only for fills and layout rules.
- The mockups must show the 390 px tab form for each direction; the ledger of each direction says what changes.
