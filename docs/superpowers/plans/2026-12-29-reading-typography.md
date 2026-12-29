# Reading Typography Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give the reader the approved typography (serif fonts with a picker, new headings, drop caps, poetry, a Warm theme) as layout engine version 5, one lightweight control per paragraph.

**Architecture:** The parser builds a third paragraph list for version 5. A plain function (`ParagraphLayouter`) turns (paragraph, width, style) into positioned lines and a height, and `ScriptureTextBlock` draws that result. Versions 1 to 4 keep their templates and lists untouched.

**Tech Stack:** C#, .NET 10, Avalonia 12.1.6 (`TextFormatter.Current.FormatLine`), xunit v3, `Avalonia.Headless`.

**Spec:** `docs/superpowers/specs/2026-12-29-reading-typography-design.md`. Visual reference: `docs/prototypes/reading-typography.html`, preset "Inspired" (serve over `http://localhost`).

## Before starting

- A separate session is fixing journal text width differing by device and edits `MainView.axaml.cs`, `Journal.cs` and `MyBibleApp.UiTests/JournalColumnWidthTests.cs` in this same checkout. **Do not start until its work is committed.** Then read what it changed:
  - If `JournalLayout.CurrentVersion` is already 5, this work is version 6: use 6 wherever this plan says 5.
  - If it already fixed the journal gutter, keep its mechanism and only add the version 5 values from Task 6.
- Branch `feat/reading-typography` from the current `fix/reading-fit-splitter` head (`master` lacks its three commits). First commit: the spec, this plan and the prototype.
- Run `scripts\test.ps1` and record the result as the baseline.

## Global Constraints

- `ParagraphTemplateLegacy`, `ParagraphTemplateV3`, `ParagraphTemplateFrontMatter` and the paragraph lists `BibleBook.Paragraphs` and `IntroLayoutParagraphs` are frozen. No coordinate migration.
- Journals of version 1 to 4 render exactly as today.
- Body text 19, line height 30.
- Fonts: Source Serif 4 (default), Literata, EB Garamond, Inter. Bundled, never fetched at run time. **Downloading font files needs the user's go-ahead.**
- Loading and appending a chapter must be no slower than today.
- Keep working: long-press selection, footnote taps on touch, cross reference taps, screen reader text, all reading themes.
- No code, comment, test or document names a specific licensed translation or its publisher. Test text is invented.

## Review Focus

1. A very narrow width, a very long word or a three digit chapter number (Psalm 119): text stays inside the column, nothing overlaps or loops (Task 4).
2. A prose chapter whose first paragraph is one line: the next paragraph starts below the drop cap (Task 4).
3. Theme or font changed while reading mid-chapter: the same verse stays on screen and no paragraph keeps a stale height or colour (Tasks 6 and 7).
4. A recycled list container given another paragraph: no leftover footnote chips, links or selection text (Task 5).
5. A stored font id or journal font that is unknown: falls back, no crash (Task 3).

---

### Task 1: Version 5 paragraph list

**Files:**
- Modify: `MyBibleApp/Models/BibleParagraph.cs`, `MyBibleApp/Models/BibleBook.cs`, `MyBibleApp/Services/UsxBibleParser.cs`
- Create: `MyBibleApp/Services/UsxTypographyParagraphs.cs`
- Test: `MyBibleApp.Journal.Tests/Unit/UsxTypographyParagraphsTests.cs`

**Interfaces — Produces:**
```csharp
public enum TypographyKind { None, Prose, Poetry, Selah, ListItem, SectionHeading, Superscription, BookDivision,
    AcrosticHeading, CrossReference, BookTitle, IntroHeading, IntroText, IntroBullet, IntroDivider }
// BibleParagraph
public TypographyKind Kind { get; init; }        // None in the older lists
public int IndentLevel { get; init; }            // q1/li1/lf = 1, q2/li2 = 2, q3 = 3
public bool StanzaBreakBefore { get; init; }
// BibleBook
public IReadOnlyList<BibleParagraph> TypographyParagraphs { get; init; }
// UsxTypographyParagraphs
internal static IReadOnlyList<BibleParagraph> Build(XElement usxRoot);
```

