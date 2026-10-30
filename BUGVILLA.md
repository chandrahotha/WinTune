# BUGVILLA.md

Defects found by the user acceptance run and by building the database and seed data set.

**Status vocabulary**

| Status | Meaning |
|---|---|
| `FIXED` | Fixed, and a test now fails if it returns |
| `FIXED (source)` | Fixed and a holding test is in the tree, but the Windows runtime verification for that entry is still pending |
| `MITIGATED` | Behaviour improved, but the underlying condition is still reachable |
| `OPEN` | Known, not yet fixed |
| `WONTFIX` | Deliberate, with the reasoning recorded |

Every `FIXED` entry names the test that holds it in place. Nothing here is marked fixed on the strength of a
code read; each was reproduced first.

---

## Severity

| Level | Meaning |
|---|---|
| **S1** | Tells the user something false about their machine, or loses recorded work |
| **S2** | A feature does not work, or fails in a way that wastes time |
| **S3** | An edge case handled incorrectly |
| **S4** | Cosmetic or internal |

---

## S1 — Tells the user something false

### BUG-001 · A machine with no crashes was reported as having an unreadable crash log
**Status: FIXED** · Found by acceptance run, `operations` area

`crash-diagnostics` reported **"The crash history could not be read"**, with an error telling the user the query
or host was at fault, on a machine with no crash records at all.

Reproduced directly:

```
Get-WinEvent -FilterHashtable @{LogName='System'; Id=1001; StartTime=(Get-Date).AddDays(30)} -EA SilentlyContinue
  -> exit code 1, stdout 0 bytes, stderr empty except PowerShell's CLIXML start-up progress
```

PowerShell writes a suppressed `NoMatchingEventsFound` error record, `-ErrorAction SilentlyContinue` discards
it, and the only remaining evidence is a non-zero exit. `ProcessResult.Success` is `ExitCode == 0`, so "nothing
matched" was read as "the query broke".

This is the most damaging inversion available to this product: a healthy machine reported as faulty, with an
error the user has no way to act on. It is the same shape as three earlier defects in this codebase - restore
points read as "none" when the query was denied, a disk with no SMART counters read as "no bad sectors", and a
redaction regex that matched nothing. The pattern keeps recurring, which is why it is now covered centrally.

**Fix.** `PowerShellJson.IsNoResults` distinguishes "nothing found" from "something broke" by requiring all three
of: non-zero exit, empty stdout, and stderr containing nothing but CLIXML progress noise. A genuinely broken
cmdlet leaves real text on stderr and still fails.

**Held by.** `CrashDiagnosticsTests.ANoMatchingEventsQueryIsEmptyRatherThanFailed`, and the acceptance check
`operations · every read-only operation runs`.

---

### BUG-002 · A machine with no hardware errors was reported as having an unreadable WHEA log
**Status: FIXED** · Found by the same acceptance run

`hardware-errors` reported **"The hardware error history could not be read"** on a machine with an empty WHEA
log. Identical cause to BUG-001, in the WHEA read path, which had its own `!result.Success` check and never
consulted the new helper. The comment in that code already said "the WHEA log is empty on most machines. That is
genuinely 'no hardware errors', not a failure" - the intent was written down and the code did not implement it.

**Fix.** The WHEA path applies the same `IsNoResults` check before treating a non-zero exit as failure.

**Held by.** The acceptance check `operations · every read-only operation runs`.

---

### BUG-003 · The acceptance harness performed a real cleanup
**Status: FIXED** · Found by the acceptance run itself

My first version of the safety check called `ExecuteAsync(cleanup-safe, null)` and expected refusal. It did not
refuse - **it ran, and reclaimed 129.1 MB of real cache.**

The engine was correct. Passing `null` for the preview means "I have consent and no preview to hand you", which
is the UI's position after the user has seen and accepted one. The harness was asking a question whose only
possible answer was "yes, run it".

This matters beyond the harness: it is the second time in this session that a test written to prove safety
would have executed the dangerous path. The first was a test that would have passed a valid approval and let a
real cleanup run. Both are now counted rather than asserted - the body of the synthetic operation increments a
counter, and the check fails unless it ran zero times.

**Fix.** The check now uses a synthetic catalog whose destructive operation has a body that only counts. No
destructive operation is executed anywhere in the acceptance run, and that is now a property of the harness
rather than a habit.

**Held by.** `EngineGovernanceTests`, which asserts body-invocation counts on every refusal path, and the
acceptance check `safety · a destructive operation that cannot enumerate its targets is refused, not run`.

---

## S2 — A feature does not work

### BUG-004 · Every repository query filtered by machine threw
**Status: FIXED** · Found by acceptance run, `repository` area

`Repository.RunsForMachine` built SQL containing `$limit` and only bound `$m`. Microsoft.Data.Sqlite refuses to
run a statement with an unbound parameter:

```
InvalidOperationException : Must add values for the following parameters: $limit
```

Any screen or report filtering history by machine would have failed on first use. It was never called before the
acceptance run because nothing used it yet - which is itself the lesson: unreached code is unverified code.

**Fix.** `$limit` is now bound.

**Held by.** `DatabaseSeedTests` and the acceptance check `repository · runs for machine`.

---

### BUG-005 · Seeding twice aborted part-way and corrupted the data
**Status: FIXED** · Found while building the seed data set

`SeedGenerator.Run` used plain `INSERT` for append-only tables, so a second run collided on the unique
`approval_grants.grant_id` and threw from inside the transaction. The result was a database containing rows from
the first run and none from the second - a state neither run described. `operation_runs`, `findings` and
`metric_samples` would have doubled.

**Fix.** `Run` refuses when any table already holds rows, naming the first one. `Reset` is a separate, explicit,
destructive operation that deletes children before parents.

**Held by.** `DatabaseSeedTests.SeedingTwiceDoesNotDuplicateRows`.

---

### BUG-006 · The seed generator produced different data on each call
**Status: FIXED** · Found by the same test

