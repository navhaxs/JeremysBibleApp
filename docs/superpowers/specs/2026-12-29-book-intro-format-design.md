# Book introduction formatting

## Intent

Some translations have a book introduction before chapter 1. It should read as front matter, not as
the start of chapter 1.

Today (`UsxBibleParser`):

- The copyright line (`rem`) is treated as body text, comes first and takes the chapter "1".
- The book title (`mt1`) and "Introduction" heading (`imt`) are discarded.
- Chapter 1 then shows a second "1".

## Target

Everything is left aligned in the normal text column.

```
Philippians                              large, bold
Introduction                             bold heading (only if the file has one)

An invented first paragraph...           normal text
An invented second paragraph...

Copyright © <years>                      small, grey, not italic
by <publisher>

1  ¹Paul and Timothy...                  the only "1"
```

## Rules

- A book "has an introduction" when it has introduction paragraphs (`im`, `ip`, `ili*`, ...) **before the first
  chapter element**. Position matters: `iex` also appears inside chapters (John 7) and stays as it is now.
- Title and heading are shown only for books with an introduction. BSB has `mt1` but no introduction, so BSB
  does not change at all.
- The copyright line moves to the end of the introduction. Only the text in the file is shown.
- Intro list lines (`ili*`) that start with `": "` show as bullets (`• First, ...`). The lead-in words are
  missing in the source file, and another app shows the same.
- The introduction stays above chapter 1 in the same scroll. Going to chapter 1 verse 1 lands at the top of the
  introduction, as it does today.

## Approaches

| Approach | Trade-off |
|---|---|
| **Layout engine version 4 (approved)** | Existing journals keep today's look, so their ink stays aligned. With such a journal active, the new look does not show. |
| Apply to all journals | Every journal gets the new look, but ink on chapter 1 of an affected book may sit out of place. |

A separate introduction screen was also considered. It is a much bigger navigation change for little gain.

## How

- `JournalLayout.CurrentVersion` becomes 4. No coordinate migration: versions 1 to 3 keep their own layout.
- For version 3 and earlier, the paragraph list must be exactly what the parser produces today. A test asserts
  this.
- New paragraph kinds are drawn by a new V4 template. `ParagraphTemplateLegacy` and `ParagraphTemplateV3` are
  not edited.
- Activating or clearing a journal that crosses the version 3/4 boundary rebuilds the chapter groups and the
  displayed window. Today only poetry indent is refreshed.
- Update the layout version notes in `AGENTS.md`.

## Naming

For legal reasons, no code, comment, test or document names a specific licensed translation or its publisher.
Test text is invented, never copied from a licensed translation.

## Not included

- Inline styles inside paragraphs (italic quoted phrases).
- Psalm titles (`cl`, "Psalm 1"), which show as plain text today.

## Left to the builder

Exact sizes and spacing, the grey brush (must work in all four themes), and where the version-dependent list is
built. Check the result with headless screenshots.