- [ ] **Step 1: Write the failing tests**

```csharp
private const string Songs = """
    <usx version="3.0"><book code="PSA" style="id">Test</book><para style="mt1">Songs</para>
    <chapter number="1" style="c"/>
    <para style="ms">BOOK I</para><para style="d">Songs 1–41</para><para style="s1">Two roads</para>
    <para style="r">(<ref loc="MAT 5:3">Matthew 5:3</ref>)</para>
    <para style="d"><verse number="1" style="v"/>Of a singer.<note caller="+" style="f"><char style="ft">A note.</char></note></para>
    <para style="b"/>
    <para style="q1">To you I sing.<verse number="2" style="v"/>Hear me,</para>
    <para style="q2">the LORD who hears.</para>
    <para style="qr">Selah</para></usx>
    """;

[Fact] public void Kinds_Text_And_Chapter_Number()
{
    var p = Parse(Songs).TypographyParagraphs;
    Assert.Equal(new[] { TypographyKind.BookTitle, TypographyKind.BookDivision, TypographyKind.SectionHeading,
        TypographyKind.CrossReference, TypographyKind.Superscription, TypographyKind.Poetry, TypographyKind.Poetry,
        TypographyKind.Selah }, p.Select(x => x.Kind));                  // the chapter range line is gone
    Assert.Equal("Of a singer.", p[4].Text);                             // no verse 1, no footnote marker
    Assert.Single(p[4].Footnotes);
    Assert.Equal("To you I sing. ²\u202FHear me,", p[5].Text);
    Assert.Equal(new int?[] { null, null, null, null, 1, null, null, null }, p.Select(x => x.ChapterDropCap));
    Assert.Equal(new[] { false, false, false, false, false, true, false, false }, p.Select(x => x.StanzaBreakBefore));
    Assert.Equal(new[] { 1, 2 }, new[] { p[5].IndentLevel, p[6].IndentLevel });
    Assert.Equal(new[] { 2, 2 }, new[] { p[5].StartVerse, p[6].StartVerse }); // same rules as the old list
}

[Fact] public void Introduction_Has_Kinds_A_Divider_And_No_Copyright()
{
    var p = Parse(WithIntro).TypographyParagraphs;                       // the XML in UsxBibleParserIntroTests
    Assert.Equal(new[] { "Jonah", "Introduction", "First intro paragraph.", "A list entry.", "A plain entry.", "",
        "Opening words.", "[A note inside the chapter.]" }, p.Select(x => x.Text));
    Assert.Equal(new[] { TypographyKind.BookTitle, TypographyKind.IntroHeading, TypographyKind.IntroText,
        TypographyKind.IntroBullet, TypographyKind.IntroBullet, TypographyKind.IntroDivider, TypographyKind.Prose,
        TypographyKind.Prose }, p.Select(x => x.Kind));
    Assert.Equal(1, p.Single(x => x.ChapterDropCap == 1).StartVerse);
}
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project Journal -Filter UsxTypography`. Expected: build error, `TypographyKind` not defined.
- [ ] **Step 3: Implement.** A separate pass over the document so the existing `Parse` loop does not change; make `CollapseWhitespace`, `ToSuperscript` and `ExtractFootnoteText` in `UsxBibleParser` `internal` for reuse.
  - Style map: `s*`, `mr` → SectionHeading; `ms` → BookDivision; `qa` → AcrosticHeading; `r` → CrossReference; `d` → Superscription, except a `d` directly after `ms`, which is skipped; `q`, `q1`–`q3`, `qc` → Poetry; `qr` → Selah; `li*`, `lf`, `pi*` → ListItem; `b` → no paragraph, sets `StanzaBreakBefore` on the next; everything else → Prose.
  - Before chapter 1: `imt*`, `is*` → IntroHeading; `ili*`, `io*` → IntroBullet (strip a leading `:`); other `i*` with text → IntroText; one IntroDivider after the last of them; `rem` is always dropped.
  - Every book starts with a BookTitle paragraph (text from `mt1`, else `h`).
  - Set `IsHeading` for SectionHeading, Superscription, BookDivision, AcrosticHeading, BookTitle, IntroHeading, IntroDivider; `IsParallelReference` for CrossReference; `IsPoetry`/`PoetryIndentLevel` for Poetry and Selah (existing reader logic relies on these).
  - `ChapterDropCap` goes on the chapter's first Superscription, Prose, Poetry, Selah or ListItem.
  - Verse number: superscript digits then `\u202F`, with a normal space before it when text precedes. Verse 1 adds nothing. Footnotes are collected, but no marker goes into the text.
