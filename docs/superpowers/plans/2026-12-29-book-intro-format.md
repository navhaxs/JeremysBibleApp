# Book Introduction Formatting Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Show a book's introduction as front matter (title, heading, intro text, small copyright) ahead of chapter 1.

**Architecture:** The parser keeps producing today's paragraph list, untouched, for layout versions 3 and earlier, and
also produces a second list for version 4 in which only the front matter differs. `MainView` picks the list by the
active layout version. Front matter lines get their own template; all other paragraphs still use the V3 template.

**Tech Stack:** C# / .NET 10, Avalonia 12, xunit v3, Avalonia.Headless.

**Spec:** `docs/superpowers/specs/2026-12-29-book-intro-format-design.md`

## Global Constraints

- No code, comment, test or document names a specific licensed translation or its publisher. Test text is invented.
- `JournalLayout.CurrentVersion` becomes 4. Versions 1 to 3 must render exactly the list the parser produces today.
- `ParagraphTemplateLegacy` and `ParagraphTemplateV3` are not edited.
- Books without an introduction (no `i*` text before the first chapter) are completely unchanged.
- Title, heading and copyright are left aligned. Copyright is small, grey, not italic.
- **Do not commit.** `master` already has uncommitted work, including in `MainView.axaml.cs` and `AGENTS.md`. Do not
  revert or reformat it.
- Run tests with `scripts\test.ps1`.

## Review Focus

- Activating or clearing a journal mid-book: the reader stays on the same chapter (Task 3).
- A book without an introduction: nothing is rebuilt or moved on a journal switch (Task 3).
- A version 3 journal already active when a book loads: today's list, no title (Task 3).
- An introduction with no `imt` heading, or a list line without the leading colon: shows cleanly (Task 1).
- Dark themes: the grey copyright stays readable (Task 2, screenshots).

---

### Task 1: Parser produces the front matter list

**Files:**
- Modify: `MyBibleApp/Models/BibleParagraph.cs`, `MyBibleApp/Models/BibleBook.cs`, `MyBibleApp/Services/UsxBibleParser.cs`
- Test: `MyBibleApp.Journal.Tests/Unit/UsxBibleParserIntroTests.cs` (create)

**Interfaces:**
- Produces: `enum FrontMatterKind { None, Title, Heading, Copyright }`; `BibleParagraph.FrontMatter { get; init; }`;
  computed `bool IsBookTitle`, `IsIntroHeading`, `IsCopyright`;
  `IReadOnlyList<BibleParagraph> BibleBook.IntroLayoutParagraphs { get; init; }` (returns `Paragraphs` itself when
  not set).

- [ ] **Step 1: Write the failing tests**