`Random` was created in the constructor and held across calls, so reusing a seeder after `Reset` produced 606
findings where a fresh one produced 625. A generator whose output depends on how many times it has been called
cannot reproduce a failure, which defeats the purpose of seeding.

**Fix.** The `Random` is recreated from the stored seed at the start of every run.

**Held by.** `DatabaseSeedTests.SeedingIsDeterministic`.

---

### BUG-007 · History could not record a run on a machine with no machine record
**Status: FIXED** · Found while building the schema

`operation_runs.machine_label` and several other columns carried foreign keys to parent tables. Two consequences,
both discovered because the seed could not be written:

- A run on a machine that had no row in `machines` was unstorable. History must record the label a run actually
  happened under, including after a machine entry is removed or when history is imported from elsewhere.
- `packages.publisher_id` referenced `publishers`. A package from an unknown publisher could not be recorded -
  and that is precisely the `UnknownPublisher` case package verification exists to report. The schema made the
  answer unrecordable.

**Fix.** Optional references are now plain nullable columns, with a comment on each explaining why there is no
foreign key. Foreign keys are retained where the parent is genuinely created first: findings to runs, checklist
items to checklists, attachments to incidents.

**Held by.** `DatabaseSeedTests` seeds both shapes; `PRAGMA foreign_key_check` is asserted empty by the
acceptance run.

---

## S3 — Edge cases handled incorrectly

### BUG-008 · `licenses.subject` was NOT NULL while the code inserted null
**Status: FIXED** · Found by the seed

`SQLite Error 19: NOT NULL constraint failed: licenses.subject`. A licence with no named subject is a normal
state.

**Fix.** The column is nullable.

---

### BUG-009 · The XAML binding check produced eight false positives
**Status: FIXED** · Found by the acceptance run

The check that verifies every `{Binding ...}` in the XAML names a real property began with a hand-written list of
ViewModel members. On its first real run it flagged `DeviceLabel`, `OsLabel`, `StatusTone` and `StatusBandLabel`
- all of which exist on `MainViewModel`. Adding those types produced four more: `Path`, `Notes`, `FormattedSize`
and `Risk`, which are properties on item types bound from `ItemControl` templates.

A check that cries wolf on its first run gets ignored within a week, which is worse than having no check. A
curated allowlist cannot win this game, because XAML binds to whatever type a template receives.

**Fix.** The known-member set is now built by reflecting every public type in the assembly. It cannot drift, and
it still catches the two failures that matter: a binding naming a property that does not exist, and one naming
a property that has since been removed.

**Held by.** The acceptance checks `screens · *.xaml bindings resolve`.

---

### BUG-010 · The acceptance run could not fail
**Status: FIXED** · Found by the acceptance run

The run recorded findings into a list and printed them, but never asserted on the list. It passed unconditionally,
which made it a report generator rather than a gate - a red finding would have stopped nothing.

**Fix.** The run asserts that no check failed, listing every failure. It now fails the build.

---

### BUG-011 · One repository failure reported as "queries did not throw"
**Status: FIXED** · Found while fixing BUG-004

All repository queries shared one `try`. The first failure produced `queries did not throw` with no method name
and no line, and cost a full debugging cycle to locate.

**Fix.** Each query is checked individually through a helper that names the method when it throws.

---

## Known, not fixed

_None. The last open defect, BUG-012, was closed in the pass recorded below._

---

## Fixed since the acceptance run

### BUG-013 · The database is written but not yet read by the product
**Status: FIXED**

The database, migrations and repositories exist and are exercised by the test suite, but the application still read
and wrote its operational history through JSONL.

`HistoryService` now writes to both, reads SQLite first and falls back to JSONL, and imports any legacy JSONL
history once. `ServiceContainer` opens `wintune.db` at composition time and hands a `Repository` to the history
service, so the shipping UI, CLI and reports read the database rather than scanning a file. JSONL is kept as a
mirror rather than removed: it is what existing installations already have, and it is what a person can read when
the database will not open.

Verified against the real application, not only against tests: four diagnostic runs and seven findings were
observed in `wintune.db` after running the shipped binary.

---

### BUG-015 · History recorded run-instance identifiers instead of operation identifiers
**Status: FIXED**

`OperationContext.Id` is unique per run (`OP-20261003-141205-<guid>`), but `OperationEngine` was passing that
value into the history writer where the catalog operation id was expected. Every row in history therefore carried a
different identifier for the same operation, so "show me every run of disk cleanup" returned nothing after the first
run, and the operation-id column in the database was useless for its only purpose.

`OperationContext` now carries both: `Id` for the run instance and `OperationId` for the catalog entry, with
`RecordedOperationId` falling back to the run id where no operation was named. The engine passes the contract's
identifier.

Found by inspecting a real database after running the app, not by a test - the tests had been asserting the
behaviour rather than the requirement.

---

### BUG-016 · Every evidence retrieval crashed reading the passage it had found
**Status: FIXED**

`LoadChunk` selected eight columns and read the ingested timestamp at ordinal 8. `System.Data.Sqlite` rejects an
ordinal past the end of the row, so every call threw `ArgumentOutOfRangeException`. The evidence engine could
ingest documents and score them, and then failed on the last step of every single query.

Found by the first retrieval test written against it.

---

### BUG-017 · Re-ingesting a document left every earlier version in the corpus
**Status: FIXED**

`Ingest` removed the document matching the same source *and* version, and nothing else. Re-ingesting a document
under a new version left both versions present and both retrievable, so the corpus held contradictory statements
about the same subject and would eventually cite the superseded text for something the current text denies.

All versions of a source are now replaced together. Version history belongs in git, not in the corpus a report
quotes from.

---

### BUG-018 · Resetting the seed database failed on the evidence tables
**Status: FIXED**

`SeedGenerator.Reset` deletes tables in reverse order so that children go before parents. The four evidence tables
had been appended in the wrong order, so reset tried to delete `evidence_documents` while its chunks still
referenced it, and the foreign key correctly refused.

Nothing caught this because the seeder creates no evidence rows - the failure could only appear once a real corpus
existed. There is now a regression test that inserts a document, a chunk and a term before resetting.