- [ ] **Step 4: Run** `scripts\test.ps1 -Project Journal`. Expected: all pass, including the untouched intro tests.
- [ ] **Step 5: Commit** `feat: build the version 5 paragraph list`

### Task 2: Warm theme and reading colours

**Files:**
- Modify: `MyBibleApp/Models/AppTheme.cs`, `MyBibleApp/Views/MainView.axaml.cs` (`ApplyTheme`), `MyBibleApp.UiTests/RenderMatrixTests.cs`, `scripts/render.ps1` (header comment)
- Test: `MyBibleApp.UiTests/ReadingThemeTests.cs`

**Interfaces — Produces:** `AppTheme.MutedColor`, `.LightColor`, `.RuleColor` (`required Color`); `AppTheme.LightWarm`; application resources `ReadingMutedBrush`, `ReadingLightBrush`, `ReadingRuleBrush`, set by `ApplyTheme`.

| Id | Background / text | Muted | Light | Rule |
|---|---|---|---|---|
| `light-white` | unchanged | `#6F6F6F` | `#A9A9A9` | `#D8D8D8` |
| `light-sepia` | unchanged | `#7D6F5C` | `#B3A488` | `#DDD0B4` |
| `light-warm` ("Warm", new, third in `All`) | `#F5F0EF` / `#46413C` | `#7B746F` | `#ACA8A5` | `#DDD5D2` |
| `dark-grey` | unchanged | `#8F8A86` | `#6D6965` | `#3D3A38` |
| `dark-black` | unchanged | `#8A8A8A` | `#666666` | `#333333` |

- [ ] **Step 1: Write the failing test** (and change the id list in `Matrix_Covers_Four_Themes...` to the five ids, renaming it `Matrix_Covers_Five_Themes...`)

```csharp
[Fact] public Task Choosing_Warm_Sets_Its_Colours() => HeadlessSession.RunAsync(async () =>
{
    var window = UiTestHelpers.OpenMainWindow();
    UiTestHelpers.SetTheme(window, AppTheme.LightWarm);
    Assert.Equal(Color.Parse("#F5F0EF"), ((ISolidColorBrush)Application.Current!.Resources["ThemeBackgroundBrush"]!).Color);
    Assert.Equal(Color.Parse("#7B746F"), ((ISolidColorBrush)Application.Current.Resources["ReadingMutedBrush"]!).Color);
    Assert.Equal(Color.Parse("#ACA8A5"), ((ISolidColorBrush)Application.Current.Resources["ReadingLightBrush"]!).Color);
    await Task.CompletedTask;
});

[Fact] public void White_Stays_The_Default() => Assert.Same(AppTheme.LightWhite, AppTheme.GetById(null));
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project UiTests -Filter ReadingTheme`. Expected: build error, `LightWarm` not defined.
- [ ] **Step 3: Implement** the table.
- [ ] **Step 4: Run** `scripts\test.ps1 -Project UiTests -Filter Theme` and `-Filter Matrix_Covers`. Expected: pass.
- [ ] **Step 5: Commit** `feat: add the Warm reading theme and reading colours`

### Task 3: Bundled fonts and the font preference

