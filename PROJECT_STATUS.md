# Project Status — 2026-10-31

**Code history:** hardening commit `899e7ec` plus subsequent safety, UI, documentation and CI-fix commits. The
verification evidence below was collected on the combined tree. **Documentation sync:** 2026-10-31, after the
first public CI run.

## Snapshot

- **Product:** WinTune, a local-first native Windows diagnostics, maintenance and repair application.
- **Stack:** C# / .NET 10 / WPF. One desktop project and one test project. No server, no cloud dependency for core
  operation, no user accounts and no telemetry.
- **Catalog:** 85 operations — 46 Community, 25 Pro, 14 Technician. The binary's catalog is authoritative;
  `WinTune.exe --list-ops --json` is the current answer.
- **Tests:** 1,099 attributed test methods in `tests/WinTune.Tests` (1,053 `[Fact]`, 46 `[Theory]`, counted in source on
  2026-11-22), covering the operation engine, governance,
  approvals, safety boundaries, licensing, runbooks, scheduling, reporting, the database, the evidence engine and
  the view model.
- **Windows CI:** every run id below is a run that happened; none is a forecast. `41115155329` found five failures
  (`BUG-040`–`BUG-044`), fixed in `41125512412` and `41126410100` (green at 1,189). `41127511351` failed the
  concurrency race (`BUG-045`); after the configuration fix, `41129132056`, `41129973736`, `41130824499`,
  `41131439903` and `41132211274` were green at 1,190 (and `41129081374`, `41129906912`, `41131384561` were
  cancelled by superseding pushes, which is concurrency, not a defect). `41132607089` failed a different case:
  Full Check's smoke test threw `powershell.exe timed out` (`BUG-046`), fixed by launching nothing — and
  `41134030507` proved that fix, with exactly one case failing, which was neither the race nor the timeout but
  `BUG-047`, an evidence promise that had been kept by accident of file-name ordering. That run therefore *proved*
  `BUG-047`, the same way `41134030507` proved `BUG-046`: each run closes the previous defect and opens the next one
  it has not met yet. `BUG-048` - a test that captured the CLI by replacing the process console, and so caught
  another test's output - was fixed and mirrored in a four-check Linux CLI harness, and run `41136333755` closed
  it: `Failed: 0, Passed: 1191, Skipped: 0, Total: 1191`. Every Windows run since has been green at 1,191 —
  `41136333755`, `41136931246`, `41137585516` — each carrying every fix from `BUG-040` to `BUG-048`. Six runs
  surfaced six distinct real causes, none of them a flaky runner and none of them found by a build succeeding. What
  remains unproven is the desktop half: nobody has launched this executable.
- **Build state:** `dotnet build WinTune.sln -c Release` succeeds with **0 warnings and 0 errors** using the
  locally installed .NET SDK 10.0.403.
- **Published artifact:** `artifacts/publish/win-x64/WinTune.exe` — 73 MB, PE32+ x86-64 GUI, self-contained
  single-file bundle with the WindowsDesktop runtime, **built by `public-ci` on the windows-latest runner at this
  commit** (run `44995893510`, the same commit the suite ran green against). SHA-256
  `b0faa29fc7fc03c86209a42f02ce21f09506d31c6f329a5c9e7615bcd740d331`, also in `artifacts/publish/win-x64/WinTune.exe.sha256`
  and independently re-verified after download.
  `artifacts/publish/**/*.exe` to LFS: the git object is a 133-byte pointer whose OID **is** that SHA-256, so the
  pointer itself is the integrity record rather than a note beside it. A clone on a machine without git-lfs yields
  that pointer, not the binary; `git lfs install && git lfs pull` produces the 73,177,333 bytes, verified by a
  fresh clone that reproduced the hash exactly. Intermediates (`bin/`, `obj/`) stay ignored — they are regenerable,
  and `installer/output/` stays ignored because a setup binary per rebuild is precisely the history nobody can
  reclaim.
- **A draft GitHub Release holds the same three files** (`WinTune.exe`, `.sha256`, `.pdb`) as
  `build-2026-10-31-main`, for a download that needs no tooling. It is a draft, not a published release, because
  `AGENTS.md` withholds release status until the manual desktop QA passes as well as the suite; the tag avoids
  `v*` so `release.yml` is not triggered — its first execution is still an open QA item.
