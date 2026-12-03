# Headless UI test harness (short design)

Date: 2026-12-03 · Status: awaiting approval

## Intent / why
Speed up AI-assisted coding agent loops. After a UI change the agent should run one command, get a
tiny pass/fail summary, and read screenshots to confirm the change looks right, without launching the
real app, touching real user data, or reaching Google. Modelled on `HandsLifted/HandsLiftedApp.UiTests`.

## Goals
- New project `MyBibleApp.UiTests` booting the real `App` with `Avalonia.Headless` + Skia (real renders, no display).
- Real pointer clicks through hit-testing, find-by-text helpers, screenshots to a fixed folder.
- `scripts\test.ps1`: terse output (one summary line + failing tests only; hides build warnings; `-Filter`, `-NoBuild`, `-Repeat`).
- Fully isolated: no real `%APPDATA%\MyBibleApp`, no Google sign-in/sync.
- Fast and offline-capable: BSB USX pre-fetched once into a shared uncommitted cache.
- AGENTS.md section documenting how to run it and to **read the screenshots**.

## Non-goals
- No live-app HTTP devtools service (Avalonia DevTools MCP already exists).
- No Android/iOS/Browser UI tests. No visual-diff/golden-image comparison.
- No refactor of `SharedSyncRuntime` to DI.

## Approaches considered
- **A. Separate project driving `HeadlessUnitTestSession` directly (chosen).** Full control of session, data dir, screenshots; framework-agnostic.
- B. `Avalonia.Headless.XUnit` `[AvaloniaFact]`: xunit v2 only, less control, splits repo across test stacks. Rejected.
- C. Port HandsLifted's DevTools HTTP service: large, redundant with the MCP. Rejected.

## Design
**Project:** `MyBibleApp.UiTests`, net10.0, xunit v3 (already used by Sync.Tests; builder's call to fall back to MSTest as HandsLifted does if xunit v3 + headless misbehaves). References `MyBibleApp`. Add `Avalonia.Headless` (same version as Avalonia, 12.1.6) to `Directory.Packages.props`; add to `MyBibleApp.sln`.
All tests in one non-parallel collection (headless owns a single UI thread). `HeadlessSession.Run/RunAsync` as in HandsLifted (async bodies must be pumped, not fire-and-forget).

**Production seams (small, test-only intent):**
1. `MYBIBLEAPP_DATA_DIR`: new `AppPaths` helper (in `MyBibleApp.Sync`, referenced by the app) replaces the six `Environment.SpecialFolder.ApplicationData` reads (JournalStore, TranslationManager, UiPreferencesStore, UsxBibleApiLoader, LocalStorageDebugView, SyncStoragePaths). If set, it is the `MyBibleApp` root; else current behaviour. `LocalApplicationData` use in `AndroidGoogleDriveAuthService` is Android-only and left alone.
2. `MYBIBLEAPP_DISABLE_SYNC=1`: skips `StartAutoSync`, startup auto-auth and the sign-in prompt/overlay. Unset = unchanged behaviour.

**Test session setup (assembly init):** create temp data dir, set both env vars before any app type is touched, copy the shared USX cache into `<dir>/UsxCache/`, start headless session. Cleanup deletes the temp dir.

**Shared USX cache:** `<repo root>/.test-cache/UsxCache/<code>.usx`, gitignored (add `.test-cache/` to `.gitignore`). Repo root found by walking up from `AppContext.BaseDirectory` to `MyBibleApp.sln`. Dev/test cache lives in the repo, never in AppData (only real app data belongs there). Survives `dotnet clean`/`bin`/`obj` wipes; each git worktree downloads its own copy once (accepted trade-off). On assembly init, any of the 66 books (from `Assets/books.json`) missing are downloaded once from `https://v1.fetch.bible/bibles/eng_bsb/usx/{code}.usx` (atomic temp-file+move, bounded parallelism). If offline/failed: log a warning and continue; tests needing that book fall through to the app's live fetch. Each run copies the cache into its temp data dir (about 8 MB, isolates tests from each other).

**Helpers (`Support/UiTestHelpers`):** `OpenMainWindow(w,h)`, `Settle()`, `Find<T>`, `FindByText<T>`, `Click`, `ClickWith`, `RightClick`, flyout/popup helpers, `Screenshot(name)` to `bin/.../screenshots/`, a bounded `WaitUntil(predicate, timeout)` for async UI.

**Initial tests:** (1) main window opens and renders a non-null frame + screenshot; (2) verse picker: open it and select a book/chapter/verse via real clicks, assert view-model state + screenshot; (3) tab bar: add/switch tab. Exact controls are the builder's call after reading the XAML.

**Docs:** AGENTS.md gets a "Headless UI tests" section (run command, env vars, cache location, screenshots path, "read them", single-thread/no-parallel rule, scale 1.0 caveat). `scripts\test.ps1` also covers `Sync.Tests`/`Journal.Tests` via `-Project`.

## Constraints / gotchas to respect
- Avalonia compiled bindings; `MainWindow` ctor touches `SharedSyncRuntime.Instance` (lazy static): env vars must be set before first access.
- Headless renders at scale 1.0 only; popups live in the window's overlay layer.
- Layout engine version unaffected (no rendering changes).

## Left to the builder
Exact test selectors, `AppPaths` placement/naming details, download parallelism, whether xunit v3 needs `OutputType=Exe`, warning-hiding flags in `test.ps1`.