**Files:**
- Create: `MyBibleApp/Assets/Fonts/` (Regular, Italic, Bold, BoldItalic static TTFs for the three new families, with each `OFL.txt`), `MyBibleApp/Models/ReadingFont.cs`
- Modify: `MyBibleApp/ViewModels/AppViewModel.cs`, `MyBibleApp/Views/AppShellView.axaml.cs` (beside `LoadThemeFromStorageAsync`)
- Test: `MyBibleApp.UiTests/ReadingFontTests.cs`

**Interfaces — Produces:**
```csharp
public sealed record ReadingFont(string Id, string Label, string FamilyUri)
{
    // Ids: "source-serif-4", "literata", "eb-garamond", "inter"
    public static IReadOnlyList<ReadingFont> All { get; }   // that order
    public static ReadingFont Default { get; }              // Source Serif 4
    public FontFamily Family { get; }
    public static ReadingFont GetById(string? id);          // unknown → Default
    public static FontFamily FromJournal(string? family);   // a Label → its Family; anything else → new FontFamily(family); empty → Inter
}
// AppViewModel
public string SelectedReadingFontId { get; set; }           // persisted as "SelectedReadingFontId"
public ReadingFont SelectedReadingFont { get; }
public Task LoadReadingFontFromStorageAsync();
```

