# Gannet UI design

The look of Gannet's web UI, and the rules every later UI task follows. The
reference mockup is
[`docs/design/mockups/c-research-console.html`](design/mockups/c-research-console.html).
When this file and a task disagree, this file wins until Dan changes it.

## The decision

On 1st December 2026 Dan chose **Console in midnight navy**: a dark research
console on Tabler's dark theme, with a left rail, recessed panels, monospace
for what the machine says, and a report with a right-hand gutter that shows
each source beside the claim it supports.

It was chosen over two other directions:

- **Ledger**: light, top navigation, set like a paper (Paradigm). The
  research recommended it, because the report is the product.
- **Workbench**: light, side navigation, dense tables (Firecrawl). The safest
  for very long sessions with 20 or more sources.

A first round of mockups, made from bundled craft notes only, was judged not
good enough: stock Tabler with a different background. It was redone with live
Refero research. The research, the three directions and the raw results are in
[`docs/design/refero-research.md`](design/refero-research.md) and
[`docs/design/research/refero-raw-results.md`](design/research/refero-raw-results.md).
The other two mockups stay in `docs/design/mockups/` as the record of what was
not chosen.

**Reference lock.** The primary reference is Reflag (R3): near-black canvas
with recessed panels and 1px edges, no shadows, a persistent left rail, a
right annotation gutter, a white pill as the only primary action, monospace
for annotations, and green only as a status dot. The navy palette is a hand
retune of Reflag's neutral black; the structure is unchanged. Narrow
borrowings:

- Gladia (R12): kind filter chips and the stop pill.
- Factory (R11): long instructions and tool results fold to one line.
- Delphi (R9): the drawer row used for gutter notes on a narrow screen.
- ChatGPT's sourced research flow (R17): the closing counters line.
- Hark (R23): the compact dark composer.

Rejected: Neon's green wash, glow, gradients, blur, coloured rims, display
type at 80px, and serif quotations.

Refero has no reference for four parallel chat columns. That layout is
Gannet's own. It rests on the three-column research views (R7, R17) and the
four-column board (R15).

## Tabler, and the brand

The UI is built on Tabler, `@tabler/core` 1.7.0 and
`@tabler/icons-webfont` 3.49.0. Dan chose Tabler on 21st October 2026.

**Tabler's look is not the DBHQ brand, and it is not meant to be.** Dan chose
a stock component set so the UI is built from parts nobody has to maintain.
The DBHQ blue, turquoise, parchment and Geist-on-white of the DBHQ sites do
not appear in the UI. Do not "fix" the UI back to the brand. The only brand
element is the wordmark, `assets/lockup-white.svg`, in the rail and the top
bar, and `assets/logo.svg` as the favicon.

- **Theme**: dark. `<html data-bs-theme="dark">`.
- **Layout**: a vertical rail, 176px wide, fixed full height, with the main
  area to its right (1264px at 1440px wide, 32px side padding). Below 1100px
  the rail becomes a 44px top bar with a menu button.
- **Components used**: buttons, form controls (`form-control`, `form-select`,
  `form-check-input`), nav tabs (narrow screen only), collapse (the menu),
  tables (references), icons (`ti ti-*`). Cards are not used. Panels are plain
  elements with the tokens below, because a Tabler card adds a shadow and a
  header that this design does not want.
- **Scripts**: `tabler.min.js` for tabs and collapse. Chips, folds and the
  gutter are plain HTML and a few lines of script.

### Tabler variable overrides

These go in the app's stylesheet, after Tabler's:

```css
[data-bs-theme=dark] {
  --tblr-body-bg: #0b1424;
  --tblr-bg-surface: #111d33;
  --tblr-bg-surface-secondary: #0a1220;
  --tblr-body-color: #d6e0f0;
  --tblr-secondary-color: #92a5c6;
  --tblr-heading-color: #fff;
  --tblr-border-color: #22344f;
  --tblr-primary: #fff;
  --tblr-primary-rgb: 255, 255, 255;
  --tblr-primary-fg: #0b1424;
  --tblr-link-color: #fff;
  --tblr-border-radius: 8px;
  --tblr-border-radius-pill: 48px;
  --tblr-card-box-shadow: none;
  --tblr-focus-ring-color: #fff;
  --tblr-success: #48bb78;
  --tblr-warning: #e0a43a;
  --tblr-danger: #f08a8a;
  --tblr-font-sans-serif: "Geist", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif;
  --tblr-font-monospace: "Geist Mono", ui-monospace, SFMono-Regular, Menlo, monospace;
}
.form-control, .form-select, .form-check-input { border-color: #7388ab; }
.btn { border-radius: 48px; height: 35px; box-shadow: none; }
```

## Tokens

Define these as custom properties on `[data-bs-theme=dark]`. Name them as
shown.

### Colour