- **Why the LFS quota and the corpus are the same problem in disguise:** GitHub's free LFS tier is 1 GiB storage
  and 1 GiB of monthly bandwidth, so this build can be replaced a bounded number of times, not on every push.
  And because the documentation is compiled into the executable as the evidence corpus, editing a corpus file
  changes the binary and therefore its hash — which is why the three bullets above live in files that are *not*
  part of the corpus.
- **Reproducible on one machine, not across machines.** Three publishes of the same commit to three different
  output paths produced byte-identical executables, so a rebuild on one machine does not drift. The Windows CI
  build of the *same* commit produced a different binary (`a3de33c61fb8f879e133196cff47aeaa7cafe4f7d66e64b2e2a1d1ce8b456f4f`, run `41126410100`), and the informational version
  embeds the source revision, so a new commit always changes the hash. Cross-machine byte reproducibility is
  **not** claimed. The authoritative hash for a download is the `WinTune.exe.sha256` sidecar published beside it —
  by `public-ci.yml` for a run, by `release.yml` for a tag.

## How this pass was scoped

The request was a generic full-project audit covering web frontends, server APIs, authentication, mobile
responsive design, CSRF/CORS and a database server. WinTune has none of those surfaces. Their local equivalents
were audited instead:

| Generic request | What was audited here |
|---|---|
| Frontend / pages / routes | WPF views, view models, command wiring, themes |
| Backend / APIs | Services, `OperationEngine`, catalog, runbooks, CLI |
| Authentication / sessions | Not applicable — the product deliberately has no accounts. Licensing is the access boundary |
| CSRF / CORS / SSRF / IDOR | Not applicable — no network listener, no web API |
| Database | Local SQLite: parameterisation, indexes, migrations, transactions, WAL |
| Mobile / tablet responsiveness | Window resizing, multi-monitor DPI, adaptive tile layout |
| Security | UAC boundary, untrusted registry input, path safety, approval/governance gates, secret handling |

## Completed in this pass

### Phase 0 — verification harness

- Installed the .NET 10 SDK into `~/.dotnet` (no system-wide change).
- Baseline Release build succeeds. It initially failed on a broken raw-string literal in
  `tests/WinTune.Tests/ReportServiceTests.cs`; that pre-existing compile defect was fixed.
- Confirmed `dotnet test` cannot execute on Linux: the test host requires `Microsoft.WindowsDesktop.App 10.0.0`.
- `dotnet list WinTune.sln package --vulnerable --include-transitive` reports no vulnerable packages.
- Prepared `.github/workflows/public-ci.yml` (Linux compile + Windows build/test/publish on push/PR/manual) and
  `.github/workflows/release.yml` (tag-driven executable, installer and hashes). Both jobs are gated on
  `!github.event.repository.private`, so they activate only once the repository is public — which it now is;
  `public-ci` executed on 2026-10-31. The weekly bounded workflow remains the private-repo safety net.

### Phase 1 — safety, contract and security

- **Uninstall commands are validated.** New `UninstallCommandPolicy` parses registry strings, canonicalises MSI
  product codes, rejects interpreters and ambiguous paths, validates MSIX identities, and only elevates a
  machine-wide MSI addressed by product code. Vendor EXEs and per-user MSIs run with current rights.
  `ProcessRunner` now also refuses any elevated `msiexec` argument string that is not the canonical product-code
  uninstall.
- **Risk classifications corrected.** `safe-maintenance`, `battery-report`, exports, benchmark/baseline capture,
  maintenance-policy writes and deferred-work clearing are no longer labelled ReadOnly; `custom-cleanup` is
  Destructive. A catalog invariant now throws when `ReadOnly` and `Risk` disagree.
- **Approval and governance gates closed.** Approval is evaluated even when an operation has no preview, and
  `RestrictToApproved` is enforced by the engine for every entry point.
- **`reset-network` is escalation-only.** Direct `--run`, `--profile` and runbook steps are refused; the cockpit
  ladder executes every level through `OperationEngine` and shows the engine-enumerated reset preview.
- **FileSafety hardened.** `ProgramFilesX86` is protected, and deletion re-checks the file and its parent chain for
  reparse/offline attributes immediately before deleting.
- **Browser profiles can no longer be custom cleanup targets.** Edge, Chrome, Brave and Firefox profile roots
  are refused before a scan, and browser credential filenames (`Cookies`, `Login Data`, `Web Data`, `History`,
  `Bookmarks`, `places.sqlite`, `cookies.sqlite`, `logins.json`, `key4.db`) are protected by name.