- [ ] **Step 1: Ask the user** before downloading, naming each file, its source (the families' official OFL releases) and size. Stop here until they agree.
- [ ] **Step 2: Write the failing tests**

```csharp
[Fact] public Task Every_Font_Loads_Its_Own_Family_With_Verse_Digits() => HeadlessSession.RunAsync(async () =>
{
    foreach (var font in ReadingFont.All)
    foreach (var (style, weight) in new[] { (FontStyle.Normal, FontWeight.Normal), (FontStyle.Italic, FontWeight.Bold) })
    {
        Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(font.Family, style, weight), out var face));
        Assert.Contains(font.Label.Split(' ')[0], face!.FamilyName);
        foreach (var c in "⁰¹²³⁴⁵⁶⁷⁸⁹") Assert.True(face.CharacterToGlyphMap.ContainsGlyph(c), $"{font.Label} lacks U+{(int)c:X4}");
    }
    await Task.CompletedTask;
});

[Fact] public void Unknown_Ids_Fall_Back()
{
    Assert.Same(ReadingFont.Default, ReadingFont.GetById("comic-sans"));
    Assert.Same(ReadingFont.Default, ReadingFont.GetById(null));
    Assert.Equal("Inter", ReadingFont.FromJournal("").Name);
}
```
(The glyph lookup member name differs between Avalonia versions; use what 12.1.6 offers.) If a font lacks a superscript digit, stop and tell the user: the fix is rendering verse numbers with a font feature instead.

- [ ] **Step 3: Implement.** Family URI `avares://MyBibleApp/Assets/Fonts/<Folder>#<Family name>`; Inter is `fonts:Inter#Inter`. `AvaloniaResource Include="Assets\**"` already bundles the files.
- [ ] **Step 4: Run** `scripts\test.ps1 -Project UiTests -Filter ReadingFont`. Expected: pass.
- [ ] **Step 5: Commit** `feat: bundle reading fonts and save the font choice`

### Task 4: Layout function

**Files:**
- Create: `MyBibleApp/Typography/ParagraphLayouter.cs`, `MyBibleApp/Typography/ParagraphLayout.cs`, `MyBibleApp/Typography/SmallCaps.cs`
- Test: `MyBibleApp.UiTests/ParagraphLayouterTests.cs`

**Interfaces — Consumes:** `TypographyKind` and properties (Task 1). **Produces:**
```csharp
public sealed record ReadingTextStyle(FontFamily Font, IBrush Text, IBrush Muted, IBrush Light, IBrush Rule);
public sealed record PlacedLine(TextLine Line, Point Origin);            // relative to the text column
public sealed record LinkArea(Rect Bounds, ReferenceSegment Reference);
public sealed record ParagraphLayout(IReadOnlyList<PlacedLine> Lines, PlacedLine? ChapterNumber,
    IReadOnlyList<Rect> Rules, IReadOnlyList<LinkArea> Links, double Height);
public static class ParagraphLayouter
{
    public const double BodySize = 19, LineHeight = 30, FootnotePitch = 24;
    public static ParagraphLayout Layout(BibleParagraph paragraph, double textWidth, ReadingTextStyle style);
}
public static class SmallCaps { public static IReadOnlyList<(int Start, int Length)> Find(string text); } // "ORD", "OD" of whole words LORD, GOD
```

Values (dip), from the prototype's "Inspired" preset:

| Kind | Face and size | Colour | Placement |
|---|---|---|---|
| Prose | 19 / 30 | Text | x 0, no extra gap |
| Verse number (superscript run) | body | Muted | inline |
| Poetry level n | 19 / 30 | Text | first line x = 19n, wrapped lines x = 19n + 38 |
| Selah | italic | Muted | right aligned |
| ListItem level n | 19 / 30 | Text | all lines x = 19n |
| `StanzaBreakBefore` | | | 12 above |
| Chapter number | size 60, weight 400, line 57 | Light | 32 above the paragraph |
| SectionHeading | bold italic 20 / 28 | Text | 22 above, 5 below |
| CrossReference | italic 14.25, references underlined | Muted | 7 below; `Links` from `CrossReferenceParser.Parse` |
| Superscription | italic 19 / 30 | Text | |
| BookDivision, AcrosticHeading | 15.2, letter spacing 2 | Muted | 8 above and below |
| BookTitle | bold 36 / 43, centred | Text | 56 above, 16, a 36×3 centred rule (Rule), 28 below |
| IntroHeading | bold 20 | Text | 12 below |
| IntroText | 17.1 / 26.5 | Text | 12 below |
| IntroBullet | 17.1 / 26.5, "• " drawn by the layout | Text | first line x 7, wrapped x 22, 3 below |
| IntroDivider | | Rule | full width × 1, 32 above, 8 below |

Chapter number rules: Superscription → number at x 0, superscription 13 to its right, **last baselines equal**. Prose → number at x 0, the first two lines start at number width + 13, later lines at 0; height at least the number's height. Poetry, Selah, ListItem → number on its own line, 4 below, text underneath.

`Height` = max(text height, footnote count × 24) plus the margins above and below. Small capitals use the `smcp` feature on lowercased letters, or capitals at 0.75 size if the font lacks it; the paragraph's `Text` is never changed.

- [ ] **Step 1: Write the failing tests** (all inside `HeadlessSession.RunAsync`; `L(paragraph, width)` lays out with `ReadingFont.Default`; `P(kind, text, ...)` builds a paragraph)

```csharp
// Drop cap_wraps_two_lines
var l = L(P(TypographyKind.Prose, Long, chapter: 8), 400);
Assert.True(l.Lines[0].Origin.X > 20 && l.Lines[1].Origin.X == l.Lines[0].Origin.X);
Assert.Equal(0, l.Lines[2].Origin.X);
// Wrapped_poetry_hangs
var q = L(P(TypographyKind.Poetry, Long, indent: 2), 300);
Assert.Equal(38, q.Lines[0].Origin.X);
Assert.All(q.Lines.Skip(1), line => Assert.Equal(76, line.Origin.X));
// Superscription_shares_the_numbers_last_baseline
var d = L(P(TypographyKind.Superscription, Long, chapter: 51), 300);
var last = d.Lines[^1];
Assert.Equal(d.ChapterNumber!.Origin.Y + d.ChapterNumber.Line.Baseline, last.Origin.Y + last.Line.Baseline, 0.5);
// Poetry_opening_starts_below_the_number
var o = L(P(TypographyKind.Poetry, "Sing.", indent: 1, chapter: 3), 400);
Assert.True(o.Lines[0].Origin.Y >= o.ChapterNumber!.Origin.Y + o.ChapterNumber.Line.Height);
// One_line_prose_opening_reserves_the_drop_cap
Assert.True(L(P(TypographyKind.Prose, "Short.", chapter: 2), 400).Height >= 32 + 57);
// Narrow_width_long_word_and_three_digit_chapter
var n = L(P(TypographyKind.Prose, new string('m', 200), chapter: 119), 120);
Assert.All(n.Lines, line => Assert.True(line.Origin.X + line.Line.Width <= 121));
// Footnotes_set_the_minimum_height: one line with four footnotes → Height >= 96
// Small_caps_ranges
Assert.Equal(new[] { (1, 3), (10, 2) }, SmallCaps.Find("LORD our GOD, not LORDLY"));
// Cross_reference_has_link_areas: "(Matthew 5:3; Luke 6:20)" at width 400 → Links.Count == 2
// Title_has_a_centred_rule: BookTitle at width 400 → Rules.Single().Center.X == 200, Width == 36
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project UiTests -Filter ParagraphLayouter`. Expected: build error.
- [ ] **Step 3: Implement** with one `ITextSource` over the display string and `TextFormatter.Current.FormatLine`, one line at a time with that line's width. No controls.
- [ ] **Step 4: Run** the same command. Expected: pass.
- [ ] **Step 5: Commit** `feat: add the scripture paragraph layout function`

### Task 5: `ScriptureTextBlock`

**Files:**
- Create: `MyBibleApp/Controls/ScriptureTextBlock.cs`
- Test: `MyBibleApp.UiTests/ScriptureTextBlockTests.cs`

**Interfaces — Consumes:** Task 4. **Produces:**
```csharp
public class ScriptureTextBlock : Control
{
    // Styled properties: Paragraph (BibleParagraph?), GutterWidth (double), TextBrush, MutedBrush, LightBrush, RuleBrush (IBrush)
    // TextElement.FontFamily is inherited from the list.
    public ParagraphLayout? Layout { get; }
    public static readonly RoutedEvent<FootnoteClickedEventArgs> FootnoteClickedEvent;   // bubbles; Footnote, Anchor (Control)
    // Cross references raise CrossReferenceBlock.ReferenceClickedEvent, which MainView already handles.
}
```

Text width = available width − `GutterWidth`. Footnote chips are child `Button`s with class `footnote-gutter-chip`, created only when the paragraph has footnotes, stacked 24 apart at the bottom of the text in the gutter. Long press (450 ms, cancelled by 8 dip of movement, as `LongPressSelectableTextBlock`) opens a selectable flyout whose text block and flyout are created on first use. Automation: control type Text, name = chapter number (if any) then `Text`.

- [ ] **Step 1: Write the failing tests** (host the control in a plain `Window`, 400 wide, gutter 64)

```csharp
// Height_matches_the_layout_function: control.Bounds.Height == ParagraphLayouter.Layout(p, 336, style).Height
// Footnote_chip_click_raises_the_event: one footnote → window.Click(chip) → args.Footnote.Text == "A note."
// Reference_tap_raises_the_cross_reference_event: click Layout.Links[0] centre → args.BookCode == "mat", Chapter == 5
// Recycled_control_drops_old_content: Paragraph = withFootnote, then = plainPoetry → no Button descendants,
//     Layout.Links empty, Height equals a fresh control's
// Screen_reader_name: ControlAutomationPeer.CreatePeerForElement(control).GetName() == "8 " + p.Text
// Long_press_opens_selectable_text: MouseDown, WaitUntil a SelectableTextBlock with p.Text is visible (2000 ms)
// Brush_change_redraws: set MutedBrush to Red → WaitUntil Layout is a new instance
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project UiTests -Filter ScriptureTextBlock`. Expected: build error.
- [ ] **Step 3: Implement.** Cache the layout per (paragraph, width, font, brushes). Fill a transparent background so the whole row is hit testable. A link tap is a release within 8 dip of the press, so panning does not navigate.
- [ ] **Step 4: Run** the same command. Expected: pass.
- [ ] **Step 5: Commit** `feat: add the scripture text control`

### Task 6: Switch the reader to version 5

**Files:**
- Modify: `MyBibleApp/Models/Journal.cs`, `MyBibleApp/ViewModels/ScriptureViewModel.cs`, `MyBibleApp/ViewModels/JournalFlyoutViewModel.cs`, `MyBibleApp/Views/AppShellView.axaml.cs`, `MyBibleApp/Views/ParagraphTemplateSelector.cs` (if needed), `MyBibleApp/Views/MainView.axaml`, `MyBibleApp/Views/MainView.axaml.cs`
- Create: `MyBibleApp/Helpers/ReadingMargins.cs`
- Test: `MyBibleApp.UiTests/TypographyReaderTests.cs`; update `ParagraphLayoutTests.cs`, `BookIntroLayoutTests.cs`, `MainWindowSmokeTests.cs`, `Support/ReaderTestActions.cs`

**Interfaces — Consumes:** Tasks 1–5. **Produces:**
```csharp
// JournalLayout
public const int CurrentVersion = 5; public const int TypographyVersion = 5;
public static JournalLayout ForNewJournal(string fontLabel); // 600, 80, 115, fontLabel, 19, 30, CurrentVersion
// ReadingMargins
public static (double Left, double Gutter) For(int layoutVersion, bool journalActive, double viewportWidth);
// JournalFlyoutViewModel
public string ReadingFontLabel { get; set; }   // set wherever CurrentBookCode is set
```

| Version | Journal | Viewport | Left | Gutter |
|---|---|---|---|---|
| 5 | yes | any | 40 | 64 |
| 5 | no | < 500 | 24 | 32 |
| 5 | no | ≥ 500 | 40 | 64 |
| 1–4 | any | | as today (24; 32 or 64 by viewport) | |

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(5, true, 390, 40, 64)] [InlineData(5, true, 1280, 40, 64)]
[InlineData(5, false, 390, 24, 32)] [InlineData(5, false, 1280, 40, 64)]
[InlineData(4, false, 390, 24, 32)] [InlineData(4, false, 1280, 24, 64)]
public void Margins(int v, bool journal, double width, double left, double gutter) =>
    Assert.Equal((left, gutter), ReadingMargins.For(v, journal, width));

