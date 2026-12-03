# Headless UI Test Harness Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `MyBibleApp.UiTests` project that boots the real `App` headless (Skia, no display), isolated from real user data and Google, with BSB USX pre-fetched once into a gitignored in-repo cache, plus a terse `scripts\test.ps1` runner for AI agent loops.

**Architecture:** Two env-var seams in `MyBibleApp.Sync` (`AppPaths`/`AppEnvironment`) redirect app data and disable Google sync. The UI test project starts a static `HeadlessUnitTestSession` (framework-agnostic, as in `C:\Users\Jeremy\RiderProjects\HandsLifted\HandsLiftedApp.UiTests`), sets the env vars to a per-run temp dir, copies a repo-local `.test-cache/UsxCache` into it, and exposes click/find/screenshot helpers.

**Tech Stack:** .NET 10, Avalonia 12.1.6 + `Avalonia.Headless`, xunit v3 (3.2.2), PowerShell.

**Spec:** `docs/superpowers/specs/2026-12-03-ui-test-harness-design.md`

## Global Constraints

- Env vars: `MYBIBLEAPP_DATA_DIR` (override of the `MyBibleApp` AppData root), `MYBIBLEAPP_DISABLE_SYNC=1` (skip auto-sync + silent auth). Unset = current behaviour, byte-for-byte.
- Dev/test cache lives at `<repo root>/.test-cache/UsxCache/<code>.usx`, gitignored. Nothing dev-only goes in AppData.
- USX source: `https://v1.fetch.bible/bibles/eng_bsb/usx/{code}.usx`; book codes from `MyBibleApp/Assets/books.json` key `books_ordered` (66 codes).
- Central package versions only in `Directory.Packages.props`. `Avalonia.Headless` = 12.1.6 (same as Avalonia).
- `MyBibleApp.Sync.csproj` compiles only `Services\Sync\*.cs`: new Sync files go in `MyBibleApp.Sync/Services/Sync/`.
- All UI tests run non-parallel (headless owns one UI thread). Headless renders at scale 1.0.
- No rendering/layout change anywhere, so `JournalLayout.LayoutEngineVersion` stays 1.
- Git: `MyBibleApp.sln`, `App.axaml`, `MainView.axaml`, `Styles/` have the user's **uncommitted** changes. Stage only files this plan names. Commit steps run only if the user has said to commit; for `MyBibleApp.sln` stage only the UiTests project hunks (`git add -p`).
- Commit message trailer: `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

## Review Focus

- `MYBIBLEAPP_DATA_DIR` set to blank/whitespace: treat as unset. Relative path: resolve with `Path.GetFullPath`. Non-existent dir: `AppPaths` must not throw (callers already `CreateDirectory`). (Task 1)
- Seeder offline / one book returns 404 / empty body: no exception, no zero-byte `.usx` saved, run continues. (Task 4)
- Interrupted download leaves a `*.tmp`: must not be copied into a run's data dir or counted as a cached book. (Task 4)
- Sync disabled but a cached OAuth token exists in the repo-root `token_cache_appdata`: silent auth must still not run. (Task 2)
- A test run must never write to the real `%APPDATA%\MyBibleApp`: assert `AppPaths.Root` is the temp dir while the window is open. (Task 3)
- App startup loads GEN 1:1 asynchronously; a fixed sleep is flaky: poll with a bounded timeout and fail with a clear message. (Task 3)

---

### Task 1: `AppPaths` / `AppEnvironment` seam

**Files:**
- Create: `MyBibleApp.Sync/Services/Sync/AppEnvironment.cs`, `MyBibleApp.Sync/Services/Sync/AppPaths.cs`
- Modify: `MyBibleApp.Sync/Services/Sync/SyncStoragePaths.cs`, `MyBibleApp/Services/JournalStore.cs` (~line 692), `MyBibleApp/Services/UiPreferencesStore.cs` (~line 68), `MyBibleApp/Services/TranslationManager.cs` (~line 165), `MyBibleApp/Services/UsxBibleApiLoader.cs` (line 26-28), `MyBibleApp/Views/LocalStorageDebugView.axaml.cs` (~line 30)
- Test: `MyBibleApp.Sync.Tests/AppPathsTests.cs`

**Interfaces:**
- Produces (namespace `MyBibleApp.Services.Sync`, both `public static`):
  - `AppEnvironment.DataDirVar = "MYBIBLEAPP_DATA_DIR"`, `AppEnvironment.DisableSyncVar = "MYBIBLEAPP_DISABLE_SYNC"` (`const string`)
  - `AppEnvironment.IsSyncDisabled { get; }` (reads env each call; true when value is `"1"` or `"true"`, case-insensitive)
  - `AppPaths.Root { get; }`: override dir (full path) if env var non-blank, else `Path.Combine(Environment.GetFolderPath(SpecialFolder.ApplicationData), "MyBibleApp")`
  - `AppPaths.LocalStorageDirectory`, `AppPaths.TranslationsDirectory`, `AppPaths.UsxCacheDirectory` = `Path.Combine(Root, "LocalStorage"/"Translations"/"UsxCache")`

- [ ] **Step 1: Write failing tests** in `AppPathsTests.cs`. Put the class in an xunit collection with parallelization disabled (`[Collection("EnvVars")]` + `[CollectionDefinition("EnvVars", DisableParallelization = true)]`) because it mutates process env vars; restore the previous value in `Dispose`. Tests:
  - `Root_WithoutOverride_IsAppDataMyBibleApp`: asserts equals `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyBibleApp")`.
  - `Root_WithOverride_ReturnsOverride`: env = temp path → `AppPaths.Root == that path`; `LocalStorageDirectory == Path.Combine(path,"LocalStorage")`; same for Translations and UsxCache.
  - `Root_BlankOverride_FallsBackToAppData` for `""` and `"   "`.
  - `Root_RelativeOverride_IsMadeAbsolute`: env = `"relative-dir"` → `Path.IsPathRooted(AppPaths.Root)` and ends with `relative-dir`.
  - `Root_NonExistentOverride_DoesNotCreateOrThrow`: dir absent after the call.
  - `IsSyncDisabled_Theory`: `"1"`/`"true"`/`"TRUE"` → true; unset/`""`/`"0"`/`"no"` → false.