- **CLI contract fixed.** Exit codes `7` (partial success) and `8` (reboot required) added; restart outranks the
  success kinds but not failures. `--license-install --json` no longer consumes the flag as the key. A WinExe
  attaches to its parent console so `--dry-run` and status output are visible.
- **Smaller defects fixed.** `Repository.SaveMachine` returns a Failed result instead of rethrowing; audit-log write
  failures are recorded and surfaced; report-save failures appear in findings and live activity.

### Phase 2 — UI/UX

- Corrected the unreadable neutral verdict pill, the misleading `LICENSE` tile, and the busy state that omitted
  every Pro command.
- Bound the previously unreachable install/remove-license and JSON-export actions, and rendered the paid-feature
  list in a new **LICENSE & PRO** tab.
- Network and Security tiles now start "not checked" and only change after a real diagnosis.
- Added dark, light and high-contrast palettes with a runtime theme toggle and a persisted preference; every
  control style now uses `DynamicResource`.
- Per-monitor DPI awareness in the manifest; window fitting after the HWND exists and on DPI changes; minimum
  window 880×480; adaptive tile wrapping; wrapping category filters; a real `GridSplitter`.
- Replaced cockpit `MessageBox` calls with a themed `IDialogService`/`WinTuneDialog`; destructive confirmations
  default to No. The native fallback remains only for the app-level crash path.
- Accessibility: live regions for operation status/result, access keys, F5 refresh, Escape cancel, names on new
  controls, keyboard-visible focus retained.
- Search for operations and history, a "show more" history limit, and a themed **LICENSE & PRO** surface.
- Close-while-busy confirmation; destructive confirmations default to No; live-feed auto-scroll only while the
  user is already at the bottom.
- Removed "live telemetry" wording from the cockpit and report; WinTune collects no telemetry.

### Phase 3 — performance

- Live activity list virtualises with recycling; history remains virtualised; search filters in memory.
- Command refresh now iterates one explicit list instead of a hand-maintained subset.
- History and startup-inventory loads record elapsed milliseconds in the local audit log.
- No performance numbers are claimed: the build has not been benchmarked on Windows in this pass.

### Phase 4 — local data layer

- Verified parameterised SQL, foreign keys, WAL, busy timeout and numbered migrations.
- Fixed the `SaveMachine` error path.
- No schema change was necessary; the history "show more" control uses the existing `LIMIT` query.

### Phase 5 — tests

New suites: `UninstallCommandPolicyTests`, `ApprovalWithoutPreviewTests`, `RiskClassificationTests`,
`ResetReachabilityTests`, `CliContractTests`, `LoggingTests`, `ThemeManagerTests`. Extended `AppLifecycleTests`,
`BaselineServiceTests`, `ProCliServiceTests`, `FileSafetyTests`, `HistoryDatabaseTests`, `MainViewModelTests` and
repaired `ReportServiceTests`.

### Phase 6 — documentation

This file, [`SECURITY_AUDIT.md`](SECURITY_AUDIT.md), and truth-updates to `AGENTS.md`, `BUGVILLA.md`,
`CONTRIBUTING.md`, `SECURITY.md`, `README.md`, `WinTune_Master_Product_Feature_Tier_Plan.md`, `plans/README.md`,
and the docs under `docs/`: `ARCHITECTURE.md`, `CLI.md`, `DEPLOYMENT.md`, `DISTRIBUTION.md`,
`END_TO_END_BUILD.md`, `FEATURE_SCOPE.md`, `FEATURE_TIERS.md`, `KNOWN_LIMITATIONS.md`, `LICENSING.md`,
`OPERATION_CATALOG.md`, `PRICING.md`, `PRIVACY.md`, `QA_MATRIX.md`, `RELEASE_NOTES.md`, `SAFETY_MODEL.md`,
`SUPPORT_RUNBOOK.md` and `USER_GUIDE.md`.

### Phase 7 — the first public CI run, and what it found

The repository was made public and `public-ci` executed for the first time: Linux compile **pass**, then a Windows
runner that built, ran **1,188 test cases**, published and hashed the artifact. 1,183 passed; five failed. Each
failure was reproduced or refuted locally before anything was changed, and the fixes are recorded as `BUG-040` to
`BUG-044`:

| Failure | What it really was |
|---|---|
| `SafetyBoundaryTests.OperationCatalog_RejectsProEntryDeclaredAsFree` | **Source.** The catalog validated risk classification before the license-tier check, so a doubly-misdeclared Pro entry threw the wrong refusal and the paywall message was unreachable. Tier check now runs first |
| `ReportServiceTests.Save_HtmlEncodesEverythingThatReachedTheReport` | **Test.** Asserted that escaped text containing `onerror=alert` must vanish (data loss, not safety), and separately asserted the *raw* `<script>` payload was present — an assertion that only passes if the injection survived |
| `JsonlLoggerTests.HostileMessagesCannotForgeOrBreakEntries` | **Test.** Demanded the forged timestamp appear nowhere in the file; the correct behaviour is that it survives escaped inside the `message` field of the entry that recorded the attempt. Now asserts the parsed structure instead |
| `ProcessRunnerElevationTests.ElevatedExecutables_IsPinnedSoAddingAToolIsADeliberateChange` | **Test.** The allowlist legitimately gained `msiexec.exe` in the uninstall hardening; the pin had not been re-pinned |
| `UserAcceptanceTests.AcceptanceRun` — "evidence refuses rather than guessing" | **Source.** `Ask("explain the quarterly revenue of the C-drive")` returned **Grounded**. The passage shared one rare word ("explain") and cleared the IDF score floor. The score answers "is this match surprising?", not "does this passage address the question?" |

The evidence fix is the one that changed product behavior: `EvidenceService` now refuses unless the closest
passage shares at least two of the question's terms or accounts for at least half of them, and the refusal names
the terms it could not account for. One-word questions stay answerable. Verified against the shipped corpus with a
30-case harness covering every question in `EvidenceTests` and `UserAcceptanceTests`, plus a new test that pins the
gate. The same corpus stopped answering `how do i make the interface look nicer`, which had matched one word —
"interface" — in a sentence about service interfaces.

## Verification evidence

| Check | Result |
|---|---|
| `dotnet build WinTune.sln -c Release` | **Pass** — 0 warnings, 0 errors |
| `dotnet publish` (self-contained win-x64 single file) | **Pass** — `WinTune.exe`, 70 MB, PE32+ x86-64; bundle signature and WindowsDesktop runtime present |
| `dotnet test WinTune.sln -c Release` on Linux | **Not executable** — test host needs `Microsoft.WindowsDesktop.App 10.0.0` |
| `dotnet test` in public CI (Windows runner) | **Pass** — run `41125512412`: 0 failed, 1,189 passed, 0 skipped. Earlier run `41115155329`: 1,183 of 1,188, five failures fixed |
| Comprehensive Linux harness (39 checks) | **Pass** — catalog/risk, preview coverage, uninstall policy, CLI refusal/exit codes, approval without preview, `RestrictToApproved`, audit-log failure, `SaveMachine`, theme cycle, browser-profile protection |
| Evidence harness (30 checks, shipped + fixture corpora) | **Pass** — every question used by `EvidenceTests`/`UserAcceptanceTests` keeps its verdict; the off-topic ones are now refused |
| Report escaping harness (real rendered HTML) | **Pass** — no live tag, escaped payload present verbatim |
| Audit-log structure harness | **Pass** — 4 entries, real timestamps, levels confined to `info`/`warn`/`error`, injection kept as data |
| Four-way concurrent-open stress (250 rounds × 4 opens, Linux) | **Pass** — 0 failures. Rules out regression, not the race: BUG-045 never reproduced off Windows |
| Repeated four-way race test on the Windows runner | **Pass** — green in `41129132056` and the four runs after it. Repeated passes at a race are evidence, not proof |
| Full Check diagnosis on a loaded runner | **Pass** — proven by run `41134030507`: `BUG-046`'s diagnosis launches no process |
| Evidence citation of the safety model | **Pass** — proven by run `41135303381`; the safety model now states the preview rule and ranks first for it (`BUG-047`) |
| CLI output sink harness (4 checks, Linux) | **Pass** — `--json` envelope captured through the instance sink parses cleanly; sinks are per instance; step lines and the `--quiet` stderr contract unchanged |
| Catalog invariant | **Pass** — 85 operations, 0 `ReadOnly`/`Risk` mismatches, 0 Destructive/Critical operations without a preview |
| Theme dictionaries | **Pass** — 29 keys in each of Dark/Light/HighContrast; 28 used; none missing |
| Themed dialogs | **Compile- and CI-tested** — headless regression test ran on Windows in CI; visual QA pending |
| Public CI/release workflows | **Active** — the repository is public, so both workflows run; `public-ci` executed the Windows suite on 2026-10-31 |
| NuGet vulnerability audit | **Pass** — no vulnerable packages |