// Fresh_reader_uses_version_5: open 390×844 → realized items contain a ScriptureTextBlock; its effective FontFamily
//     is ReadingFont.Default.Family; GoTo "Psalms" 25 → the first item of chapter 25 is its SectionHeading and the
//     Superscription item carries ChapterDropCap 25
// Book_opens_with_the_picker_name: GoTo "Psalms" 1 → the first paragraph's Text == "Psalms"
// Old_journal_is_untouched: SetJournalLayout(version 4, FontFamily "Inter") → no ScriptureTextBlock realized and
//     the list FontFamily.Name == "Inter"; SetJournalLayout(null) → version 5 again, same header verse
// Version_5_journal_wraps_the_same_on_every_width: journal of ForNewJournal("Literata") at 390×844 and 1280×800 →
//     the same ScriptureTextBlock paragraph has the same Layout.Lines.Count and Height
// Theme_change_keeps_the_verse: GoTo "John" 3, scroll to verse 16, SetTheme(AppTheme.DarkBlack) → header unchanged
// New_journal_records_the_font: in JournalFlyoutViewModelTests, ReadingFontLabel = "Literata" → saved
//     Layout.FontFamily == "Literata", FontSizeDip == 19, LineHeightDip == 30, LayoutEngineVersion == 5
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project UiTests -Filter TypographyReader`. Expected: build error.
- [ ] **Step 3: Implement.**
  - `ParagraphsFor`: ≥ 5 → `TypographyParagraphs`. In `ApplyLoadedBook`, replace the BookTitle paragraph's text with `_bookTitle`.
  - `MainView.axaml`: add `ParagraphTemplateV5` (one `ScriptureTextBlock`, brushes from `DynamicResource Reading*Brush` and `ThemeForegroundBrush`, gutter from a new `ParagraphGutterWidthDip` resource). `ApplyParagraphTemplateForLayout` picks by three generations (< 3, 3–4, ≥ 5); the list's XAML default is V5.
  - `UpdateResponsiveRightMargin` takes both values from `ReadingMargins.For` and sets the list's left padding.
  - `PrepareForDisplay` returns version 5 paragraphs unchanged.
  - Font: with no journal the list uses `AppVM.SelectedReadingFont.Family`; a version 5 journal uses `ReadingFont.FromJournal(layout.FontFamily)`; versions 1–4 keep today's code exactly.
  - `TextShape()` includes the template generation, left padding and font, so the reader returns to its verse.
  - Handle `FootnoteClickedEvent` on the list with the existing footnote flyout.
  - Both journal creation sites use `JournalLayout.ForNewJournal`.
  - On desktop, a version 5 journal's column keeps `TextColumnWidthDip` in a window narrower than it and scrolls
    sideways (today it shrinks, so text rewraps under the ink).
- [ ] **Step 4: Fix old tests** that meant version 3/4 by "no journal": pin `journalVersion: 4`. Replace `FindByText<TextBlock>("The Creation")` with a `ReaderTestActions` helper that looks up a realized paragraph by text.
- [ ] **Step 5: Run** `scripts\test.ps1`. Expected: only baseline failures, if any.
- [ ] **Step 6: Commit** `feat: render the reader with layout version 5`

### Task 7: Font picker

**Files:**
- Modify: `MyBibleApp/Views/MainView.axaml` (below `ThemeSwatchPanel`), `MyBibleApp/Views/MainView.axaml.cs`
- Test: `MyBibleApp.UiTests/FontPickerTests.cs`

**Interfaces — Consumes:** `ReadingFont.All`, `SelectedReadingFontId`. **Produces:** `WrapPanel x:Name="ReadingFontPanel"`, one button per font, `Tag` = id, label drawn in its own face, selected one outlined like the theme swatches.

- [ ] **Step 1: Write the failing tests**

```csharp
// Picking_a_font_changes_the_reader_and_keeps_the_verse: GoTo "John" 3, open AppMenuButton, click Tag "literata"
//     → list FontFamily == ReadingFont.GetById("literata").Family, a paragraph's Layout is new, header unchanged
// Font_choice_survives_a_restart: after the above, OpenMainWindow(resetState: false) → same family
// All_tabs_use_it: with a second tab, switching tabs shows the chosen family
// Picking_with_a_journal_active_leaves_the_journal_font
```

- [ ] **Step 2: Run** `scripts\test.ps1 -Project UiTests -Filter FontPicker`. Expected: fail, no element tagged "literata".
- [ ] **Step 3: Implement** beside `BuildThemeSwatches`, under a "Font" label.
- [ ] **Step 4: Run** the same command. Expected: pass.
- [ ] **Step 5: Commit** `feat: pick the reading font from the app menu`

### Task 8: Look, speed and docs

**Files:**
- Modify: `MyBibleApp.UiTests/Support/RenderMatrix.cs`, `AGENTS.md`
- Create: `MyBibleApp.UiTests/TypographyPerformanceTests.cs`

- [ ] **Step 1:** Add render states `psalm` (Psalms 25), `book-start` (Psalms 1) and `drop-cap` (John 3). Run `scripts\render.ps1 -States psalm,book-start,drop-cap,reading,menu`.
- [ ] **Step 2: Read every PNG** and compare with the prototype: number, superscription baseline, hanging poetry, title and rule, chips in the gutter, all five themes, phone and desktop. Fix what differs and report anything left.
- [ ] **Step 3: Write the speed test** (`Category=Render`, so it is skipped by default): Psalm 119 at 390 wide, load then append Psalm 118, median of 5, V5 template against `ParagraphTemplateV3` in the same harness. Assert V5 load and append are both no more than V3's. Print all four numbers.
- [ ] **Step 4: Run** `scripts\test.ps1 -IncludeRender`. Expected: pass; record the numbers.
- [ ] **Step 5: Update `AGENTS.md`:** current version 5 and its history line, the third paragraph list and template, `ParagraphLayouter`/`ScriptureTextBlock`, five themes, reading fonts.
- [ ] **Step 6: Commit** `docs: describe layout version 5` and ask the user to try it on the tablet: scrolling Psalms, long press, footnote and reference taps, the font picker.