| Token | Value | Role |
|---|---|---|
| `--c-canvas` | `#0b1424` | Page and rail background |
| `--c-panel` | `#111d33` | Recessed panels: search strip, chat columns, composer, gutter drawers |
| `--c-media` | `#0a1220` | Wells inside a panel (plan summary, gap check) |
| `--c-rule` | `#22344f` | 1px layout edges and dividers. Never a control edge |
| `--c-ctl` | `#7388ab` | Control borders: inputs, selects, checkboxes, outline buttons, chips |
| `--c-white` | `#ffffff` | Headings, links, citations, the primary pill |
| `--c-silver` | `#d6e0f0` | Body text, report text |
| `--c-muted` | `#92a5c6` | Secondary text, kind labels, URLs. Measured at 6.2:1 or better on every background it sits on (canvas, panel, media, hover), above the 4.5:1 minimum |
| `--c-subtle` | `#7d90b2` | Rail group labels, screen tags |
| `--c-green` | `#48bb78` | The 6px status dot and the word "live" or "running" beside it. Never a fill, and never the word "Copied" (that is silver, with a check icon) |
| `--c-amber` | `#e0a43a` | Notices only: text and a 1px edge |
| `--c-red` | `#f08a8a` | Errors and failures only: text and a 1px edge |
| `--c-tree` | `#5f759c` | Tree guides in the search strip. Decoration only |

Hover surfaces: `#16243c` for rows and ghost buttons, `#1a2a45` for a
citation. Hairlines inside a panel: `#19273f`. Scrollbar thumb: `#2c3f5e`. The
primary pill is white (`#fff`) with `#0b1424` text, hover `#e6ecf7`. Links are
white with a 3px-offset underline in `#92a5c6`, which turns white on hover.

### Type

Geist (UI) and Geist Mono (machine text), weights 400, 500 and 600, both under
the SIL Open Font Licence 1.1. Fallbacks are the stacks above.

| Use | Face | Size / line height | Weight |
|---|---|---|---|
| Body | Geist | 14 / 1.5 | 400 |
| Rail and menu links | Geist | 14 to 15 / 1.5 | 400 |
| Page title (run) | Geist | 32 / 1.15, tracking -0.01em | 600 |
| Start page title | Geist | 40 / 1.1, tracking -0.02em | 600 |
| Section heading (report) | Geist | 22 / 1.25 | 600 |
| Report body | Geist | 18 / 1.6, measure 680px (about 66ch) | 400 |
| Chat entry, tool call, URL, id | Geist Mono | 13 / 1.5 | 400 |
| Kind label, eyebrow, counters | Geist Mono | 11.5 to 13 / 1.5, uppercase for labels | 400 or 500 |
| Gutter note | Geist Mono | 14 / 1.4, tracking -0.014em | 400 |

At 390px the title is 28px, the start title 30px and the report body 17px.

### Spacing, radius, borders, elevation

- Scale: 8, 16, 24, 32, 48, 64. Chat entry padding 8px 12px. Panel padding
  16px. Gap between chat columns 16px. Main side padding 32px (16px at 390px).
- Scale tokens: `--space-xs` 4px, `--space-1` 8px, `--space-1-5` 12px,
  `--space-2` 16px, `--space-3` 24px, `--space-4` 32px, `--space-5` 48px,
  `--space-6` 64px.
  - `--space-xs` (4px): gaps inside a row of tags, and the top and bottom
    padding of a source row.
  - `--space-1-5` (12px): chat entry side padding, panel header padding, and
    the gap between a button and its note.
- Off-scale values: 1, 2, 3, 5, 6, 7, 9, 10, 14, 18, 20, 28, 40, 44, 52 and
  66px exist as `--space-<n>px` tokens, one per literal the first build used,
  so no spacing value in `app.css` is a bare number. Move one onto the scale
  when you touch the rule that uses it.
- Font sizes are `--text-*` tokens (`--text-label` 12px, `--text-note` 13px,
  `--text-body` 14px, `--text-row` 15px, `--text-title` 32px, and the larger
  and smaller steps named in `app.css`). `StylesheetTests` fails on a literal
  px font size or spacing value outside `:root`. 1px borders, outline widths
  and media-query breakpoints are not spacing and stay literal.
- Radius: 8px panels, inputs and notices. 48px pills and chips (buttons are
  35px high, 44px at 390px). 4px small tags and checkboxes. 50% for dots.
- Borders: 1px `--c-rule` for layout, 1px `--c-ctl` for controls.
- Elevation: none. No shadows and no blur. An open menu takes a 1px edge.

## Fonts reach the app as static files