```csharp
private const string WithIntro = """
    <usx version="2.6">
      <book code="JON" style="id">Test</book>
      <para style="rem">Copyright © 2000 by Example Publisher</para>
      <para style="h">Jonah</para>
      <para style="mt1">Jonah</para>
      <para style="imt">Introduction</para>
      <para style="im">First intro paragraph.</para>
      <para style="ili1">: A list entry.</para>
      <para style="ili1">A plain entry.</para>
      <para style="ie" />
      <chapter number="1" style="c" />
      <para style="p"><verse number="1" style="v" />Opening words.</para>
      <para style="iex">[A note inside the chapter.]</para>
    </usx>
    """;

[Fact] // today's list, for journals at version 3 and earlier
public void Paragraphs_Are_Unchanged()
{
    var p = Parse(WithIntro).Paragraphs;
    Assert.Equal(new[] { "Copyright © 2000 by Example Publisher", "First intro paragraph.", ": A list entry.",
        "A plain entry.", "¹Opening words.", "[A note inside the chapter.]" }, p.Select(x => x.Text));
    Assert.Equal(new int?[] { 1, null, null, null, 1, null }, p.Select(x => x.ChapterDropCap));
    Assert.All(p, x => Assert.Equal(FrontMatterKind.None, x.FrontMatter));
}

[Fact]
public void Intro_Layout_Orders_Front_Matter_And_Keeps_One_Chapter_Number()
{
    var p = Parse(WithIntro).IntroLayoutParagraphs;
    Assert.Equal(new[] { "Jonah", "Introduction", "First intro paragraph.", "• A list entry.", "A plain entry.",
        "Copyright © 2000 by Example Publisher", "¹Opening words.", "[A note inside the chapter.]" },
        p.Select(x => x.Text));
    Assert.Equal(new[] { FrontMatterKind.Title, FrontMatterKind.Heading, FrontMatterKind.None, FrontMatterKind.None,
        FrontMatterKind.None, FrontMatterKind.Copyright, FrontMatterKind.None, FrontMatterKind.None },
        p.Select(x => x.FrontMatter));
    Assert.Equal(new int?[] { null, null, null, null, null, null, 1, null }, p.Select(x => x.ChapterDropCap));
    Assert.All(p, x => Assert.Equal(1, x.StartChapter));
}

[Fact]
public void Intro_Without_A_Heading_Still_Gets_A_Title()
{
    var p = Parse(WithIntro.Replace("""<para style="imt">Introduction</para>""", "")).IntroLayoutParagraphs;
    Assert.Equal(FrontMatterKind.Title, p[0].FrontMatter);
    Assert.Equal("First intro paragraph.", p[1].Text);
}

[Fact]
public void Book_Without_An_Introduction_Has_One_List()
{
    var book = Parse("""
        <usx version="3.0"><book code="JON" style="id">Test</book><para style="mt1">Jonah</para>
        <chapter number="1" style="c" /><para style="p"><verse number="1" style="v" />Words.</para></usx>
        """);
    Assert.Same(book.Paragraphs, book.IntroLayoutParagraphs);
}

private static BibleBook Parse(string xml) => new UsxBibleParser().Parse(XDocument.Parse(xml));
```

- [ ] **Step 2:** Run `scripts\test.ps1 -Project Journal -Filter UsxBibleParserIntro`. Expected: compile errors (members missing).
- [ ] **Step 3: Implement.** While before the first `chapter` element, build a second list alongside `paragraphs`:
  `imt*`/`is*` become `Heading`; `rem` becomes `Copyright` and is appended last; `ili*` text starting with `:` gets
  `• ` in place of the colon; every copy has `ChapterDropCap = null`. The book has an introduction when a front
  paragraph with a style starting `i` (not `imt*`, not `ie`) has text. Only then prepend a `Title` (text of `mt` or
  `mt1`, else `h`) and set `IntroLayoutParagraphs` to front list + the chapter paragraphs (same instances).
  `Paragraphs` logic does not change.
- [ ] **Step 4:** Run the same command. Expected: 4 passed.

### Task 2: Reader shows it under layout version 4

**Files:**
- Create: `MyBibleApp/Views/ParagraphTemplateSelector.cs`, `MyBibleApp.UiTests/BookIntroLayoutTests.cs`,
  `MyBibleApp.UiTests/Support/ReaderTestActions.cs`
- Modify: `MyBibleApp/Models/Journal.cs`, `MyBibleApp/ViewModels/ScriptureViewModel.cs`,
  `MyBibleApp/Views/MainView.axaml` (and `.axaml.cs`), `MyBibleApp/Helpers/InkAnchorMigrator.cs` (comment only),
  `MyBibleApp.UiTests/ParagraphLayoutTests.cs`, `AGENTS.md`

**Interfaces:**
- Consumes: Task 1.
- Produces: `JournalLayout.FrontMatterVersion = 4`, `JournalLayout.CurrentVersion = 4`;
  `IReadOnlyList<BibleParagraph> ScriptureViewModel.ParagraphsFor(int layoutEngineVersion)`;
  `ParagraphTemplateSelector : IRecyclingDataTemplate` with `IDataTemplate Body`, `IDataTemplate FrontMatter`.

- [ ] **Step 1: Write the failing UI test.** Move `HeaderText`, `Realized` and `GoTo` out of `ParagraphLayoutTests`
  into `ReaderTestActions`. In the new test, patch this run's `jon.usx` cache copy (same disposable pattern as
  `RuthTwoWithoutHeading`; no other test uses Jonah): insert the invented `rem`, `imt`, `im`, `ili1`, `ie` lines of
  Task 1 ahead of `<chapter number="1"`. `Intro_Shows_As_Front_Matter`, at 390x844, `GoTo(.., "Jonah", 1)`:
  - first four realized paragraphs have `FrontMatter` / text: Title "Jonah", Heading "Introduction", intro text, list
  - title, heading and copyright text have the same left edge as the intro text (±0.5)
  - title `FontSize` 30, copyright `FontSize` 13 and `FontStyle.Normal`
  - exactly one visible chapter number (`FontSize == 44`), below the copyright
  - `window.Screenshot("intro-front-matter")`