---

### BUG-019 · The corpus rewrote itself on every launch
**Status: FIXED**

`Ingest` stores the hash of the *normalised* text. The startup bootstrap compared that hash against the hash of the
*raw* embedded resource. On any document whose line endings or trailing whitespace changed under normalisation the
two disagreed, so an unchanged build deleted and rewrote all eight documents on every single launch.

The comparison now lives in `EvidenceService.IsCurrent`, next to the normalisation it depends on, so the two cannot
fall out of step again.

Found by a test asserting that bootstrapping twice changes nothing.

---

### BUG-012 · Thirteen services parsed PowerShell JSON by hand
**Status: FIXED** · Closed by the migration pass below

Each parsed a `ConvertTo-Json` result with local code that could not distinguish a broken script from an empty
result, so a failing query reported as a machine with nothing wrong. The predicted bite happened: the first one
found live was `EventDiagnosticsService`, which had the exact BUG-001 inversion on the healthy path (see
BUG-021), and `PeripheralRepairService.ReadServicesAsync` swallowed a parse failure and returned an empty list
that every caller read as "the services are not there".

All thirteen now read their output through `PowerShellJson.Read`, `PowerShellJson.Objects` or the new shared
`ServiceStatusQuery`, which serves the four services that duplicated a `Get-Service` parser in four drifting
copies. The ratchet in `PowerShellParsingTests` is pinned empty: a new hand-rolled parser fails the build on its
first compile, and the fix is to use the reader rather than to add a name to a list.

**Held by.** `PowerShellParsingTests.EveryServiceThatRunsAConvertToJsonScriptUsesACarefulReaderOrIsOnTheKnownList`
and `TheKnownListOnlyEverShrinks`, plus the BUG-021 regression tests below.

---

## S1 - Tells the user something false

### BUG-021 · A machine with no recent System errors was reported as a query failure
**Status: FIXED** · Found by code inspection while closing BUG-012

`event-diagnostics` ran `Get-WinEvent` with `-ErrorAction SilentlyContinue` and read the non-zero exit as
"could not be queried". PowerShell exits 1 with empty stdout and only CLIXML start-up noise on stderr when no
event matches the filter, so **a machine with no Error-level System events in the last three days was reported
as though its event log were broken.** This is the third instance of the BUG-001/BUG-002 inversion, in the one
service the earlier fix did not cover.

The fallback path was dishonest in the other direction too: when the output was non-empty but unparseable, the
report claimed "System event details were captured in the report" - false whenever parsing failed.

**Fix.** The diagnostic parses through `PowerShellJson.Read`, which consults `IsNoResults` first: no matching
events is the healthy answer, real stderr is still a failure, and unparseable output is reported as "errors
were detected, but their details could not be parsed" - which is true in both halves.

**Held by.** `DiagnosticsParsingTests.AHealthyMachineWithNoRecentErrorsIsNotReportedAsAQueryFailure`,
`UnparseableErrorOutputIsNeitherHealthyNorClaimedToBeCaptured`, `RealErrorEventsAreLoggedPerEventWithProviderAndId`
and `AQueryThatReallyFailsIsStillReportedAsUnavailable`.

---

### BUG-022 · The test suite wrote into the production WinTune data directory
**Status: FIXED** · Found by running the app after a test session and reading the log

`RuntimeSmokeTests` resolved `AppDataPaths` without an override, so every full-suite run appended to the real
`%LOCALAPPDATA%\WinTune\logs\wintune.jsonl`, saved its smoke reports next to the user's real ones and recorded
smoke runs in the real history. A developer reading the log could no longer tell test entries from the
machine's own, which is the audit trail the product promises to keep trustworthy.

**Fix.** Both smoke tests now build their services against a temp root and delete it afterwards. The pipeline
they run is still the real one on the real machine; only where it writes changed. Verified directly: after a
full test run, the production log's last-write time is unchanged.

**Held by.** The smoke tests themselves assert the log, reports and history exist under the temp root, and any
future use of the real root is a visible regression in the log's timestamp.

---

### BUG-023 · A headless run without --json printed no outcome on the console
**Status: FIXED** · Found while smoke-testing the CLI after the BUG-012 migration

`WinTune.exe --run <id>` and `--profile` without `--json` printed only their stderr progress lines
("running profile … 0 failed, 0 skipped"). The findings - the entire answer the operations produced - were
invisible unless the caller knew to ask for `--json` or to open the report file. The exit code carried the
verdict, but a person running the tool saw nothing about what was found.

`LicenseStatus` already carries this fix with a comment explaining the same silence was unacceptable there;
the run paths had not been given it.

**Fix.** Without `--json` and without `--quiet`, a run now prints each step's name, state label and summary
to stdout, followed by its findings and the next action when there is one. `--quiet` still suppresses it, and
`--json` remains the machine-readable contract.

**Held by.** `HeadlessExecutionTests.ExecuteAsync_ARunWithoutJsonStillPrintsTheOutcomeToTheConsole`.

---

### BUG-024 · The build support table carried wrong and invented dates
**Status: FIXED** · Found by the product-readiness audit, verified against Microsoft's published lifecycle

The support table told users things Microsoft never said:

- **Windows 10 21H2 was coded as supported until 2024-06-13. Microsoft retired it on 2023-06-14** - a
  Windows 10 21H2 user was told their machine still received security updates for a year after it stopped.
- A **Windows 10 "23H2"** entry existed with an invented end date. Windows 10 ended at 22H2; the date
  appears to have been copied from Windows 11 23H2.
- **Windows 11 26H1 was coded to end 2028-10-10.** Microsoft's published end date is 2028-03-15 - seven
  months of invented support.
- Windows 11 **26H2**, shipped 2026-09-29 and in the published lifecycle table, was absent, so a
  brand-new machine read as "unknown".

Every date was verified against `learn.microsoft.com` Home and Pro lifecycle pages (page updated
2026-09-29) and follows the table's existing convention: the published Pacific-time end date minus one
day, so a build is never reported as supported on the day its support actually ends.