The mockup loads Geist from `docs/design/mockups/vendor/fonts/geist/`, made by
`docs/design/mockups/fetch-fonts-c.sh` from the `@fontsource/geist-sans` and
`@fontsource/geist-mono` packages. In the app, copy the same six `latin`
`woff2` files (400, 500 and 600 of each) and the two licence files into the
web project's static files, under `src/Gannet.Web/wwwroot/lib/fonts/<family>/`
(`scripts/vendor-tabler.sh` does this),
and load them with `@font-face` and `font-display: swap`. Never a CDN and
never a Google Fonts URL. The Tabler CSS, its icon font and its script are
served from `wwwroot` in the same way. The licence files ship with the fonts.

## Components

Each lists its states. A state that is not listed does not exist.

**Rail.** Wordmark, grouped links with an icon, and a footer with the
signed-in name, the green dot and "keys stay on the server". Link states:
rest, hover (`#16243c` fill), current page (`#19273f` fill,
`aria-current="page"`), focus.

**Buttons.** Primary: white pill, 35px. Outline: transparent, 1px `--c-ctl`,
hover fill `#16243c`. There is one primary action per page. "Stop run" is an
outline pill. States: rest, hover, focus, disabled (muted text, no hover).

**Form controls.** Textarea (the question, 18px, inside the composer panel),
select, checkbox. 1px `--c-ctl` border, 8px radius, 35px high (44px at
390px). Pickers on the start page are: search service, model, search mode and
follow-up rounds. A checked box is white with a dark tick. Focus is the global
ring.

**Run header.** Title, state line (green dot and word, then text, as a
`role="status"`), Stop run, and the counters line in mono:

```
searches 3  pages read 3/4  sections 1/2  tokens 80 in, 40 out  elapsed 1m 48s
```

**Search strip.** One recessed panel that reads like standard output. A header
line, then one block per search. A search row is `R0.1  gannet diving` with
its reason beneath in muted text. Its **source rows** follow, joined by tree
guides: tree, id (`S1`), title, host and path, reader and characters, score
and level, rules. A source row is one of: waiting for a reader, reading, read
(reader and characters), scored (`78 high`), not scored. The newest search
carries a caret. At 390px the earlier searches fold into one "2 earlier
searches, 3 sources" disclosure and each source row stacks.

**Chat column (Plan, Search, Read, Write).** A recessed panel, 8px radius,
about 288px wide and 640px tall at 1440px, with its own scroll. The scroll
area is focusable and labelled. A sticky header holds the stage icon, name and
state (`done`, `running`, `1 running`, `section 2 of 2`), then the kind chips.
Inside, each conversation has a sticky title row (name, id or state).

**Chat entry.** A kind label in a 46px column, then the text, in mono 13px.
Kinds and states:

- `input`, `reply`: silver text. A `reply` that is JSON stays as one wrapped
  line.
- `tool-call`: white text, for example
  `search("gannet diving", "start with the main topic")`.
- `tool-result`: silver text. The saved twin reads as muted and carries the
  tag "page text not kept". That line is a normal muted line, never an error.
- `instructions`: folded to one line with a chevron, opens on demand.
- `note`: muted text (for example "Starts when the search finishes").
- **live**: the entry that is streaming. A green dot beside its label and a
  caret after its text. The entry itself is not a live region (see
  Accessibility). When it finishes, its saved twin replaces it and it stops
  being live.
- **folded**: long input and results fold to one line (Factory, R11).

**Kind chips.** Toggle buttons with `aria-pressed`. On: 1px `--c-ctl` edge and
a 5px dot. Off: dashed edge, muted text, struck through. Hiding a kind hides
its entries in that column only. 24px high at 1440px, 32px at 390px (the one
control under 35px; see Accessibility, Targets).

**Plan summary and gap check.** A well (`--c-media`) in the Plan column. Plan:
topic, objectives (numbered), searches, outline. Gap check: a row with the
state "Searching again", the gap, and the follow-up query in mono.

**Findings.** A reply in a Read chat: `{"findings":["..."]}`. Shown as the
reply text. One chat per source, titled `S1 Diving`, with the state `done`,
`reading` (green dot) or `queued`.

**Section.** A Write chat per report section, titled `1 Diving`, with the
state `written, 412 chars`, `writing` (green dot, live reply, caret) or
`dropped` (the writer gave the section up: the word only, no tick, no count,
and none of the streamed text).

**Notice.** A removed citation. An amber icon, a bold amber label and silver
text, in a 1px amber edge with an 8px radius and a 4% amber tint. Text and an
icon always, never colour alone. It appears in the Write column and once more
above the report. An **error** uses the same shape with `--c-red`.

**Report.** Metadata line (finished, sources, sections, citation coverage,
tokens) with Copy markdown and Download as outline pills. Then the title at
32px, the introduction, the objectives, and one `h2` per section. The text
column is 680px and the gutter 224px, 40px apart. The remaining width is left
empty on purpose.