- [ ] **Step 2: Run** `dotnet test MyBibleApp.Sync.Tests/MyBibleApp.Sync.Tests.csproj --filter AppPathsTests` → FAIL (types not defined).
- [ ] **Step 3: Implement** `AppEnvironment` and `AppPaths` per the Interfaces block (no caching, no directory creation).
- [ ] **Step 4: Run** the same filter → PASS.
- [ ] **Step 5: Replace the six `SpecialFolder.ApplicationData` reads** with `AppPaths.*`: `SyncStoragePaths.GetLocalStorageDirectory()` → `AppPaths.LocalStorageDirectory`; `JournalStore.GetDefaultStoragePath` (currently `...\MyBibleApp\LocalStorage`) → `AppPaths.LocalStorageDirectory`; `UiPreferencesStore.GetDefaultStoragePath` (currently `...\MyBibleApp`) → `AppPaths.Root`; `TranslationManager.GetDefaultTranslationsRoot` → `AppPaths.TranslationsDirectory`; `UsxBibleApiLoader.DiskCacheDirectory` → `AppPaths.UsxCacheDirectory`; `LocalStorageDebugView.RefreshAsync` `storagePath` → `AppPaths.LocalStorageDirectory`. Resulting paths must be identical to today's when the env var is unset. Leave `AndroidGoogleDriveAuthService` (`LocalApplicationData`, Android-only) alone. Add `using MyBibleApp.Services.Sync;` where missing.
- [ ] **Step 6: Verify** `dotnet build MyBibleApp.Desktop/MyBibleApp.Desktop.csproj -clp:ErrorsOnly` → no errors; `dotnet test MyBibleApp.Sync.Tests/MyBibleApp.Sync.Tests.csproj` → all pass (84 prior + new); `Grep "SpecialFolder.ApplicationData"` over `MyBibleApp*/**/*.cs` (excluding obj) matches only `AppPaths.cs`.
- [ ] **Step 7: Commit** `feat: AppPaths/AppEnvironment env-var seams for test isolation` (stage the files listed above).