**Held by.** `DiagnosticsParsingTests.Support_Windows10_21H2EndedIn2023NotIn2024`,
`Support_Windows10HasNoVersionsAfter22H2`, `Support_Windows11_26H1EndsInMarch2028AsPublished`,
`Support_Windows11_26H2IsInTheTable`.

---

### BUG-025 · Every elevated script emitted markers carrying another product's name
**Status: FIXED** · Found by the product-readiness audit

`MarkerReader.Prefix` was `WINKKIT-`, so every batched elevated script (network repair, drive
optimization, service restarts, printer repair) wrote progress markers carrying a misspelled previous
product's name into the operation log, and the log lines a user reads while approving a UAC prompt carried
it too. The scripts and the readers were consistent with each other, which is why nothing ever failed -
but the wrong-but-consistent prefix is exactly the shape that survives every test, because the elevated
paths are never executed unattended (see BUG-014).

The prefix is now `WINTUNE-`, and the script ↔ reader contract is pinned by a round-trip test that would
have caught a real mismatch: every script builder is asserted against the exact marker constant its
service parses with, so a future edit that breaks the pairing fails the build instead of failing on a
user's machine under elevation.

**Held by.** `MarkerReaderTests.EveryElevatedScriptEmitsExactlyTheMarkersItsReaderParses` and
`TheMarkerPrefixCarriesThisProductsName`.

---

### BUG-026 · Launching twice against a fresh database crashed the second instance
**Status: FIXED** · Found by writing the concurrency proof the audit asked for

`Database.Open` set the WAL journal mode **before** setting `busy_timeout`, and the journal-mode change
needs the write lock. With no wait budget, a second WinTune process opening the same never-before-opened
database — a double launch of a first run, or a scheduled task starting while the cockpit opens — failed
its first statement immediately. Reproduced directly by four concurrent opens of a fresh file; the failure
surfaced as an `ArgumentOutOfRangeException` out of the SQLite provider rather than a readable lock
error, which is why it would have been a support ticket instead of a diagnosis.

**Fix.** The busy timeout is now the first statement after `Open`, so it is the budget every later
statement - including the journal-mode change - runs under.

**Held by.** `DatabaseSeedTests.OpeningTheSameDatabaseConcurrentlyIsSafe`, which opens the same fresh
database from four tasks on every test run.

---

### BUG-020 · Every operation that writes without needing rollback claimed it "only reads state"
**Status: FIXED**

`ReversibilityStatement` was keyed on `RollbackSupport` alone, and `NotApplicable` rendered as *"This operation
only reads state, so there is nothing to undo."* That is the correct sentence for a diagnosis and a false one for
anything that writes a report, an export, a baseline or a certificate - none of which need a rollback, and all of
which create a file.

A user running `WinTune.exe --describe evidence-explain` was told the operation reads state and does nothing,
immediately before it wrote a report.

The statement now considers risk as well as rollback support, and a test asserts the property across the whole
catalog rather than on one operation: no operation whose risk is above `ReadOnly` may describe itself as only
reading.

---

## 2026-10-30 production-hardening pass

**Status note.** `FIXED` means the fix and its holding test are in the tree. The full suite has **not** been
executed on Windows after this pass (the Linux host cannot run the `net10.0-windows` test host). See
`PROJECT_STATUS.md` for the compile-only evidence and the Windows checklist.

### BUG-027 · Elevated uninstall ran raw registry commands
**Status: FIXED** · S1 · `UninstallCommandPolicyTests`, updated `AppLifecycleTests`

`ServiceContainer.UninstallAsync` passed the registry's uninstall string to `PowerShellRunner` with
`runAsAdmin: true`. Because PowerShell was invoked with `-EncodedCommand`, the elevated-executable allowlist and
metacharacter guard never saw the command. An HKCU key could execute arbitrary code with administrator rights.
The fix parses and canonicalises the command, elevates only a machine-wide product-code MSI, and runs vendor EXEs
with current rights.

### BUG-028 · State-changing operations were declared read-only
**Status: FIXED** · S1 · `RiskClassificationTests`, `OperationContractTests`

`safe-maintenance`, `custom-cleanup`, policy writes, exports and capture operations carried `Risk = ReadOnly`, so
the engine skipped preview/verification and `--list-ops` said they only read state. `Describe()` also reported
service-registered previews as absent. Risks corrected; a catalog invariant refuses `ReadOnly`/`Risk` drift; the
descriptor now resolves the contract registry.

### BUG-029 · Approval failed open without a preview
**Status: FIXED** · S1 · `ApprovalWithoutPreviewTests`

The second-approval/prohibited gate was nested inside "a preview exists", and `RestrictToApproved` was never
consulted by the engine. Approval now runs for every operation, and the engine enforces the approved-only list
for every entry point.

### BUG-030 · A system reset was directly invokable
**Status: FIXED** · S1 · `ResetReachabilityTests`, `CockpitContractTests`

`IsDirectlyInvokable` had no caller. `--run reset-network` and runbook steps could reach the critical reset
without a diagnosis, and the cockpit ladder called services directly. Direct automation is refused; the ladder
executes through the engine and shows the reset preview.

### BUG-031 · Filesystem protection gaps
**Status: FIXED** (protected root) · **MITIGATED** (residual TOCTOU) · S2 · `FileSafetyTests`

`ProgramFilesX86` was missing from `ProtectedRoots`. Deletion now re-checks the file and its parent chain for
reparse/offline attributes immediately before each delete, failing closed. A same-user swap after the cached
parent verification remains possible and is documented.

### BUG-032 · CLI success for partial or reboot-pending runs
**Status: FIXED** · S2 · `CliContractTests`, `ProCliServiceTests`

Partial success and reboot-pending results mapped to exit 0. Codes 7 and 8 are now returned, a rollback maps to
failure, and a failure still outranks a pending restart. `--license-install --json` no longer consumes the flag
as a key, and a WinExe attaches to its parent console.

### BUG-033 · `SaveMachine` rethrew instead of returning a failure
**Status: FIXED** · S2 · `HistoryDatabaseTests`