- [ ] **Step 2:** Run `scripts\test.ps1 -Project UiTests -Filter BookIntroLayout`. Expected: fails on the first assertion.
- [ ] **Step 3: View model.** Store both lists, assigning the intro list before `Paragraphs` so the change handler
  sees both (every place that assigns `Paragraphs`, including the failure path). `ParagraphsFor` returns the intro
  list when `layoutEngineVersion >= JournalLayout.FrontMatterVersion`.
- [ ] **Step 4: View.** Every `_paragraphs = vm.Paragraphs` in `MainView.axaml.cs` becomes
  `vm.ParagraphsFor(_activeLayoutEngineVersion)`. Add resources `ParagraphTemplateFrontMatter` and
  `ParagraphTemplateCurrent` (the selector: `Body` = V3, `FrontMatter` = the new one); the `ListBox` and
  `ApplyParagraphTemplateForLayout` use `ParagraphTemplateCurrent` wherever they use V3 now.
  - The selector picks by `FrontMatter != None` and reuses `existing` only if the same template built it.
  - Front matter template: the same two columns as V3 (`*`, `ParagraphGutterWidth`). Title 30 bold, margin
    `0,32,0,4`; heading 19 bold, line height 30; copyright 13, `SystemControlForegroundBaseMediumBrush`, margin
    `0,8,0,0`. All wrap.
- [ ] **Step 5:** Bump the version, note in `InkAnchorMigrator` that 1-3 to 4 needs no coordinate step, and update the
  layout version section of `AGENTS.md`: 4 = book introductions shown as front matter.
- [ ] **Step 6:** Run `scripts\test.ps1` (all). Expected: all pass. Open `intro-front-matter.png` and check it matches
  the spec's sketch.
- [ ] **Step 7:** Screenshot the same view under each of the four themes (`UiTestHelpers.SetTheme`) and check the
  copyright is readable in all of them.

### Task 3: Switching journals swaps the list and keeps your place

**Files:**
- Modify: `MyBibleApp/Views/MainView.axaml.cs` (`SetJournalLayout`)
- Test: `MyBibleApp.UiTests/BookIntroLayoutTests.cs`

**Interfaces:**
- Consumes: `ScriptureViewModel.ParagraphsFor(int)`.

- [ ] **Step 1: Write the failing tests.**
  - `Version_3_Journal_Shows_Todays_Layout`: activate `LayoutEngineVersion = 3`, then `GoTo` Jonah 1. No realized
    paragraph has `FrontMatter != None`; the first is the copyright with `ChapterDropCap == 1`.
  - `Switching_Journals_Keeps_The_Chapter`: `GoTo` Jonah 3, activate version 3, wait: header is still "Jonah 3:1" and
    chapter 3 is on screen; `SetJournalLayout(null)`: same again.
  - `Switching_At_Chapter_One_Swaps_The_Front_Matter`: at Jonah 1, version 3 removes the title; `null` brings it back.
  - `Book_Without_Intro_Is_Not_Rebuilt`: at John 15, hold the first realized `ListBoxItem.DataContext`; activate
    version 3; the first prose paragraph's `DataContext` is the same instance.
- [ ] **Step 2:** Run the `BookIntroLayout` filter. Expected: the two switching tests fail (title stays).
- [ ] **Step 3: Implement** in `SetJournalLayout`, after the template is applied: if
  `ParagraphsFor(_activeLayoutEngineVersion)` is not the same instance as `_paragraphs` and the list exists, read the
  selected chapter and verse **first**, set `_paragraphs`, `RebuildChapterGroups()`, `ReinitializeWindow()`, then
  `ScrollToReferenceAsync(chapter, verse)` with `_suppressReaderProgressSync` held. The window rebuild raises the
  chapter exit/enter events that reload ink.
- [ ] **Step 4:** Run `scripts\test.ps1 -Project All`. Expected: all pass.