The harnesses are not part of the repository and are not a substitute for the Windows test suite. The published
executable was **not run** on Windows in this environment; CI built and tested it on a Windows runner but did not
launch the GUI.

## Not verified / remaining

1. **The suite is green on the CI runner, which is a Windows Server image — not a desktop.** The automated suite
    runs against the same `Microsoft.WindowsDesktop.App`, but UAC consent dialogs, windowing, tray and shell
    integration are desktop behaviour and still have to be run on physical Windows 10 and Windows 11 machines.
2. **Manual QA is pending.** UAC prompt counts, real uninstall classes, reparse-point behaviour, DPI at
   100/150/200%, themes, screen-reader labels, close-while-busy and installer/MSIX behaviour are in
   `docs/QA_MATRIX.md` and have not been run on Windows in this pass.
3. **MSIX/Store packaging remains unvalidated** — see `docs/MSIX.md`.
4. **Minimum window is 880×480 DIP.** A 1366×768 display at 150% scaling now fits, but the cockpit is compact at
   that size and its visual layout has not been checked on Windows.
5. **Themed dialogs are compile- and headless-tested, not visually verified on Windows.** The only native
   `MessageBox` left is the app-level crash fallback.
6. **Localization is not implemented.** All strings remain inline English; this is a deliberate later phase.
7. **Performance is not measured on Windows.** The instrumentation is in the local log; no benchmark claim is made.
8. **`BUG-045`, `BUG-046`, `BUG-047` and `BUG-048` are closed on Windows.** Each was verified by the run that
   followed its fix, and twice over now; none of them was reproducible on Linux, which is the honest reason the
   streak matters more than any single local harness. `BUG-045` stays *open to reopening*: a race that failed once
   and passed since is less likely to bite, not proven dead, and the four-way test repeats six times rather than
   sampling once.
9. The duplicated service-status *messaging* in `RepairService` and `VerifyService` was reviewed. Both share
   `ServiceStatusQuery` and `RepairService.ServicesRunning`; the remaining differences are context-specific
   wording, and extracting them further would add indirection without changing behaviour.

## Next priorities

1. Get a green `public-ci` run, then repeat it on a Windows 10 and a Windows 11 build.
2. Run the manual QA matrix; fix every failure.
3. Validate the Store/MSIX path and the installer/uninstaller.
4. Decide whether localization is worth the next iteration.
5. Only then describe the build as runtime-verified.

## 2026-11-07 audit and remediation pass

A full audit of this tree was run (see `AUDIT_REPORT.md`, `FEATURE_GAP_ANALYSIS.md`, `SECURITY_REVIEW.md`,
`UX_REVIEW.md`, `IMPROVEMENT_ROADMAP.md`, `RELEASE_READINESS.md`). The safety engine survived it intact — every
boundary in the audit was verified in source and none was weakened. What the audit found and what was then fixed:

**Fixed — data-loss and correctness**
- **`ReportService` pruning deleted any user file sharing an extension.** The reports directory became
  selectable in Settings, and the prune on each save deleted every `.json`/`.html`/`.txt`/`.log` in it. Pointing
  the setting at a folder that already held a user's notes erased them. The prune now matches WinTune's own file
  name families only, a configured location is always a `WinTune` subdirectory created by the app, and a source
  scan fails the build on any prune that deletes by extension. The same prune had also been destroying
  `report-manifest.json`, silently breaking signed-report verification.
- **A partial one-way history import stranded the remainder of a user's history.** Rows were inserted one at a
  time behind a "the database holds any runs" guard, so an interrupted import read as a finished one. The import
  is now one transaction with a recorded resume position in the database, keyed to the file's row count so
  appended history is still picked up.
- **A SQLite integrity-check claim no code performed** was removed; `Database` now says what it actually does.

**Fixed — honesty**
- Eight services reported a failed query as a machine finding: "not running", "no failures", "~0 items", "0 bytes
  restore-point footprint". Each now distinguishes "could not be read" from "nothing found", which is the
  distinction `PowerShellJson` already made and the call sites had not.