The catch block called a local function that threw, so a database fault escaped as an unhandled exception. It now
records a finding and returns `Failed`.

### BUG-034 · Errors and unverified health were invisible
**Status: FIXED** · S1 · `LoggingTests`, `MainViewModelTests`

Command faults reached only the log; report-save failures went to an unbound collection; Network and Security
tiles asserted "online"/"active" before checking; the audit logger swallowed write failures. All four now
surface visibly, and the tiles start "not checked".

### BUG-035 · Cockpit command wiring
**Status: FIXED** · S2 · `MainViewModelTests`

The neutral verdict pill had no foreground; `RaiseAllCommands` omitted every Pro command; install/remove-license
and JSON-export commands were unbound; the LICENSE tile promised actions it did not run. All are fixed, and the
paid feature list is rendered in a LICENSE & PRO tab.

### BUG-036 · The test project did not compile
**Status: FIXED** · S2 · build

`ReportServiceTests.cs` contained an unterminated raw-string literal at the quote-escaping assertion. Repaired to
assert `&quot;`.

### BUG-037 · Window sizing and DPI
**Status: FIXED (source)** · S2 · manual QA pending

The window fitted itself before an HWND existed, failed to re-fit on DPI changes, and used a fixed three-column
grid. It now fits on `SourceInitialized` and `DpiChanged`, declares PerMonitorV2, wraps tiles and filters, and
supports a real splitter. The minimum is 880×480; a 1366×768 display at 150% now fits, though the compact layout
still needs Windows visual QA.

### BUG-038 · No theme, no accessibility surface
**Status: FIXED (source)** · S3 · `ThemeManagerTests`, manual QA pending

Dark-only styling with ad-hoc colours, no high-contrast path, no live regions or shortcuts. Added Dark/Light/High
Contrast dictionaries, a persisted theme toggle, live regions, F5/Escape and access keys. Rendering has not been
verified on Windows in this pass.

### BUG-039 · A browser profile could be registered as a custom cleanup target
**Status: FIXED (source)** · S1 · `FileSafetyTests`

`CustomCleanupService.RefuseReason` refused user-profile roots, drive roots and protected folders, but it did not
recognise a browser profile. A custom target could name Chrome/Edge `User Data` or a Firefox profile and delete
credentials, cookies, sessions and history — contradicting the safety model's promise.

`FileSafety.IsBrowserProfilePath` now recognises Edge, Chrome, Brave and Firefox profile roots, and
`CustomCleanupService` refuses them before an existence check. Browser credential file names (`Cookies`,
`Login Data`, `Web Data`, `History`, `Bookmarks`, `places.sqlite`, `cookies.sqlite`, `logins.json`, `key4.db`)
are also protected by name. The dedicated BROWSER operation still targets cache subdirectories only.

---

## 2026-10-31 — the first CI run that actually executed the suite

Run `41115155329` on the public repository: the Linux compile job passed and the Windows job built, **ran 1,188
test cases** and published. 1,183 passed, five failed. Four of the five were defects in the tests, and one was a
defect in the product that only a real corpus could show. Every one of them was worth the runner minutes.

### BUG-040 · The license-gate refusal was unreachable behind a classification check
**Status: FIXED (source)** · S2 · `SafetyBoundaryTests.OperationCatalog_RejectsProEntryDeclaredAsFree`

`OperationCatalog.WithProOperations` validated `ReadOnly`/`Risk` *before* the tier check. An entry that was both
declared at a free tier and misclassified therefore threw the classification error and never reached the message
that documents the paywall refusal. Order is not cosmetic in a guard: the tier check is the one that stops
automation bypassing licensing, so it runs first now.

### BUG-041 · The pinned elevation allowlist had not been re-pinned when `msiexec.exe` joined it
**Status: FIXED (test)** · S3 · `ProcessRunnerElevationTests`

The uninstall hardening added `msiexec.exe` to `ProcessRunner.ElevatedExecutables` — with a second guard that only
accepts the canonical `msiexec.exe /x {GUID} /qn /norestart` shape. The test whose whole job is to make adding an
elevable tool a deliberate, reviewed change still listed seven entries and failed on the eighth. The pin now lists
eight. The allowlist itself did not move.

### BUG-042 · The report test asserted data loss, and its positive assertion demanded live markup
**Status: FIXED (test)** · S2 · `ReportServiceTests.Save_HtmlEncodesEverythingThatReachedTheReport`

`Assert.DoesNotContain("onerror=alert")` can never pass, and should not: escaping
`<img src=x onerror=alert(2)>` leaves those words as inert text, which is exactly what an audit record owes the
reader. The same test then asserted that the *raw* `<script>alert(4)</script>` **was** present — an assertion that
only passes if the injection survived. It had gone unnoticed because the earlier assertion aborted the test first,
so the contradictory one never ran. Both now state the real contract: no live tag anywhere, and the payload
present in escaped form (`&lt;script&gt;alert(4)&lt;/script&gt;`, `&lt;img src=x onerror=alert(2)&gt;`,
`&lt;iframe src=javascript:alert(5)&gt;&lt;/iframe&gt;`, `&amp; &quot;quotes&quot;`). Confirmed by rendering the
same hostile result on Linux and reading the file the product wrote.

### BUG-043 · The audit-log test punished the log for logging
**Status: FIXED (test)** · S2 · `JsonlLoggerTests.HostileMessagesCannotForgeOrBreakEntries`

The test demanded that the string `2099-01-01` appear nowhere in the file. It does appear — escaped, inside the
`message` field of the entry that recorded the attempt, which is the correct outcome: a trail that silently drops
what it was told to write is a worse trail. The assertion is now structural, which is what it should have been
from the start: four physical lines, four parseable entries, every top-level `timestamp` real and free of the
forged value, every `level` one of `info`/`warn`/`error`, and the injection preserved verbatim *as data*.

### BUG-044 · The evidence engine answered a question it had no evidence for
**Status: FIXED (source)** · S2 · `EvidenceTests.OneSharedWordIsRefusedEvenWhenThatWordIsRare`, `UserAcceptanceTests`