**Citation.** A white `[1]` in mono with an underline and a 24 by 24px minimum
target, `aria-label="Reference 1: Diving"`, linking to its reference row. A
citation reads as a number only because `CitationNumberer` made it one; the
mockup never shows a raw `[S1]` in the report. On hover or focus, a 2px white
left rule appears on its gutter note and reference row. The colour does not
change.

**Gutter note.** Beside the paragraph that cites it, one compact entry per
cited source: `[1]`, a short title and the score with a shield icon, joined to
the paragraph by a 1px `--c-tree` rule 32px long. The title is cut with an
ellipsis and its full text is the link's accessible name (`Reference 1:
Diving`). The URL and the rules are not repeated here; the entry links to its
`#ref-n` row. A paragraph that cites more than four sources shows the first
four and a "+N more" disclosure (a `details`, so it opens in place by keyboard
with no script). At 390px each paragraph's notes move below it as a collapsed
"Sources for this paragraph" row with a count (a Delphi-style drawer row, 44px
high), with the same compact entries.

**Reference.** A table row: number, title as a link with the URL under it in
mono, reader, score. The reader is "search result only" for a cited source
whose page was never read, which only runs saved by 1.0.0 have: since then
only pages read are cited. At 390px a row stacks with the number at its left.

**Recent runs.** On the start page, a list with the question, a state
(`running` with a green dot, `finished`, `stopped` with an icon) and a muted
line with time and count. Stopped uses text and an icon, never colour alone.

**Tabs (390px only).** Plan, Search, Read, Write as Tabler `nav-tabs`, 44px
high, the active tab with a 2px white underline, and a green dot on every tab
that is streaming. Above 1100px the tab strip is hidden and all four columns
show.

**Top bar and menu (390px).** 44px, wordmark at the left, a 44px menu button
at the right that opens a collapse panel of the four links.

## Accessibility

The target is WCAG 2.2 AA. Contrast was computed from the relative luminance
of the hex values above.

| Pair | Ratio | Needs |
|---|---|---|
| White on canvas / on panel | 18.42 / 16.84 | 4.5 |
| Body `#d6e0f0` on canvas / on panel | 13.84 / 12.65 | 4.5 |
| Muted `#92a5c6` on canvas / panel / well | 7.39 / 6.75 / 7.52 | 4.5 |
| Subtle `#7d90b2` on canvas | 5.71 | 4.5 |
| Green `#48bb78` on panel | 6.94 | 4.5, and 3 for the dot |
| Amber `#e0a43a` on panel | 7.65 | 4.5 |
| Red `#f08a8a` on panel | 6.98 | 4.5 |
| Control border `#7388ab` on panel / canvas / well | 4.68 / 5.12 / 5.21 | 3 |
| Canvas on the white pill | 18.42 | 4.5 |
| Focus ring white on canvas | 18.42 | 3 |
| Tree guide `#5f759c` on panel | 3.62 | none, decoration |
| Rule `#22344f` on canvas | 1.47 | none, layout only |

The rule and edge colour is for layout only. Any line that marks the boundary
of a control uses `--c-ctl`.

- **Focus is always visible.** `:focus-visible` draws a 2px white outline with
  a 2px offset. Never remove it without a replacement.
- **Streaming text is announced from one hidden announcer.** While a run is
  active, one visually hidden container (the `.sr` class, never
  `display: none` or `visibility: hidden`) holds four regions, `live-plan`,
  `live-search`, `live-read` and `live-write`, each `aria-live="polite"` and
  `aria-atomic="false"`. It sits outside the lanes, which become tabs and are
  hidden on a narrow screen. The four regions are there from the first render
  of an active run and are never replaced. Each holds its lane's latest live
  text; the saved copy of an entry does not clear it. A finished or replayed
  run has no live region at all. The run state line is a `role="status"`.
- **Reduced motion.** Under `prefers-reduced-motion: reduce` the caret is a
  static bar, the live dots do not blink, and chevrons and scrolling do not
  animate.
- **Targets.** Controls are at least 35px high (44px at 390px). Citations are
  at least 24 by 24px. **Exception: the kind chips are 24px high**
  (`--chip-height`) on desktop, which meets the WCAG 2.2 AA target size
  (2.5.8, 24 by 24px). The narrow layout raises them to 32px
  (`--chip-height-narrow`). `StylesheetTests` fails if the token and this line
  stop agreeing.
- **Scroll regions** are focusable and labelled, so a keyboard user can scroll
  a column.
- **Colour is never the only signal.** States have words, and notices have an
  icon.
- **The narrow form (390px)** turns the four columns into tabs with a state
  dot, collapses the search strip, and moves the gutter under each paragraph.
  Nothing scrolls sideways.

## Copy

British English. No em or en dashes. No full stop on a heading, label, button,
tab or chip. Body text keeps its full stops. "Gannet" in prose, `gannet` in
the wordmark. Dates read "1st December 2026".
