# AGENTS Guide

## Scope and entry points
- Solution: `MyBibleApp.sln` (core app + Desktop/Android/iOS/Browser hosts + sync library + tests + demo).
- Runtime composition starts in `MyBibleApp/App.axaml.cs` and creates `MainViewModel` directly (no DI container).
- Desktop bootstrap is `MyBibleApp.Desktop/Program.cs`; use this as the fastest local iteration target.

## Architecture that matters
- UI and reading logic live in `MyBibleApp` (`Views/`, `ViewModels/`, `Services/`, `Models/`).
- Sync implementation is a separate library: `MyBibleApp.Sync` (referenced by `MyBibleApp/MyBibleApp.csproj`).
- Important: `MyBibleApp.Sync/MyBibleApp.Sync.csproj` compiles only `Services/Sync/*.cs`; files in `MyBibleApp.Sync/Services/*.cs` are currently not compiled.
- Main data flow for sync: `MainViewModel` -> `ISyncCoordinator` -> `IGoogleDriveSyncService` + local queue/storage.
- Progress flow: `IGoogleDriveSyncService.SyncProgress` -> `SyncCoordinator.SyncProgress` -> `MainViewModel` properties/logs -> `SyncControlView`/`SyncDebugView`.

## Sync behavior and persistence
- `SyncCoordinator` is local-first: reading progress and preferences are saved locally before remote sync (`CurrentReadingProgress`, `UserPreferences`).
- Offline behavior queues operations via `ISyncQueueManager`; reconnect or manual `ForceSync()` replays queue.
- Local storage defaults to `%APPDATA%\MyBibleApp\LocalStorage` (`FileBasedLocalStorageProvider`). All app data paths come from `AppPaths` (`MyBibleApp.Sync/Services/Sync/AppPaths.cs`); env var `MYBIBLEAPP_DATA_DIR` redirects the whole `MyBibleApp` data root (used by UI tests).
- Google Drive storage uses `appDataFolder` JSON files (`user_data.json`, `annotations.json`). `user_data.json` contains both reading progress and preferences in a single file.
- Desktop auth uses OAuth with `DriveAppdata` scope and a token cache folder `%APPDATA%\MyBibleApp\google_auth_tokens` (absolute path so rebuilds don't wipe it).

## Bible content pipeline
- Book metadata and defaults come from assets: `Assets/books.json`, `Assets/last_verse.json`.
- Initial content path: `MainViewModel` loads `Assets/usx/sample-jhn1.usx` via `UsxBibleAssetLoader`.
- On lookup change, `UsxBibleApiLoader` fetches USX from `https://v1.fetch.bible/bibles/eng_bsb/usx/{book}.usx` and caches by book code.
- `UsxBibleParser` normalizes USX into `BibleParagraph` + `BibleFootnote` models (including superscript verse markers).

## Project-specific coding patterns
- Avalonia compiled bindings are expected (`x:DataType` in XAML, `<AvaloniaUseCompiledBindingsByDefault>true`).
- `MainViewModel` is large and stateful by design; many UI actions route through it (auth, sync, lookup, tab persistence).
- `AppShellView` owns multi-tab lifecycle: creates multiple `MainViewModel` instances and persists tab state through preferences keys (`open_tabs_v1`, `active_tab_index`).
- Async/UI rule used in this repo: service calls typically use `ConfigureAwait(false)`; UI updates marshal through `Dispatcher.UIThread`.
- Touch scrolling is custom (`MainView.OnMarginTouch*`, the built-in `ScrollGestureRecognizer` is removed; see the file for why). Fling is a port of Android's spline fling: `Helpers/TouchVelocityTracker.cs` (quadratic least-squares release velocity from OS-timestamped samples), `Helpers/FlingPhysics.cs` (`Fling`: distance grows ~v^1.74, so hard flicks go far and gentle ones barely coast), driven per vsync by `TopLevel.RequestAnimationFrame`. **Feel is tuned in one place: `FlingTuning`** (`Friction` 0.015 = Android default, raise to stop sooner; `MaxVelocity`; `MinVelocity`). `EnableScrollDebugLogging` prints each fling's launch velocity, distance and per-frame steps. Headless tests check the maths and the distances applied, not feel: tune on a device.
- The reader scrollbar is `Controls/ChapterScrollRail.cs` (track, chapter-number thumb, chapter lines/numbers while dragging or panning fast; all of it fades out together when idle, see `ShowScrollRail`). Which numbers fit is `Helpers/ChapterRailLayout.cs`. Positions are paragraph-index fractions, read from a "reading line" that slides from screen top (start of book) to bottom (end): see `MainView.ReadingLineFraction`. With infinity scroll off it is a plain proportional scrollbar over the loaded chapter instead (`IsPlain`; an overlay, so the text column does not change).
  - Input: the thumb (while showing) on every platform; the track only on desktop (`TrackTakesInput`), so on phones a finger or palm on the edge pans the text. A press moves nothing until dragged 8dip. Touch goes through `OnMarginTouchPressed`, not the rail's own pointer handlers.
  - Under a finger the thumb grows (`IsHeld`, animated by the `HeldProgress` transition in XAML) so the number shows past it; mouse drags do not. Only the painting grows (`DrawnThumbRect`): drag maths stays on `ThumbRect`. It stops above `FloatingToolbar`, which paints over the rail (`HeldBottomInset`).
- A jump (verse picker, rail release, tab restore) builds only the whole chapters needed to fill the screen (`Helpers/JumpWindow.cs`; about 1ms per paragraph on a tablet, so neighbours follow through the scroll-driven checks and idle preload). While the rail thumb is held nothing is built until it rests for 100ms. Offset corrections after loading above must also move `_lastScrollOffset`, or the rail reads them as user scrolling.

## Releases
- Versions are semver: tag `vMAJOR.MINOR.PATCH` (features bump minor, fixes bump patch). Tags up to `v0.1d` predate this.
- Pushing a `v*` tag runs `.github/workflows/android-release.yml`, which publishes a signed APK as a GitHub release, so tag only what should ship. The workflow rejects non-semver tags. The APK's version name comes from the tag, its versionCode from the run number.

## Commands and workflows (verified where noted)
- Build desktop target: `dotnet build MyBibleApp.Desktop/MyBibleApp.Desktop.csproj` (verified).
- Run desktop app: `dotnet run --project MyBibleApp.Desktop/MyBibleApp.Desktop.csproj`.
- Run all tests with terse output: `scripts\test.ps1` (`-Project Sync|Journal|UiTests`, `-Filter <name>`, `-NoBuild -Repeat 10` to hunt flakes).
- Run sync tests: `dotnet test MyBibleApp.Sync.Tests/MyBibleApp.Sync.Tests.csproj` (verified: 107 passing).
- SDK baseline is .NET 10 preview-style (`global.json` pins `10.0.0` with prerelease allowed).
- Central package versions are in `Directory.Packages.props`; update versions there, not per project.

## Headless UI tests (`MyBibleApp.UiTests/`)

Boots the real `App` + `MainWindow` with `Avalonia.Headless` (real Skia rendering, no display), so a UI change can be checked by clicking through it and looking at the result. Run: `scripts\test.ps1 -Project UiTests` (add `-Filter VersePicker`, `-NoBuild` as needed). A plain `dotnet test` works too but prints build warnings.

- **Read the screenshots.** They land in `MyBibleApp.UiTests/bin/Debug/net10.0/screenshots/`. After any UI change, open the relevant PNG: a passing assertion does not prove it looks right.
- **Isolation (env vars, set by `HeadlessSession` before the app starts):** `MYBIBLEAPP_DATA_DIR` = a per-run temp dir, so tests never touch the real `%APPDATA%\MyBibleApp`; `MYBIBLEAPP_DISABLE_SYNC=1` = `SyncCoordinator` does no Google work at all (silent auth, interactive `AuthenticateAsync`, auto-sync, `PullFromDriveAsync`/`ForceSync` are all no-ops), so even a click on "Sign in" opens no browser. Both are read via `AppPaths` / `AppEnvironment` (`MyBibleApp.Sync/Services/Sync/`). `OpenMainWindow` deletes that data between tests, but the app's `JournalStore` keeps journals cached in memory: never assume it is empty.
- **One app for the whole run** (`AvaloniaTestIsolationLevel.PerAssembly`): one `Application` and UI dispatcher, as in the real app. Don't switch to Avalonia's per-test default: background work that outlives a test posts to `Dispatcher.UIThread`, which under per-test isolation let a pool thread become the UI thread ("a different thread owns it") or overran teardown's 5 s drain ("You've caused dispatcher loop"). `OpenMainWindow` registers each window to be closed when the test ends; a window made any other way needs `HeadlessSession.CloseAfterTest`. Statics, `Application.Resources` and theme carry over between tests (opening a window re-applies the saved theme).
- **BSB text is pre-seeded.** The first run downloads all 66 books once from fetch.bible into the gitignored `.test-cache/UsxCache/` at the repo root; every run copies that into its temp data dir, so tests are offline and fast. Delete `.test-cache` to re-fetch. If offline on the first run the app live-fetches missing books.
- **Writing tests:** put the body in `await HeadlessSession.RunAsync(async () => { ... })` (UI thread). `UiTestHelpers.OpenMainWindow()` waits until the startup overlay is gone (it swallows clicks before that). Helpers: `FindByName<T>`, `FindByText<T>`, `Find<T>`, `Click` (real pointer events through hit-testing), `WaitUntil(condition, timeoutMs)`, `Screenshot(name)`. Wait for async UI with `WaitUntil`, never a fixed sleep.
- **Render matrix (visual review / M3 styling work):** `scripts\render.ps1` renders every theme x size x state to `<theme>-<size>-<state>.png` plus `manifest.json`, headless, and exits non-zero if any combination fails to render. Subset: `-Themes dark-black -Sizes phone -States picker,menu -OutDir C:\temp\shots`. Themes: `light-white light-sepia light-warm dark-grey dark-black` (applied by clicking the real swatch in the app menu). Sizes: `desktop` 1280x800, `phone` 390x844. States: `reading psalm book-start drop-cap picker menu annotation journals delete-confirm signin-progress hover pressed` (the two overlay states are shown by setting `IsVisible`; the rest are driven by real input). Registry lives in `MyBibleApp.UiTests/Support/RenderMatrix.cs`: add a `RenderState` there for a new state. The full matrix takes about 4 minutes, so `scripts\test.ps1` skips it (`Category=Render`); pass `-IncludeRender` to include it. A same-state-twice render is asserted pixel-identical, so diffing PNGs between code changes is meaningful. Click the **left** part of the header button (`HeaderPoint`), not its centre: at phone width it runs under the neighbouring toolbar icons.
- All UI tests run **non-parallel** (one headless UI thread; `AssemblyInfo.cs`). xunit v3.
- Headless renders at scale 1.0 only. Flyouts (e.g. the verse picker) are hosted in the window's own visual tree, so `FindByName` finds their contents once opened.
- If every test fails with "Application Control policy has blocked ...dll", it is a transient Windows block on a fresh build: rerun (`scripts\test.ps1` retries once itself).

## Layout engine versioning (annotation compatibility)

**Any change to bible text rendering layout must increment `JournalLayout.LayoutEngineVersion`.**

Pen annotation strokes are anchored to paragraph Y-positions via `AnchorContentTop`. If the layout engine produces different paragraph positions for the same content, existing strokes will appear shifted or misaligned. This includes changes to:

- Paragraph measurement, spacing, or gap logic
- Font size / line height defaults or rendering
- Column width calculation or text margin handling
- USX-to-paragraph parsing that affects paragraph count or order
- Windowed/virtualised scroll behaviour that shifts paragraph offsets

`LayoutEngineVersion` is an `int` on `JournalLayout` (persisted in journal data files). Increment it whenever any of the above changes. On load, a version mismatch between the stored value and the current engine version is a signal that anchor positions may be stale; display a warning or apply a migration if feasible. Never silently discard strokes.

Current version: **5** (new journals come from `JournalLayout.ForNewJournal`, which sets it). History: 2 = compact poetry layout; 3 = a chapter that opens with body text shows its number on its own line (headings keep it inline), and footnote chips move from a per-paragraph column into the right gutter; 4 = a book introduction (`i*` paragraphs before chapter 1) is shown as front matter: book title, heading, text and then the small copyright (`rem`) line, with no chapter number; also in 4, a chapter's opening heading sits on the chapter number's baseline (`BibleParagraph.ChapterTitleOnBaseline`, set in `PrepareForDisplay`); 5 = the text is set like a book (below), with its own paragraph list and control, in the font the journal names, with margins that do not depend on the device. Its list leaves out the copyright (`rem`) line and the chapter range line under a book division (`d` or `mr`).

**Preferred way to evolve the layout: gate by version instead of migrating coordinates.** Journals keep rendering with the layout they were drawn on, so their anchors never go stale. Poetry is gated by `BibleParagraph.EffectivePoetryLevel` (set in `MainView.PrepareForDisplay`/`SetJournalLayout`). The v3 changes are gated by paragraph template: `MainView.axaml` has `ParagraphTemplateLegacy` (**frozen, exactly the v1/v2 layout — never edit it**) and `ParagraphTemplateV3`, switched by `MainView.ApplyParagraphTemplateForLayout` from `_activeLayoutEngineVersion` (no journal active = `CurrentVersion`). Legacy takes the right margin from the list's padding; v3 draws it as a gutter column inside each paragraph (so chips there are hit-testable — Avalonia doesn't hit-test children outside their parent's bounds), and the text column is identical in both. `ParagraphLayoutTests` asserts this. v4 is gated by paragraph list: the parser keeps `BibleBook.Paragraphs` as it was and builds `BibleBook.IntroLayoutParagraphs` beside it (`ScriptureViewModel.ParagraphsFor(version)`); front matter lines are drawn by `ParagraphTemplateFrontMatter`, picked by `ParagraphTemplateSelector`, and `SetJournalLayout` swaps lists in place (and returns to the current verse whenever a layout change moves text). For the next change, add a new template/flag/list the same way: once journals exist at a version, never edit what draws it in place.

### Version 5: how the reader draws text

- **Third paragraph list:** `BibleBook.TypographyParagraphs`, a separate USX pass (`Services/UsxTypographyParagraphs.cs`). Each paragraph has a `TypographyKind`, indent level and stanza break; the list opens with a book title line; footnote markers and the number of verse 1 are not in the text. `ScriptureViewModel.ParagraphsFor` picks the list; `PrepareForDisplay` passes v5 paragraphs through unchanged.
- **Template** `ParagraphTemplateV5` is one `Controls/ScriptureTextBlock` per paragraph. `Typography/ParagraphLayouter` breaks and places the lines (no controls needed, so a height can be had without building anything). The control draws them and adds the footnote chips, a long-press selection flyout, and a transparent button over each cross reference for the keyboard and screen readers (the pointer passes through it).
- **These move v5 ink**, so after v5 ships changing one needs a version bump: the numbers in `ParagraphLayouter` and its other logic (the styles per kind, the drop cap rules, verse number matching), `Typography/SmallCaps.cs`, what `UsxTypographyParagraphs` puts in the text, the bundled font files, the `Avalonia.Fonts.Inter` package version, and the `ReadingFont.Label` strings (journals store them and `FromJournal` matches them). In particular:
  - Verse numbers are always drawn upright (not every italic face has superscript digits).
  - The U+202F after a verse number is drawn as a resized U+00A0 (not every font has U+202F).
  - v5 journals use fixed margins, 40 left and a 64 gutter (`Helpers/ReadingMargins.cs`). With no journal, a viewport under 500 wide gets 24 and 32.
- A v5 journal on desktop keeps its column width in a narrower window, which scrolls sideways.
- **Reading fonts** (`Models/ReadingFont.cs`): Source Serif 4 (default), Literata and EB Garamond bundled in `Assets/Fonts/`, plus Inter from `Avalonia.Fonts.Inter` (no italic face, so it is synthesised). The app menu choice (`AppViewModel.SelectedReadingFont`) applies when no journal is active; a journal stores the font's label.
- **Text size and line spacing** (`Models/ReadingTextSize.cs` has the steps): A/A, -/+ and Reset buttons in the app menu (`AppViewModel.ReadingFontSize`, `ReadingLineSpacing`), saved locally. A v5 journal stores both (`FontSizeDip`, `LineHeightDip`) and keeps them; a new journal takes the reader's current ones. Reset goes to the defaults, or with a journal open, to that journal's two values. `MainView` sets them on the list as `ScriptureTextBlock.ReadingSizeProperty`/`ReadingLineHeightProperty`, inherited by the paragraphs. `ParagraphLayouter`'s numbers are for 19 on 30 and scale with them (the chapter number always spans two lines); footnote chips and margins do not scale. Older templates set their own sizes.
- **Themes** (`Models/AppTheme.cs`): Light, Sepia, Warm, Dark, Black. Each also gives muted, light and rule colours, published as `ReadingMutedBrush`, `ReadingLightBrush` and `ReadingRuleBrush`.
- `TypographyPerformanceTests` (`Category=Render`) asserts that loading and appending a chapter is no slower than with the v3 template.

### Migrator architecture (`InkAnchorMigrator`)

Two distinct migration layers run at stroke-load time (`LoadJournalStrokes` + `ReplaceChapterStrokes` in `MainView`):

**Layer 1 — Format migration (`MigrateGlobalAnchors`):** Converts legacy strokes where `AnchorChapter == 0`. Old strokes stored `AnchorParagraphIndex` as a *global* index across all paragraphs in the loaded book. Windowed scrolling broke this — only one chapter's paragraphs are in memory at a time. Migration looks up `allParagraphs[globalIdx]`, resolves to `(chapter, localIndex)` via `_paragraphChapterInfo`, and rewrites the stroke. Strokes with `AnchorChapter > 0` pass through with zero allocation. Runs regardless of layout engine version.

**Layer 2 — Layout engine version migration (version-dispatch block in `Migrate`):** Infrastructure for adjusting `AnchorContentTop` values when the layout engine changes between the version a journal was created under and the current version. Currently a no-op: v1/v2 → v3 needs no coordinate migration because those journals keep rendering the layout they were drawn on (see above). When `CurrentVersion` is bumped to N, add a `if (fromVersion < N) result = MigrateV{N-1}ToV{N}(result, ...)` step here.

**Key distinction:** Layer 1 is a one-time storage schema fix. Layer 2 is a coordinate correction. A stroke can need both: old format *and* created under an older layout engine.

`MainView._activeLayoutEngineVersion` tracks the loaded journal's version; `SetJournalLayout` updates it (normalises 0 → 1) whenever a journal is activated or cleared.

### How to bump the layout engine version

1. Increment `JournalLayout.CurrentVersion` in `MyBibleApp/Models/Journal.cs`.
2. Add a `MigrateV{old}ToV{new}` method to `InkAnchorMigrator` that adjusts `AnchorContentTop` for affected strokes.
3. Wire it into the version-dispatch block in `InkAnchorMigrator.Migrate`.
4. Update `AGENTS.md` "Current version" above.

## Integration notes and gotchas
- Credentials are loaded from `MyBibleApp/Assets/credentials.json` in app code (`AssetLoader.Open(...)`), not from solution root. Android uses `MyBibleApp/Assets/credentials.android.json` instead. Both are git-ignored (`credentials.*.json`), so a new machine must copy them in. `MyBibleApp.Android.csproj` fails the build (`MBA0001`/`MBA0002`) if the Android file is missing or has no `client_id`, because an APK without it cannot sign in and, installed over a working build, looks "signed out". Opt out with `-p:AllowMissingCredentials=true`.
- Building the Android APK on a dev VM: needs the `android` workload, an Android SDK (platform 36.1, build-tools 36.0.0) and a JDK; `scripts\build-android.ps1` prompts for the release-keystore passwords (`release.keystore` is git-ignored, alias `mybibleapp`) and builds with `AotAssemblies=false` (profiled AOT, the Release default, fails to resolve `Microsoft.NET.Runtime.MonoAOTCompiler.Task` on this SDK). The installed app is signed with that release key; a different key cannot update it in place.
- There is extensive historical documentation in root markdown files; treat code as source of truth when docs conflict.
- Current desktop build shows NU1903 warning on transitive `Tmds.DBus.Protocol`; keep this in mind for dependency updates.