`Ask("explain the quarterly revenue of the C-drive")` returned **Grounded** with three quotations. The corpus
contains no "quarterly" and no "revenue"; the winning passage shared exactly one word with the question —
"explain" — and cleared the score floor because that word is rare here. The IDF gate answers "is this match
surprising?", which is not the question the product promises to answer. The question it promises to answer is "does
this passage actually address what was asked?", and nothing in the code asked it.

`EvidenceService` now refuses unless the closest passage shares at least two of the terms asked, or accounts for at
least half of them (`MinimumMatchedTerms`, `MinimumCoverage`), and the refusal names the terms it could not
account for. A one-word question stays answerable — one word is full coverage, and refusing it would withhold
evidence the corpus genuinely holds. In the same corpus, `how do i make the interface look nicer` also stopped
being answered; it had matched the single word "interface" in a sentence about service interfaces. Precision over
recall is the correct trade for a feature whose promise is "quotations, never guesses".

### BUG-045 · Concurrent first-open crashed inside the SQLite provider
**Status: FIXED (source)** · S1 · `DatabaseSeedTests`

`DatabaseSeedTests.OpeningTheSameDatabaseConcurrentlyIsSafe` — four threads opening the same file, the shape of a
user double-launching WinTune or a scheduled run starting while the cockpit is open — threw
`System.ArgumentOutOfRangeException` from `SqliteConnection.Open` → `SqliteCommand.PrepareAndEnumerateStatements`,
before any WinTune statement had run. It is intermittent by nature: it failed the weekly run `39750762518`, passed
CI runs `41125512412` and `41126410100`, and failed `41127511351`. Two green runs proved nothing, which is the whole
reason this is recorded rather than shrugged at.

The configuration was the hazard, not the DDL. The connection asked for `Cache=Shared` and left pooling enabled.
Shared cache puts table-level locks in play that `busy_timeout` **does not wait on** — so the comment claiming the
timeout "covers the writer lock" was describing a lock the mode bypassed — and pooling hands the same provider
state to several threads at once, which is where statement preparation went off its own index range. The WAL
switch is itself a write, so the very first statement after open is where two processes meet.

`Database.Open` now requests `Cache=Private` and `Pooling=False`, and wraps the open in a bounded retry
(`OpenWithRetry`, 4 attempts with a short backoff) that rethrows with the database path in the message rather than
as a bare provider exception. Private cache means concurrency is arbitrated by file-level locking plus the busy
timeout, which is what the timeout was always supposed to arbitrate. Pooling bought nothing: one process holds one
long-lived connection.

The race did not reproduce on Linux in 250 rounds of four-way opens, so it is not locally verifiable and the claim
is deliberately narrow: the shared-state hazard is removed and the startup path is tolerant of a transient failure.
The test now repeats the four-way open six times instead of once, and pins the configuration. Run `41129132056`
passed all of it on a Windows runner - one pass, which is evidence and not proof; a recurrence reopens this entry
rather than re-running the badge.
(`TheOpenConnectionIsConfiguredSoConcurrentOpensCannotShareProviderState`) so changing either mode back is a
reviewed decision, not a silent edit.

### BUG-046 · The most-used diagnosis could be killed by a cold PowerShell start
**Status: FIXED (source)** · S2 · `RuntimeSmokeTests`, `HealthServiceTests`

`41132607089` failed `RuntimeSmokeTests.FullCheck_RunsRealDiagnosePipeline_OnThisMachine` with
`System.TimeoutException : powershell.exe timed out`, thrown from `ProcessRunner.RunAsync` through
`SystemHealthService.DiagnoseAsync` into `MaintenanceService.FullCheckAsync`. Not the concurrency race - a different
defect, found by the run that this file's "every run since the fix is green" sentence had just claimed.

The pending-restart check asked PowerShell whether two machine-wide registry keys exist:

```powershell
$cbs = Test-Path 'HKLM:\...\Component Based Servicing\RebootPending'
$wu  = Test-Path 'HKLM:\...\Auto Update\RebootRequired'
```

with a 15-second budget. The query costs microseconds; the budget is spent booting a shell, and on a loaded or
single-core machine - including the CI runner, which is the machine that proved it - the shell can take longer than
the whole allowance. On a user's machine the same race between "how fast is PowerShell today" and "15 seconds" ends
one of two ways: Full Check fails, or the probe is skipped and the report says "Could not query the pending-restart
state" without ever saying that a timeout was the reason.

`SystemHealthService` now reads both keys itself, which needs no elevation, launches no process and has nothing to
time out. It also says more than it did: which key reported pending ("component servicing", "Windows Update" or
both), and it separates "nothing is pending" from "I could not tell", which the old boolean collapsed into one
answer. The `PowerShellRunner` dependency is gone from the type entirely rather than left unused, and
`HealthServiceTests.TheHealthDiagnosisHoldsNoProcessLaunchDependency` pins that, so a launch cannot creep back onto
this path.

Widening the timeout to 60 seconds was the alternative and is wrong: the budget was never the problem, and a bigger
number only makes the failure rarer and still machine-dependent. This is the "prefer Windows APIs over shelling
out" constraint in AGENTS.md, violated in a place that mattered.

Verified: the solution builds with 0 warnings; the structural pin was checked against the compiled type on Linux;
the registry path itself cannot be exercised off Windows, so the smoke test's next Windows run is what proves the
behaviour, and that run is named in `PROJECT_STATUS.md` rather than assumed.

### BUG-047 · The safety model did not contain the safety rule it was being asked about
**Status: FIXED (source + documentation)** · S2 · `EvidenceTests.TheProductCanExplainItsOwnSafetyRulesFromItsOwnDocumentation`

Run `41134030507` — the run that proved BUG-046 — failed one case instead: asking the shipped corpus "what does a
destructive operation do before it runs" returned three citations, and `docs/SAFETY_MODEL.md` was not among them.
The test's name is the promise, and the promise was broken: the product could not point at its own safety model
when asked about the rule the safety model exists to state.