---

### Task 2: Disable-sync guards

**Files:**
- Modify: `MyBibleApp.Sync/Services/Sync/SyncCoordinator.cs` (`TrySilentAuthAsync` ~line 173, `StartAutoSync`), `MyBibleApp/Services/SharedSyncRuntime.cs` (line ~66 `syncCoordinator.StartAutoSync(...)` and the `Resumed` handler's `StartAutoSync`)
- Test: `MyBibleApp.Sync.Tests/SyncCoordinatorTests.cs` (add) or a new `SyncDisabledTests.cs` in the `EnvVars` collection from Task 1

**Interfaces:**
- Consumes: `AppEnvironment.IsSyncDisabled` (Task 1)
- Produces: when `IsSyncDisabled`, `SyncCoordinator.TrySilentAuthAsync()` returns `false` without calling `IGoogleDriveAuthService`, and `SyncCoordinator.StartAutoSync(TimeSpan)` is a no-op (no timer, no sync calls).

- [ ] **Step 1: Write failing tests** (NSubstitute, mirroring construction in `SyncCoordinatorTests.cs`; env var set in the test, restored in `Dispose`):
  - `TrySilentAuth_SyncDisabled_ReturnsFalse_AndNeverCallsAuthService`: `await _authService.DidNotReceive().TrySilentAuthAsync()`.
  - `StartAutoSync_SyncDisabled_DoesNotSync`: start with `TimeSpan.FromMilliseconds(10)`, `await Task.Delay(150)`, assert the sync service received no calls.
  - `TrySilentAuth_SyncEnabled_StillDelegates` (guards against over-blocking): env unset → auth service called.
- [ ] **Step 2: Run** with `--filter SyncDisabled` → FAIL.
- [ ] **Step 3: Implement** the two early returns in `SyncCoordinator`. In `SharedSyncRuntime.Create`, the existing `StartAutoSync` calls already go through the coordinator guard; no extra code unless a direct timer exists (check and only guard what is not covered).
- [ ] **Step 4: Run** `dotnet test MyBibleApp.Sync.Tests/MyBibleApp.Sync.Tests.csproj` → all pass.
- [ ] **Step 5: Commit** `feat: MYBIBLEAPP_DISABLE_SYNC skips auto-sync and silent auth`.

---

### Task 3: UiTests project, headless session, first smoke test

**Files:**
- Create: `MyBibleApp.UiTests/MyBibleApp.UiTests.csproj`, `MyBibleApp.UiTests/AssemblyInfo.cs`, `MyBibleApp.UiTests/HeadlessSession.cs`, `MyBibleApp.UiTests/Support/RepoPaths.cs`, `MyBibleApp.UiTests/Support/UiTestHelpers.cs`, `MyBibleApp.UiTests/MainWindowSmokeTests.cs`
- Modify: `Directory.Packages.props` (add `<PackageVersion Include="Avalonia.Headless" Version="12.1.6" />` in the Avalonia group), `MyBibleApp.sln` (add project; see Global Constraints), `.gitignore` (append `.test-cache/`)

**Interfaces:**
- Produces:
  - `HeadlessSession.Run(Action)`, `Task Run<T>(Func<T>)`, `Task RunAsync(Func<Task>)` (async body pumped via `Dispatch<object?>(async () => { await body(); return null; }, ...)`; see HandsLifted `HeadlessSession.cs` for why a plain `Dispatch(Func<Task>)` would be false-green). Lazily starts the session on first use (`EnsureStarted()`); `HeadlessSession.DataDir` (temp dir for this run). Cleanup via `AppDomain.CurrentDomain.ProcessExit` deletes `DataDir` (best effort).
  - `RepoPaths.Root` (walks up from `AppContext.BaseDirectory` to the dir containing `MyBibleApp.sln`; throws with a clear message if not found), `RepoPaths.UsxCacheDir` = `Root/.test-cache/UsxCache`.
  - `UiTestHelpers` (static, in `MyBibleApp.UiTests.Support`): `MainWindow OpenMainWindow(double width = 1280, double height = 800)` (creates and shows `new MyBibleApp.Views.MainWindow`, then `Settle()`), `void Settle()` (`Dispatcher.UIThread.RunJobs()`), `bool WaitUntil(Func<bool> condition, int timeoutMs = 15000)` (pumps `RunJobs` + `Thread.Sleep(20)`; returns false on timeout), `T? Find<T>(this Visual, Func<T,bool>? = null)`, `T? FindByName<T>(this Visual, string name)`, `T? FindByText<T>(this Visual, string text)`, `Point CentreIn(this Control, Window)`, `void Click(this Window, Control)`, `void Screenshot(this Window, string name)` (to `AppContext.BaseDirectory/screenshots/{name}.png`, prints the path). Port the bodies from `C:\Users\Jeremy\RiderProjects\HandsLifted\HandsLiftedApp.UiTests\Support\UiTestHelpers.cs`.
- Session start order (matters: static initializers read the env var once): (1) create `DataDir` under `Path.GetTempPath()/MyBibleUiTests/<guid>`; (2) `Environment.SetEnvironmentVariable` for `AppEnvironment.DataDirVar` = `DataDir` and `AppEnvironment.DisableSyncVar` = `"1"`; (3) call `UsxCacheSeeder` (Task 4; skip the call until Task 4 lands); (4) `HeadlessUnitTestSession.StartNew(typeof(HeadlessEntry))`.
- `HeadlessEntry.BuildAvaloniaApp()`: `AppBuilder.Configure<MyBibleApp.App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })`.
- `AssemblyInfo.cs`: `[assembly: CollectionBehavior(DisableTestParallelization = true)]`.
- csproj: `net10.0`, `Nullable enable`, `ImplicitUsings enable`, `IsPackable false`; packages `Avalonia`, `Avalonia.Headless`, `Avalonia.Skia`, `Avalonia.Fonts.Inter`, `Microsoft.NET.Test.Sdk`, `xunit.v3`, `xunit.runner.visualstudio` (same asset flags as `MyBibleApp.Sync.Tests.csproj`); `ProjectReference` to `..\MyBibleApp\MyBibleApp.csproj` and `..\MyBibleApp.Sync\MyBibleApp.Sync.csproj`.

- [ ] **Step 1: Write the failing test** `MainWindowSmokeTests`:
  - `MainWindow_Opens_Loads_Default_Chapter_And_Renders`: inside `await HeadlessSession.RunAsync(async () => { ... })`: open window; `Assert.True(UiTestHelpers.WaitUntil(() => window.FindByName<Button>("HeaderLookupButton")?.Content is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text) && tb.Text != "Bible content unavailable"), "default chapter never loaded")`; assert `window.CaptureRenderedFrame()` is not null; `window.Screenshot("mainwindow")`; `window.Close()`.
  - `Run_Uses_Isolated_DataDir`: while window open, `Assert.Equal(HeadlessSession.DataDir, AppPaths.Root)` and `Assert.StartsWith(Path.GetTempPath(), AppPaths.Root)`.
  - `Run_Has_Sync_Disabled`: `Assert.True(AppEnvironment.IsSyncDisabled)`.
- [ ] **Step 2: Create the project, packages, sln entry, `.gitignore` line; run** `dotnet test MyBibleApp.UiTests/MyBibleApp.UiTests.csproj --filter MainWindowSmokeTests` → FAIL (helpers/session missing, or compile errors).
- [ ] **Step 3: Implement** `HeadlessSession`, `RepoPaths`, `UiTestHelpers` per Interfaces. If xunit v3 + headless misbehaves (e.g. dispatcher/threading), switch the project to MSTest exactly like HandsLifted's `HandsLiftedApp.UiTests.csproj` and note it in `AGENTS.md`; do not mix frameworks.
- [ ] **Step 4: Run** the filter → PASS. Open `MyBibleApp.UiTests/bin/Debug/net10.0/screenshots/mainwindow.png` and confirm it shows the app UI with Bible text (not blank). If the first run hits fetch.bible for GEN (cache not seeded yet), that is expected until Task 4.
- [ ] **Step 5: Commit** `feat: add MyBibleApp.UiTests headless harness` (stage the new project dir, `Directory.Packages.props`, `.gitignore`, sln hunks only).

---

### Task 4: BSB USX cache seeder

**Files:**
- Create: `MyBibleApp.UiTests/Support/UsxCacheSeeder.cs`
- Modify: `MyBibleApp.UiTests/HeadlessSession.cs` (start-order step 3)
- Test: `MyBibleApp.UiTests/UsxCacheSeederTests.cs` (plain tests, no UI thread, fake `HttpMessageHandler`)

**Interfaces:**
- Consumes: `RepoPaths.UsxCacheDir`, `HeadlessSession.DataDir` (Task 3); `AppPaths.UsxCacheDirectory` (Task 1)
- Produces `public sealed class UsxCacheSeeder` (namespace `MyBibleApp.UiTests.Support`):
  - `UsxCacheSeeder(HttpClient http, string cacheDir, IReadOnlyList<string> bookCodes)`
  - `Task<SeedResult> EnsureCachedAsync(CancellationToken ct = default)`: downloads each code whose `{cacheDir}/{code}.usx` is missing, with bounded parallelism (4), URL `https://v1.fetch.bible/bibles/eng_bsb/usx/{code}.usx`; writes to `{code}.usx.{guid}.tmp` then `File.Move(..., overwrite: true)`. Non-success status, exception, or empty body ⇒ skip that book, record it. Never throws for network/HTTP failures.
  - `int CopyInto(string destUsxCacheDir)`: copies only `*.usx` files (not `*.tmp`), returns count.
  - `record SeedResult(int Downloaded, int AlreadyCached, IReadOnlyList<string> Failed)`
  - `static IReadOnlyList<string> LoadBookCodes(string booksJsonPath)`: reads `books_ordered` from `MyBibleApp/Assets/books.json` (find via `RepoPaths.Root`).
- Wiring in `HeadlessSession.EnsureStarted`: seeder over a real `HttpClient`, `RepoPaths.UsxCacheDir`, `LoadBookCodes(...)`; `EnsureCachedAsync().GetAwaiter().GetResult()`; log one line (`Seeded USX cache: N downloaded, M cached, K failed`); `CopyInto(AppPaths.UsxCacheDirectory)` (create the dir first). Failed books only produce the log line.

- [ ] **Step 1: Write failing tests** (temp dirs; stub handler returning canned responses and counting requests):
  - `EnsureCached_DownloadsMissingBooks_AndWritesUsxFiles`: 3 codes, handler returns `<usx>{code}</usx>` → 3 files, `Downloaded == 3`.
  - `EnsureCached_SkipsBooksAlreadyOnDisk`: pre-create one file → handler receives 2 requests, `AlreadyCached == 1`.
  - `EnsureCached_Http404_RecordsFailure_NoFile_NoThrow`.
  - `EnsureCached_NetworkException_RecordsFailure_NoThrow` (handler throws `HttpRequestException`).
  - `EnsureCached_EmptyBody_IsNotSaved`.
  - `CopyInto_CopiesOnlyUsxFiles_IgnoresTmp`: cache has `gen.usx` and `jhn.usx.abc123.tmp` → dest has only `gen.usx`.
  - `EnsureCached_LeavesNoTmpFilesBehind` after success.
  - `LoadBookCodes_ReadsBooksOrdered_From_Real_BooksJson`: returns 66 codes, first `"gen"`, contains `"jhn"`.
- [ ] **Step 2: Run** `--filter UsxCacheSeederTests` → FAIL.
- [ ] **Step 3: Implement** `UsxCacheSeeder` and wire it into `HeadlessSession`.
- [ ] **Step 4: Run** `--filter UsxCacheSeederTests` → PASS. Then run the full UiTests project twice: first run populates `.test-cache/UsxCache` (expect 66 files, ~8 MB; `git status` must not list `.test-cache`), second run logs `0 downloaded, 66 cached` and `MainWindow_Opens_...` is noticeably faster and does not fetch GEN from the network (`MBA_STARTUP ... disk-cache read` in the output).
- [ ] **Step 5: Commit** `feat: pre-seed BSB USX cache for UI tests`.

---

### Task 5: Interaction helpers and click-through tests

**Files:**
- Modify: `MyBibleApp.UiTests/Support/UiTestHelpers.cs` (add `ClickWith`/`RightClick` only if used below; add `FindFlyoutItem` only if a flyout needs it)
- Create: `MyBibleApp.UiTests/VersePickerTests.cs`, `MyBibleApp.UiTests/TabBarTests.cs`

**Interfaces:**
- Consumes: `OpenMainWindow`, `WaitUntil`, `FindByName`, `Click`, `Screenshot` (Task 3). Named controls: `HeaderLookupButton` (flyout with `LookupBooksList`, `LookupChaptersList`, `LookupVersesList` ListBoxes, "Go" button, `OnLookupGoButtonClick`) in `MyBibleApp/Views/MainView.axaml` (~lines 418-520); `AddTabButton`, `TabButtonsHost` in `MyBibleApp/Views/AppShellView.axaml` (~lines 152-170).
- Produces: nothing later tasks rely on.

Headless popups live in the window's overlay layer (not a separate `PopupRoot`), so flyout content may be reachable from the window's visual tree; if not, assert on `button.Flyout.IsOpen` and drive the ListBoxes through `SelectedIndex` on the located ListBox. Read `MainView.axaml.cs` (`OnLookupFlyoutOpened`, `OnLookupGoButtonClick`) before writing the tests.

- [ ] **Step 1: Write failing tests**:
  - `VersePicker_Opens_Lists_Books`: click `HeaderLookupButton`, `WaitUntil` the `LookupBooksList` has `Items.Count == 66`; screenshot `versepicker-open`.
  - `VersePicker_Select_John_3_16_Go_Updates_Header`: select the John book entry, chapter 3, verse 16, click Go; `WaitUntil` the header text contains `"3:16"` and the book title for John (use the exact title the app shows; read it from the header after navigation, do not hard-code a guess without running); screenshot `versepicker-john-3-16`.
  - `AddTab_Increases_Tab_Count`: count children of `TabButtonsHost` before, click `AddTabButton`, `WaitUntil` count is +1; screenshot `after-add-tab`.
  - `Switching_Tab_Changes_Active_Header` (only if two tabs can show different headers via the picker; otherwise drop this test and say why in the commit message).
- [ ] **Step 2: Run** `--filter "VersePickerTests|TabBarTests"` → FAIL (not yet written/selectors wrong); fix selectors against the real visual tree (use `FindByName` and print `window.GetVisualDescendants()` names if lost).
- [ ] **Step 3: Make them pass**; open the three screenshots and confirm the flyout and tab bar are visibly rendered.
- [ ] **Step 4: Repeat-run for flakiness:** run the full UiTests project 5 times (`dotnet test ... --no-build` in a loop or `scripts\test.ps1 -NoBuild -Repeat 5` once Task 6 exists); all green.
- [ ] **Step 5: Commit** `test: verse picker and tab bar UI tests`.

---

### Task 6: Runner script and docs

**Files:**
- Create: `scripts/test.ps1`
- Modify: `AGENTS.md` (new section after "Commands and workflows")

**Interfaces:**
- Consumes: the three test projects `MyBibleApp.Sync.Tests`, `MyBibleApp.Journal.Tests`, `MyBibleApp.UiTests`.
- Produces: `scripts\test.ps1 [-Project Sync|Journal|UiTests|All] [-Filter <name>] [-Repeat <n>] [-NoBuild]`: for each project runs `dotnet test <proj> --nologo -v q -clp:ErrorsOnly --logger "console;verbosity=minimal"` (adding `--no-build` when `-NoBuild` or repeat > 1, `--filter "FullyQualifiedName~$Filter"` when given), prints one line per run `"<project> : <Passed!/Failed! summary>"`, and on failure prints only failing-test blocks and compiler errors; exit code 1 if any run failed. Adapt `C:\Users\Jeremy\RiderProjects\HandsLifted\scripts\test.ps1` (project names and ValidateSet only). Verify the summary-line regex matches this repo's actual output and adjust if xunit v3 prints a different format.

- [ ] **Step 1: Write `scripts/test.ps1`.**
- [ ] **Step 2: Verify:** `scripts\test.ps1` → three summary lines all `Passed!`; introduce a deliberate failing assertion in a scratch test, confirm only the failing test block is printed and exit code is 1, then remove it. `scripts\test.ps1 -Project UiTests -Filter VersePicker` runs only those.
- [ ] **Step 3: Add the AGENTS.md section** "Headless UI tests (`MyBibleApp.UiTests/`)": run command; what it boots (real `App`, Skia, no display) and that it skips Google sync; env vars `MYBIBLEAPP_DATA_DIR`, `MYBIBLEAPP_DISABLE_SYNC` and that tests never touch real AppData; cache at `.test-cache/UsxCache` (gitignored, filled on first run, delete it to re-fetch); screenshots in `MyBibleApp.UiTests/bin/Debug/net10.0/screenshots/` and **read them after any UI change**; test body goes in `HeadlessSession.RunAsync`, poll with `WaitUntil` instead of sleeping; no parallelism; scale 1.0 only; popups are in the window overlay layer. Update the "Run sync tests" line to mention `scripts\test.ps1`. Also update the "Local storage defaults to `%APPDATA%\MyBibleApp\LocalStorage`" bullet to note the env override.
- [ ] **Step 4: Commit** `docs: test runner script and UI test guide`.

---

## Self-Review

- **Spec coverage:** project + packages + sln (T3); `MYBIBLEAPP_DATA_DIR` with six call sites (T1); `MYBIBLEAPP_DISABLE_SYNC` covering auto-sync + silent auth (T2; sign-in prompt can't fire because `HasPreviousAuthentication` reads the empty temp `LocalStorage`); session setup/cleanup (T3); shared in-repo cache, gitignore, atomic download, copy-per-run (T3/T4); helpers incl. `WaitUntil` (T3); three initial tests (T3 smoke, T5 picker + tab); `scripts\test.ps1` + AGENTS.md (T6); non-parallel collection (T3).
- **Types:** `AppPaths.UsxCacheDirectory`, `AppEnvironment.DataDirVar/DisableSyncVar/IsSyncDisabled`, `HeadlessSession.DataDir/RunAsync`, `RepoPaths.UsxCacheDir`, `UsxCacheSeeder.EnsureCachedAsync/CopyInto/LoadBookCodes` used consistently across tasks.
- **Known risk:** xunit v3 + `HeadlessUnitTestSession` is untested here (HandsLifted proves MSTest). T3 Step 3 names the MSTest fallback.
