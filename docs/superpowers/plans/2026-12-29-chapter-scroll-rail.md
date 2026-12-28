# Chapter Scroll Rail Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the piled-up chapter chips with tick lines, thinned grey numbers and a thumb showing the chapter.

**Architecture:** A pure layout helper decides which ticks and numbers to draw. One custom control draws the track,
marks and thumb and hit-tests only track + thumb. `MainView` feeds it chapter start positions and a reading-line
fraction, both in paragraph-index units.

**Tech Stack:** Avalonia custom `Control` + `ICustomHitTest`, xunit v3 headless UI tests.

**Spec:** `docs/superpowers/specs/2026-12-29-chapter-scroll-rail-design.md`

## Global Constraints

- Number gap ≥ 18 dip; unlabelled tick skipped if < 3 dip from the previous one; priority: first/last, 50s, 10s, 5s, rest.
- No text layout change, no `LayoutEngineVersion` bump.
- Marks show only while dragging or fast panning; track/thumb visibility rules unchanged.
- No commits (not requested).

## Review Focus

- Infinite scroll off (one chapter loaded): thumb must show that chapter, not 1 at its top or the last at its bottom.
- Release after drag: thumb number must stay on the chapter it was released on.
- Short books / single chapter (Obadiah): no crash, "1" shown.
- Press on the thumb's left part (outside the 12 dip track) must drag, not pan the text.
- Text beside the rail (not under the thumb) must stay tappable.

---

### Task 1: Layout helper
**Files:** Create `MyBibleApp/Helpers/ChapterRailLayout.cs`; Test `MyBibleApp.UiTests/ChapterRailLayoutTests.cs`.
**Produces:** `ChapterRailLayout.Chapter(int Number, double Start)`, `Mark(int Number, double Y, bool Labelled)`,
`Build(IReadOnlyList<Chapter>, double top, double height)`, `ChapterAt(IReadOnlyList<Chapter>, double fraction)`.
- [ ] Failing tests: round numbers win on 150 crowded chapters; labels ≥ 18 apart; ticks ≥ 3 apart unless labelled; all 21 labelled on a tall track; `ChapterAt` exact at a boundary.
- [ ] Implement; run `scripts\test.ps1 -Project UiTests -Filter ChapterRailLayout`.

### Task 2: Control and wiring
**Files:** Create `MyBibleApp/Controls/ChapterScrollRail.cs`; Modify `Views/MainView.axaml`, `Views/MainView.axaml.cs`;
Test `MyBibleApp.UiTests/ChapterScrollRailTests.cs`.
**Consumes:** Task 1. **Produces:** `SetChapters`, `ThumbFraction`, `ShowMarks`, `ThumbChapter`, `ThumbRect`,
`FractionAt(double y)`, `HitTest(Point)`.
- [ ] Failing tests for every Review Focus line, plus a Psalms drag screenshot.
- [ ] Control replaces `ReaderProgressTrack` + `ChapterMarkersCanvas`; reading-line fraction from realized items; release aligns the reading line.
- [ ] Run full `scripts\test.ps1`; read screenshots.