Two causes, both real, and neither of them the test:

1. **Ties were broken alphabetically.** Five passages scored exactly 0.699, and `ThenBy(r => r.Chunk.Source)`
   decided that `ARCHITECTURE.md` and `CLI.md` were the answers rather than `SAFETY_MODEL.md`, because of their
   file names. An ordering that is not a ranking was being used as one. `EvidenceService.Score` now breaks a tie by
   which passage matched the *rarer* term — the one that identifies the subject asked about — with the source name
   left as the final deterministic fallback only.
2. **The safety model's principles listed five items and omitted the preview rule.** `OperationEngine` treats
   "mandatory preview above `Safe`" as a contract, AGENTS.md calls it part of the operation contract, and
   `docs/SAFETY_MODEL.md` §1 never said it. The document that owns the promise did not contain the words a user
   would ask with, so no amount of ranking could surface it. §1 now carries **Preview Before Write** as a principle,
   naming the Destructive and Critical classes and stating that an operation which cannot show its preview is
   refused rather than run.

The test was not edited to accommodate the failure. With both causes addressed the same question now scores
1.000 against `SAFETY_MODEL.md` §1 and that passage is the top citation, and seven of eight safety-shaped questions
(`which files are immune from deletion`, `why is a preview mandatory above safe risk`, `what does least privilege
mean for wintune`, …) cite the safety model first. Measured on Linux against the shipped corpus before pushing: this
class of failure is now checked locally, in a mirror of the assertion, rather than discovered by a runner.

Note what this entry is *not*: the earlier corpus edits did not break a working product. They exposed a promise that
had been kept by accident of file-name ordering.

### BUG-048 · A test captured the CLI by hijacking the process console, and caught another test's output
**Status: FIXED (source + test)** · S2 · `HeadlessExecutionTests`

Run `41135303381` failed one case - and it was neither the race (`BUG-045`), nor the PowerShell timeout
(`BUG-046`), nor the evidence citation (`BUG-047`, whose fix this run in fact proved). It was
`ExecuteAsync_JsonModeEmitsAParsableEnvelope` dying with

```
System.Text.Json.JsonReaderException : 'O' is an invalid start of a value. LineNumber: 0
```

The test asserted that `--json` writes one parsable envelope to stdout. To read stdout it replaced the process-wide
console - `Console.SetOut(captured)` - while xUnit runs test classes **in parallel, in the same process**. The
captured buffer therefore belonged to the process, not to the test: whatever text reached the console while it was
swallowed was "its" output. `O` is not a character a JSON envelope can begin with, and it is not what this test's
own run writes, so the first line belonged to something else running at the same moment. The only library code that
writes to stdout is the CLI - step lines, findings, dry-run consent text - so the culprit was another test driving
the CLI concurrently. The buffer was contaminated before the product did anything wrong.

The real defect is one level down: the CLI wrote to `Console.Out` and `Console.Error` directly, so a caller that
wanted to capture a run had no way to ask for it and had to seize global state instead. That is not only a test
problem - it is why a scheduled run and a cockpit session share an output channel they cannot separate.

`ProCliService` now owns `StandardOut` and `StandardError`, defaulting to the console, and every write goes through
them. The two capturing tests set the sink on their own instance and never touch the process console; a second CLI
instance cannot be affected by the first one's sink. The `--quiet` contract is unchanged - progress still goes to
stderr, the audit log, history and reports still happen - and the app entry point's behaviour is unchanged, because
the default sink is the console it already wrote to.

Verified locally, off Windows, with a four-check CLI harness: the JSON envelope captured through the sink parses and
carries the expected `profile`/`steps`/`exitCode`, no stray text precedes it, the two instances' sinks are
independent, and the human-readable step lines still arrive. The interference itself was only visible under parallel
execution, so the proof this time is the next Windows run rather than a local pass.

---

## Withdrawn claims

### CLM-002 · "A single-file bundle embeds build-time values, so hashes differ per build"
**Status: WITHDRAWN (replaced by measurement)**

Written on 2026-10-31 to explain why the locally published executable and the CI-published executable of the same
commit have different SHA-256 hashes. The *observation* is real; the *reason* was assumed rather than tested, and
testing it contradicts it. Three publishes of one commit to three different output paths on this machine produced
byte-identical executables, so nothing unpredictable is injected per build here. What actually differs is the
machine and toolchain (Linux cross-publish vs a Windows runner), plus the fact that the informational version embeds
the source revision — `.0.1.0+<full commit sha>` is present in the shipped metadata — so a new commit changes the
binary by design.

Withdrawn because a claim about reproducibility that has not been measured is exactly the kind of decoration this
project argues against. The replacement wording in `PROJECT_STATUS.md` and `docs/KNOWN_LIMITATIONS.md` states what
was observed, which is narrower: reproducible on a machine, not claimed across machines, and the sidecar published
beside a download is the hash that describes it.


### CLM-001 · "Windows PowerShell 5.1 emits malformed JSON on large payloads"
**Status: WITHDRAWN**

Tested directly instead of being worked around. Arrays to 20,000 items - 1.9 MB of JSON - and single strings to
60 KB all round-tripped intact, with escaping correct throughout.

The claim has been removed from `PowerShellJson`'s remarks, because a documented phantom defect is worse than no
note: it justifies permanent workarounds nobody can test and trains readers to discount the surrounding comments,
which is where BUG-001 was hiding.

**Sweep, closed later.** Four more instances of the withdrawn claim were found asserting it as fact after the
original withdrawal - the `PowerShellTable` remarks, two comments in `CrashDiagnosticsService`, and the rationale
comments on two tests. All were reworded to the honest one: the Base64 table format is a robustness choice
(there is no escaping to get wrong at any payload size), not a workaround for a reproducible encoder defect.
The tests themselves were kept; only their false rationale changed.

---

## Deliberate

### BUG-014 · Destructive and elevated operations are never executed
**Status: WONTFIX**