- `VerifyService` returned `Success` when the printer queue could not be counted, and verified the component
  store with an unelevated DISM run while the repair ran it elevated. Both now report "not confirmed" rather
  than a pass that measured the wrong thing.
- Documentation claims that contradicted code were corrected: the safe-cleanup contents, thermal coverage, the
  escalation-only operation's invokability, a service name, the exit-5 meaning, and the test count.

**Fixed — was built but never reachable**
- `evidence-explain` had no way to be asked: `SetQuestion` had no production caller, so it always answered "No
  question to answer". It now has `WinTune.exe --ask "question"`, routed through the same engine path.
- The five-question operation report — named a never-gated sacred rule in `AGENTS.md` — had no caller at all.
  Every report now composes it into HTML and TXT, without a license gate and without a caller having to ask.
- `AdvancedDedupService`, `MachineProfileService.SaveTemplate`, several `FleetAggregationService` methods,
  `SupportBundleService.BuildAsync`, certificate writing, report diffing and signed-report verification remain
  unreachable. They are recorded in `FEATURE_GAP_ANALYSIS.md` rather than counted as shipped capability.

**Fixed — UI**
- Five buttons had no `AutomationProperties.Name`; all six review tabs now have access keys; the activity feed
  and the three search boxes lost their keyboard-focus indicator when their keyed styles replaced the implicit
  ones; the one literal structural colour in a view (a drop-shadow on the version text) is gone; two tiles
  (`SECURITY` and `SECURITY POSTURE`) ran the same operation and the redundant one is removed; both secondary
  windows now clamp themselves to the work area on a DPI change, which the main window already did.

**New residual, named rather than removed.** The named-pipe capture transport is opt-in and off by default. It
removes the on-disk capture file from the trusted path, but it cannot restrict which same-user process connects
to the pipe, because .NET offers no way to set a `PipeSecurity` on a named-pipe server. Closing that needs a
native `CreateNamedPipe` with an explicit SDDL, which is deliberately not added here — an unverifiable primitive
inside the elevation path is a worse risk than a documented residual. It is recorded in
`docs/KNOWN_LIMITATIONS.md` and must not become the default until it has passed the same manual QA the file
transport has.

## 2026-11-22 audit pass

A differential production-readiness and security audit re-verified the safety engine, catalog invariants,
uninstall policy, elevation boundary, scheduler, database, CLI contract, licensing and themes against the
running assembly (244 runtime checks on Linux, all passing; one deliberately-accepted case re-confirmed).
It also found what the November in-flight commits left behind, which the last audit pass did not catch because
it never ran the Windows suite:

**The head of main failed the Windows test suite.** Weekly CI run `42472361483` (2026-11-08, at `e782ae0`)
reported **9 failed / 1,262 passed / 1,271 total**. The next two scheduled runs never executed: GitHub Actions
refused to start the job with "recent account payments have failed or your spending limit needs to be increased"
(runs `42472361483`'s successors on 2026-11-15 and 2026-11-22), so `public-ci` has also been skipping on every
push since the repository went private. Nothing since 2026-11-01 has had a green Windows run. The nine failures
and their resolutions:

| Failing case | Root cause | Resolution |
|---|---|---|
| `MainViewModelTests.EveryCockpitActionHasACommand`, `UserAcceptanceTests.AcceptanceRun` (2 checks) | `SecurityPostureCommand` was declared `{ get; } = null!` and never assigned, while the SECURITY POSTURE tile referenced it; `SecurityPostureAsync` existed unwired. A cockpit tile that cannot run. | Command assigned in the constructor like its siblings |
| `MainViewModelTests.ArejectedReportsDirectoryKeepsTheSurfaceAndTheServiceInAgreement` | `SetReportsDirectory` resolved a relative path through `Path.GetFullPath` against the process working directory - which is not the cockpit's directory for a scheduled or CLI run - so the "fully qualified" check after it never fired, and the surface wiped the user's typed text on rejection | Relative and drive-relative input is refused before resolution; the surface keeps the typed text until a value is applied |
| `SettingsServiceTests.ARelativeReportsDirectoryIsRefused` | same product defect as above | fixed by the same change |
| `SettingsServiceTests.AReportsDirectoryIsCreatedWhenItDoesNotExistYet` | stale test: expected the configured folder itself, but the deliberate design (and the C1 prune guard) stores the WinTune-owned subdirectory inside it | test updated to the documented contract |
| `MainViewModelTests.ChoosingAThemeFromTheSurfaceSavesItAndMovesTheVisibleLabel` | the test used `LoadedFromFile` as its durability proof; that flag is set only by `Load()`, never by a save, so the assertion could never pass after a working save | test now proves durability the way the product does: the preference file exists and a fresh service reads the chosen theme back |
| `ReportPruneSafetyTests.ASignedManifestSurvivesALaterReportSave` | the report prune still deleted `report-manifest.json` on every save, destroying a signed bundle's verification record - the second-order defect the C1 fix was supposed to have closed | the prune recognises the manifest as an owned family but explicitly spares it |
| `HistoryImportResumabilityTests.ACompletedImportIsNotRepeatedOnTheNextStart`, `...HasItsNewEntriesImported` | stale tests: the constructor is the documented production entry point ("imported once on construction", which `ServiceContainer` relies on), so an explicit `ImportExistingFile()` after construction correctly returned 0 | tests assert the real contract: construction imports, a repeat does not duplicate, an appended entry is picked up by the next construction |

Additionally fixed in this pass: eight paid operations carried no catalog description (so `--describe` fell back
to generic wording), a `RepairEscalationService` remark claimed the network reset was "one CLI flag away" when
the CLI refuses it with exit 2, `SystemStatusService.WithPendingReboot` read the Windows registry without a
platform guard, a dead `Sanitize` method was removed from `ReportService`, and the history-import remark's
claim that the resume marker is keyed to file size/mtime was corrected - it is a plain count, which is what the
tests exercise. All fixes were re-verified at runtime on Linux (244 invariant checks plus 18 regression checks
against the rebuilt assembly, including the exact behaviours above), and the test-method count in the snapshot
was corrected to 1,099.

**The suite has now run on Windows at this commit and is green** (see below). The 2026-11-08 failures were
proven fixed by run `44995893510`; the desktop QA matrix remains the open gate.

The tracked artifact is **current as of 2026-11-22**: the repository was made public again, `public-ci` run
`44995893510` built, tested and published on the Windows runner — **0 failed, 1,271 passed, 0 skipped (1,271
total)**, the first green Windows run since 2026-11-01 and the first at any November commit — and the
CI-built executable replaced the stale one in LFS. The nine 2026-11-08 failures are closed by this run. The
billing block that stopped the 2026-11-15 and 2026-11-22 scheduled runs no longer applies: GitHub-hosted
runners are free for public repositories.

## 2026-11-30 deep-scan pass

A second full audit rebuilt and re-ran the adversarial runtime harness from scratch against the rebuilt
assembly: **496 checks, 496 passed** (catalog contract for all 85 operations, OperationEngine refusal and
governance behaviour, 41 hostile uninstall strings, elevation-plan shapes, FileSafety adversarial paths,
scheduler name/CSV parsing, settings rejection and round-trip, report escaping and prune safety, history and
migration failure-closedness, licensing fail-closed with forged/expired/tampered keys, evidence refusal and
contract reflection). Two product defects found and fixed, each in its own commit, both verified at runtime
by the harness before and after:

| Finding | Fix |
|---|---|
| `UninstallCommandPolicy.ParseMsi` extracted the product code and silently discarded the rest of the command, so `msiexec /X{GUID} /qn & whoami` was accepted. The executed plan was safe, but the policy's rule is to refuse ambiguous commands, not launder them. | The whole argument string is checked for shell metacharacters before the product code is extracted (`df0b6a3`); four hostile strings now refuse with a reason. |
| `FileSafety.CleanupEmptyDirectories` deleted empty directories on enumeration order alone — no reparse/offline re-check at the point of deletion, unlike the file path's documented check. A directory that became a reparse point after enumeration would be removed through its target. | Same fail-closed re-check applied immediately before `Directory.Delete`, skip reported through the existing `onError` channel (`db4085a`). |

Static re-scan found no interpolated SQL (the `$name` matches are SQLite named parameters), no ungated sacred
rules (every `IsUnlocked` site guards a Pro feature only), no literal structural colours in views, no `async
void` outside `AsyncRelayCommand`, and no honesty-claim regressions.

**Windows CI green at this commit**: `public-ci` run `46490792892` — **0 failed, 1,271 passed, 0 skipped**,
Build step enforcing zero warnings. The push-triggered runs for these commits were skipped because the
repository had been switched back to private; it is public again, which is why the dispatch run covers them.
The desktop QA matrix on a physical Windows machine remains the open human gate.
