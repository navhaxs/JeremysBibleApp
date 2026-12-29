# Reading typography

## Intent

Make the reader look and read like a well set book, taking inspiration from another Bible app: a serif face, quiet
verse numbers, a large light chapter number, clear book and section headings, and calm spacing. The user wants to
choose the font.

The user also plans to improve scripture virtualizing and scrolling later, because long books scroll badly today.
This work must help that, not get in its way.

**The visual source of truth is the prototype** `docs/prototypes/reading-typography.html`, preset "Inspired", which
the user approved. It is HTML, so line breaks and pixel metrics will not match Avalonia exactly. Serve it over
`http://localhost` (web fonts do not load from a `file:` preview).

## Goals

- The approved look (below) on all platforms.
- A font choice of four: Source Serif 4 (default), Literata, EB Garamond, Inter.
- One lightweight control per scripture paragraph, with line breaking and measuring in plain code that works
  without any control, so later virtualizing can get exact heights cheaply.
- Loading and appending a chapter is no slower than today (expected several times faster, see Measurements).

## Non-goals

- Virtualizing or changes to chapter windowing and scrolling. That is a separate project after this one.
- User settings for text size, line height, margins or heading style.
- Faded-out text for other chapters.
- Scrolling from one book into the next.
- New translations.

## Anti-goals

- Ink in an existing journal moving or changing. Journals of layout version 1 to 4 must render exactly as today.
- Slower scrolling or chapter loads.
- Losing something that works today: long-press text selection, tapping footnotes on touch screens, tapping cross
  references, screen reader access to the text.

## Constraints

- `JournalLayout.CurrentVersion` becomes 5. `ParagraphTemplateLegacy`, `ParagraphTemplateV3`, the version 4 front
  matter template and the paragraph lists of versions 1 to 4 are frozen. No coordinate migration.
- A journal renders in the font it records. New journals record the chosen font and the version 5 metrics (both
  places that create a journal hard-code `"Inter", 16, 24` today). The user's font choice applies when no journal
  is active.
- Fonts are bundled with the app (all are open licensed), never fetched at run time. Downloading the font files
  needs the user's go-ahead at implementation time.
- Reading themes, including Sepia and Black background overrides, must keep working.
- No code, comment, test or document names a specific licensed translation or its publisher. Test text is invented.
- Follow AGENTS.md: update the layout version notes there.

## Approaches

| Approach | Trade-off |
|---|---|
| **Own text control (chosen)** | Formats line by line, so it gives the whole look and exact heights without controls. Most code; long press, hit testing and accessibility need wiring. |
| Standard Avalonia text blocks, restyled | Much less code, selection unchanged. No text wrapping around the drop cap, no indent on wrapped poetry lines, and heights still need built controls. |
| Mix of the two | Full look, but two drawing paths to keep matching, and poetry (where lines wrap often on phones) would use the custom one anyway. |

The user picked the own control, on the condition of a timing test first.

## Measurements

Throwaway spike: desktop, headless, Release, 390 wide, Psalm 119 (397 paragraphs).

| | Load chapter | Append 62 paragraphs | Draw |
|---|---|---|---|
| Version 3 template | 487 ms | 101 ms | 83 ms |
| Own control | 68 ms | 6 ms | 14 ms |
| One plain `TextBlock` per paragraph | 84 ms | 6 ms | 19 ms |
| Measure only, no controls | 5 ms | | |

The cost today is the number of elements per paragraph (about a dozen), not text shaping. The spike control was
lighter than the real one will be. No tablet numbers yet: check on the tablet once the real control exists.

## The look (version 5)

Sizes are at the default 19 body size.

**Text:** 19 size, 30 line height (as today). "LORD" and "GOD" in small capitals. Side margin 40 on wide screens and
24 on narrow ones (my call: the prototype used 40 everywhere, which is tight on a phone). The right footnote gutter
stays.

**Verse numbers:** inline, raised, about 0.65 of body size, muted colour. Verse 1 is not numbered, the chapter number
stands for it.

**Chapter number:** about two lines tall, regular weight, light colour, 32 above.

- Prose opening: a drop cap with two lines of text wrapping beside it, then full width.
- Poetry opening: the number on its own line and verse 1 starts on a new line below.
- With a superscription ("Of David."): the superscription sits beside the number on the same baseline, then the
  poetry starts below.
- Section headings and cross references of the chapter come *above* the number.

**Headings**

- Book title: every book, centred, bold, 36, with a short rule under it, about 56 above and 28 below. It uses the
  name the app shows in its picker ("Psalms").
- Section heading: left, bold italic, slightly larger than body, about one line above and a little below.
- Cross references: left, italic, smaller, muted, still tappable.
- Psalm superscription: italic, not bold.
- Psalm book division ("BOOK I"): small, letter spaced, muted. The chapter range line under it is not shown.

**Poetry:** first line indented 1 em per level. Wrapped lines hang a further 2 em so they never read as a new line.
Stanza breaks are a gap of 0.4 line. "Selah" lines are right aligned, italic, muted.

**Prose:** no first line indent, no extra paragraph gap. Quoted or listed lines indent 1 em per level.

**Book introductions** (only translations that have one): after the book title, an upright bold heading; text at 0.9 of
body size; bulleted lists; a full width divider before scripture. No copyright line.

**Footnotes:** no markers inside the text; the chips in the right gutter stay. (I proposed this and the user did not
object.)

**Colours:** each theme needs text, muted (verse numbers, references), light (chapter number) and rule colours. The
four existing themes keep their background and text colours; only muted, light and rule come from the prototype's
`THEMES` table (my call).

## How

- **Parser.** Version 5 gets its own paragraph list, built beside the existing ones, the way
  `IntroLayoutParagraphs` is today. It needs what the current list throws away or flattens: the paragraph style,
  where verse numbers are (today they are superscript digits mixed with footnote markers), stanza breaks, and a book
  title line. The chapter number attaches to the first superscription or scripture paragraph, not to a heading above
  it. Jumping to a chapter still lands at its first heading.
- **Layout.** A plain function from (paragraph, width, style) to positioned lines and a height, using Avalonia's line
  by line text formatting. No controls, no visual tree.
- **Control.** Draws the layout's result, one per paragraph, used by a new version 5 template. Long press still opens
  selectable text.
- **Journal metrics are fixed (my call).** In a version 5 journal the side margin and footnote gutter come from
  fixed values (40 and 64), never from the device width, so ink drawn on one device lines up on another. The
  responsive values apply only when no journal is active. Today the gutter follows the viewport even inside a journal.
- **Short chapter openings (my call).** If a prose chapter's first paragraph is one line, it still reserves the two
  lines of the drop cap. A paragraph's height depends only on itself, the width and the style.
- **Wide windows (my call).** No maximum text width is added; this stays as today.
- **Font setting.** Four choices in the app menu next to the theme swatches, saved the same way as the theme, applied
  to all tabs.
- **Tests.** The version 1 to 4 paragraph lists are unchanged; layout function tests (drop cap wrap, hanging indent,
  baseline); headless screenshots of each case on phone and desktop; a `render.ps1` pass across themes.

## Left to the builder

How the control is split into classes, how small capitals are produced if a font lacks the feature, how footnote
chips and cross references are hit tested (control or child buttons), fine spacing, the style of acrostic letter
headings, fallback for Hebrew letters, and the order of work.

## Warm theme (decided)

The approved preset used a warm off-white page which is not one of the app's four themes. Add it as a fifth theme,
"Warm" (light variant, background `#F5F0EF`, text `#46413C`). White stays the default and the other four themes are
unchanged apart from the new muted, light and rule colours.