The acceptance run enumerates them, verifies they declare their privilege, and verifies refusal where refusal is
due - but never runs one. An acceptance run that empties the Recycle Bin, resets the network stack or uninstalls
software is not something to execute unattended, and BUG-003 is the proof of what that costs.

Verified by test and by this document: 21 state-changing operations declared, zero executed.

---

## Run history

| Run | Checks | Failed | Notes |
|---|---|---|---|
| 1 | 4 | 1 | Harness reused a seeded database and aborted |
| 2 | 154 | 4 | BUG-001, BUG-002, BUG-004, BUG-009 |
| 3 | 163 | 4 | BUG-001 and BUG-002 fixed; BUG-004 localised; BUG-009 partially fixed |
| 4 | 164 | 1 | Only BUG-009 remained |
| 5 | 164 | 0 | Clean |
| 6 | 172 | 0 | Evidence engine added: corpus, retrieval, citations, integrity, offline and safety-boundary checks. Five new defects found and fixed (BUG-016 to BUG-020) before any of it was merged |
| 7 | 172 | 0 | BUG-012 closed: all thirteen hand-rolled PowerShell-JSON parsers migrated to the careful readers, ratchet pinned empty. BUG-021 (the third healthy-machine-as-broken inversion, live in event-diagnostics), BUG-022 (test suite writing to the production data directory) and BUG-023 (headless runs printing no outcome without --json) found and fixed. Four leftover instances of the withdrawn CLM-001 claim reworded |
| 8 | 172 | 0 | Product-readiness audit pass. BUG-024 (support table carrying wrong and invented lifecycle dates, verified against Microsoft's published tables), BUG-025 (WINKKIT marker prefix from a previous product, plus the script↔reader round-trip guard), BUG-026 (concurrent first-open database race) found and fixed. CI set to a strict 4-runs-per-month schedule |
| 9 | 1,188 | 5 | **First public CI run on a Windows runner (2026-10-31).** The suite executed for the first time in the product's history: 1,183 passed, 5 failed. BUG-040 to BUG-044 found - four over-strict or self-contradicting test assertions, and one real evidence-engine defect (BUG-044) that answered a question it had no evidence for |
| 10 | 1,189 | 0 | **Green.** Run `41125512412`: Linux compile, Windows build, `Failed: 0, Passed: 1189`, publish and SHA-256 sidecar. BUG-040 to BUG-044 confirmed fixed on a Windows runner, not only on Linux. The runner is a Windows Server image and never launches the GUI, so the desktop half of `QA_MATRIX.md` is still open |
| 11 | 1,189 | 1 | Run `41127511351`: the concurrency race in `DatabaseSeedTests.OpeningTheSameDatabaseConcurrentlyIsSafe` (BUG-045) won. Two green runs had not retired it, exactly as the status note said. Fixed by removing shared cache and pooling, adding a bounded open retry, and repeating the race instead of sampling it once |
| 12 | 1,190 | 0 | Run `41129132056`: green, and the first run to include the repeated four-way race and the configuration pin from BUG-045. One clean pass at a race is evidence, not proof - a recurrence reopens the entry rather than re-running the badge |
| 13 | 1,190 | 0 | Run `41129973736`: green again, with the same six-round race and configuration pin. Two passes at a race that has already won once is a weaker claim than "fixed", so BUG-045 stays open to reopening |
| 14 | 1,190 | 0 | Run `41130824499`: third consecutive green with the BUG-045 race test repeating six times. The three runs published three different artifact hashes across commits that changed only non-corpus documents - the embedded source revision, observed |
| 15 | 1,190 | 0 | Run `41131439903`: green, the fourth since BUG-045. Recorded to keep the count in `PROJECT_STATUS.md` honest rather than to convert the race entry to closed - a intermittent failure earns a status change only from a recurrence check, not from a streak |
| 16 | 1,190 | 0 | Run `41132211274`: green, fifth since BUG-045. The streak is tracked as "every run since the fix", not as a count, so the entry does not go stale on the next push - and not as evidence that BUG-045 is closed |
| 17 | 1,190 | 1 | Run `41132607089`: a *different* case failed - `RuntimeSmokeTests.FullCheck_RunsRealDiagnosePipeline_OnThisMachine` with `powershell.exe timed out`, i.e. `BUG-046`, not the `BUG-045` race, which stayed green for five runs. Fixed by removing the launch; the proof is the next Windows run, and this file names it rather than assuming it |
| 18 | 1,191 | 1 | Run `41134030507`: `BUG-046` proven fixed - Full Check's smoke test passed with no PowerShell launch - and one different case failed, `BUG-047`: the safety model was not cited for a question about the safety model's own rule, because ties were broken by file name and because that rule was never written in the safety model at all |
| 19 | 1,191 | 1 | Run `41135303381`: `BUG-047` proven fixed on Windows, and one different case failed, `BUG-048`: a test captured the CLI by replacing the process console, so it read another test's output instead of the envelope |
| 20 | 1,191 | 0 | Run `41136333755`: **green** - the first run carrying `BUG-040` through `BUG-048` together, closed on a Windows runner rather than inferred from a Linux harness. Six runs, six distinct real causes, none of them a flaky runner and none found by a build succeeding. Still unexecuted: the desktop half of `QA_MATRIX.md`, and launching the published executable at all |
| 21 | 1,191 | 0 | Run `41136931246`: green again on a documentation-only commit, so the green state is reproducible rather than a one-off |
| 22 | 1,191 | 0 | Run `41137585516`: green. Three in a row, so the green state is a property of the tree rather than a lucky run |

At the time of run 8: 1,110 tests, 0 failures, verified on repeated runs. Run 9 executed 1,188 cases across
1,040 test methods on a Windows Server runner and reported five failures. Run 10 executed 1,189 cases across 1,041
methods and reported none, which closes BUG-040 to BUG-044 as verified on Windows rather than only cross-compiled.
The concurrency race in `DatabaseSeedTests.OpeningTheSameDatabaseConcurrentlyIsSafe` has not recurred in either run;
it stays open, because two clean runs of a race prove nothing.
