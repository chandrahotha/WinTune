# Security Audit — 2026-10-30

**Code history:** hardening commit `899e7ec` plus subsequent safety, UI and documentation commits. This audit
describes the combined tree. **Documentation sync:** 2026-10-31. The Windows test suite and manual QA are still
pending.

## Scope and threat model

WinTune is a local-first WPF application on Windows 10/11. It has **no network listener, no web API, no user
accounts and no cloud dependency**. The relevant trust boundaries are:

1. **The UAC boundary.** The cockpit runs as `asInvoker`. Elevated work is launched through `ProcessRunner`,
   which permits a fixed allowlist of Windows binaries and refuses shell metacharacters and line breaks.
2. **Untrusted registry input.** The uninstall registry under HKCU is writable by the user. Any command derived
   from it is untrusted, even when it looks like an MSI.
3. **The local filesystem.** Cleanup deletes files under an explicit approved-root allowlist, with reparse-point
   checks and protected-root checks.
4. **The local audit/history store.** SQLite and JSONL files under `%LOCALAPPDATA%\WinTune`.
5. **The licensing boundary.** `ProLicensingService` verifies edition keys with an HMAC. It is tamper-resistant,
   not tamper-proof: the signing secret ships in the binary. This is documented rather than implied.

Not applicable: CSRF, CORS, SSRF, IDOR, session hijacking, brute-force login, role-based account authorization,
insecure file uploads, and server-side request forgery. There is no web surface and no account system. SQLite is
local, and every statement is parameterised.

## Findings and fixes

| # | Finding | Severity | Status |
|---|---------|----------|--------|
| A1 | Elevated uninstall executed raw registry commands through PowerShell | **Critical** | Fixed |
| A2 | State-changing operations were classified `ReadOnly`, bypassing preview/verification | **High** | Fixed |
| A3 | Approval policy failed open when an operation had no preview; `RestrictToApproved` was unenforced | **High** | Fixed |
| A4 | `reset-network` was directly invokable despite being escalation-only | **High** | Fixed |
| A5 | `ProgramFilesX86` was not a protected root; delete had a reparse TOCTOU | **Medium** | Fixed / mitigated |
| A6 | CLI could report success for partial/reboot-pending runs | **Medium** | Fixed |
| A7 | `--license-install --json` consumed the flag as the key | **Low** | Fixed |
| A8 | WinExe headless output could be discarded | **Low** | Fixed |
| A9 | Report/audit failures could be invisible; status tiles claimed unverified health | **Medium** | Fixed |
| A10 | A broken test literal prevented the test project from compiling | **Medium** | Fixed |
| A11 | A browser profile could be registered as a custom cleanup target | **High** | Fixed |

### A1 — Elevated uninstall ran arbitrary registry commands

**Before.** `AppLifecycleService.SelectCommand` returned the registry's `UninstallString`/`QuietUninstallString`
verbatim, and `ServiceContainer.UninstallAsync` passed it to `PowerShellRunner.RunAsync(..., runAsAdmin: true)`.
`PowerShellRunner` encodes the script as base64 and invokes `powershell.exe`, so `ProcessRunner`'s allowlist saw
only `powershell.exe` and its metacharacter guard saw no metacharacters. An HKCU uninstall key — writable by any
process running as the user — could therefore execute arbitrary code with administrator rights after one UAC
prompt. The old comment claiming "the elevated-executable allowlist still applies" was false.

**Fix.** `UninstallCommandPolicy` parses the registry value:
- MSI: only `msiexec(.exe)` with an `/x`/`/i` product code is accepted; the command is canonicalised to
  `msiexec.exe /x {GUID} /qn /norestart`. Generic msiexec arguments are refused.
- Vendor EXE: must be a quoted or unambiguous absolute drive path, must be a `.exe`/`.com`, must not be an
  interpreter (`cmd`, `powershell`, `wscript`, `cscript`, `rundll32`, `mshta`, `regsvr32`, `wsl`, `bash`), and
  must not contain shell metacharacters. It runs **with current rights**, never elevated.
- MSIX: the package identity is validated against a safe character set; the removal script is quoted.
- Ambiguous or missing commands are refused with a reason and shown in the preview.

`ProcessRunner` now also validates that an elevated `msiexec` invocation matches the canonical product-code
uninstall shape. A vendor uninstaller that demands elevation fails with `UserActionRequired` and a next action
("use Windows Settings"), rather than being escalated silently.

**Tests.** `UninstallCommandPolicyTests` (canonicalisation, per-user non-elevation, interpreter/path/injection
refusal, MSIX quoting, elevation-boundary argument validation), updated `AppLifecycleTests`, and
`ProcessRunnerElevationTests`.

### A2 — Risk misclassification

**Before.** The engine gates preview and verification on `CatalogOperation.Risk`. Several state-changing
operations left `Risk` at its `ReadOnly` default while setting `ReadOnly=false`, or were marked read-only while
writing:
- `safe-maintenance` (deletes rebuildable caches)
- `custom-cleanup` (deletes custom-target files)
- `maintenance-policy-set`, `deferred-work-clear` (write/delete local state)
- `benchmark-capture`, `baseline-capture`, `baseline-export`, `history-export-csv/json`, `battery-report` (write
  files)

`--list-ops` therefore described them as "only reads state", and the engine skipped preview/verification for
`custom-cleanup`.

**Fix.** Risk and read-only flags corrected; `OperationCatalog.Build` and `WithProOperations` now throw when
`ReadOnly != (Risk == ReadOnly)`. `Describe()` resolves the contract registry so a service-registered preview is
reported accurately.

**Tests.** `RiskClassificationTests`, `OperationContractTests.RealCatalog_ClassifiesEveryStateChangingOperation`,
and the temporary harness (85 operations, 0 mismatches, 0 destructive operations without previews).

### A3 — Approval failed open without a preview

**Before.** The second-approval/prohibited check was nested inside `if (_approvals is not null && preview is not
null)`. A policy that marked a preview-less operation as `SecondApproval` or `Prohibited` had no effect. The
engine never consulted `OperationGovernance.RestrictToApproved`.

**Fix.** Approval runs for every operation, with an empty fingerprint when there is no preview. The engine refuses
an operation that is not on the approved list when `RestrictToApproved` is on, for every entry point (cockpit,
CLI, runbook, scheduled task).

**Tests.** `ApprovalWithoutPreviewTests` (second approval, prohibited, approved-only, exclusion-wins).

### A4 — Reset was directly invokable

**Before.** `OperationCatalog.IsDirectlyInvokable` had no production call site. `--run reset-network` executed a
crafted one-step runbook through the engine without a preceding diagnosis, and the cockpit's escalation callback
called network services directly, bypassing preview, approval, governance and verification.

**Fix.** `--run`/`--profile` refuse escalation-only operations with a usage error; runbook steps refuse them; the
cockpit ladder executes each level through `OperationEngine` and shows the engine-enumerated reset preview before
execution. `--describe` and `--dry-run` remain available.

**Tests.** `ResetReachabilityTests`, `CockpitContractTests.ASystemResetIsNeverADirectAction`, and a runtime harness
check (`--run reset-network` exits 2).

### A5 — Filesystem protection gaps

**Before.** `FileSafety.ProtectedRoots` omitted `ProgramFilesX86`. `DeleteFilesUnder` enumerated files once, then
deleted them; a directory swapped for a junction between those two moments could redirect the delete outside the
approved tree.

**Fix.** `ProgramFilesX86` added. Immediately before deleting, the code re-reads the file attributes and walks the
cached parent chain to the cleanup root, refusing on a reparse point or offline attribute and failing closed when
attributes cannot be read. The residual same-user race is documented in `KNOWN_LIMITATIONS.md`.

**Tests.** `FileSafetyTests` (both Program Files views, junction planted after enumeration). The reparse test is
Windows-only; it executed and passed on the Windows CI runner on 2026-10-31 (`41115155329`).

### A6–A8 — CLI correctness

- `MapExitCode` now returns `7` for `PartialSuccess`, `8` for a reboot-pending success, and `4` for `RolledBack`.
  A failure outranks a pending restart. `--json` includes `rebootRequired`.
- `--license-install` only consumes the next argument when it does not start with `-`, so `--license-install
  --json` is a usage error instead of installing a key named `--json`.
- A WinExe attaches to its parent console before writing, so `--dry-run` and status lines reach the caller.
- `--quiet` still suppresses progress only; history and reports are written regardless.

**Tests.** `CliContractTests`, extended `ProCliServiceTests`, and runtime harness checks.

### A9 — Hidden errors and unverified health claims

**Before.** Command faults reached only the local log; report-save failures went to an unbound collection; the
Network and Security tiles asserted "Adapters online" and "Defender active" before checking anything. The audit
log swallowed write failures silently.

**Fix.** Command faults set a failed result and add a finding; report-save and audit-log failures add visible
findings and live-activity entries; Network/Security start "not checked" and only change after a real diagnosis;
the audit log exposes `HasWriteFailures`.

**Tests.** `LoggingTests`, `MainViewModelTests` (neutral initial tiles, search, reachable licensing actions).

### A10 — Broken test literal

`ReportServiceTests.cs` contained `Assert.Contains(""", ...)`, an unterminated raw-string literal that prevented
the entire test project from compiling. Replaced with `Assert.Contains("&quot;", ...)`, the escaping property the
test intended to assert.

### A11 — A browser profile could be a custom cleanup target

**Before.** `CustomCleanupService.RefuseReason` refused user-profile roots, drive roots and protected folders, but
it did not recognise browser profile roots. A custom target could name Chrome/Edge `User Data` or a Firefox
profile and delete credentials, cookies, sessions and history. The documentation claimed those files were
permanently immune.

**Fix.** `FileSafety.IsBrowserProfilePath` recognises the Edge, Chrome, Brave and Firefox profile roots, and
`CustomCleanupService` refuses them outright, before even an existence check. Browser credential file names
(`Cookies`, `Login Data`, `Web Data`, `History`, `Bookmarks`, `places.sqlite`, `cookies.sqlite`, `logins.json`,
`key4.db`) are also in the protected-file list. The dedicated BROWSER operation continues to enumerate cache
subdirectories only.

**Tests.** `FileSafetyTests` (browser-profile recognition, custom-target refusal, protected credential files).
The Windows-only cache/browser tests still need to run on Windows.

### A12 — The evidence engine quoted a passage that shared one word with the question

**Found by.** The first public CI run (`41115155329`, 2026-10-31), in
`UserAcceptanceTests` — "evidence refuses rather than guessing".

**Before.** `EvidenceService.Ask("explain the quarterly revenue of the C-drive")` returned **Grounded** with three
quotations. Retrieval is lexical, and the score is inverse-document-frequency coverage normalised by the query's
total weight. "quarterly" and "revenue" appear nowhere in the corpus, so they counted as maximally informative and
were simply absent from the winning passage; that passage shared one word — "explain" — and cleared the 0.18 floor
because that word is also rare here. The score answers *"is this match surprising?"*. It never asked *"does this
passage address what was asked?"*, which is the promise the product makes: quotations, never guesses.

That is a truthfulness defect, not a ranking defect. A user who accepts a confidently formatted, cited answer that
is in fact about something else has been lied to by the product's own voice, and the citation makes the lie
harder to spot.

**Fix.** `EvidenceService` now gates on relevance as well as score: the closest passage must share at least
`MinimumMatchedTerms` (2) of the question's terms, or account for at least `MinimumCoverage` (half) of them. A
one-word question is still answerable — one word is full coverage, and refusing it would withhold evidence the
corpus legitimately holds. The refusal names the terms it could not account for, so "no evidence" is
distinguishable from "the engine did not try". `EvidenceAnswer.Sentences` stays empty on refusal; the audit row is
still written, because a question that found nothing is evidence for a support case too.

**Tests.** `EvidenceTests.OneSharedWordIsRefusedEvenWhenThatWordIsRare` and the acceptance check in
`UserAcceptanceTests`, verified against the shipped corpus and the fixture corpora with a 30-case harness before
push. Same corpus, the interface-appearance question also stopped being answered — it had matched one word,
"interface", in a sentence about service interfaces. Precision over recall is the intended trade.

## Residual risks

1. **Elevated output capture is raceable by the same user.** The capture file name is claimed with
   `CreateNew` and the directory is checked for reparse points, but a same-user process can still alter the
   diagnostic text WinTune reads. It cannot cause code execution with administrator rights; the privileged
   payload is an argument to an allowlisted tool. A named-pipe transport with a parent-created server is the
   intended fix.
2. **FileSafety has a residual TOCTOU window** after the parent chain has been verified once per directory in a
   run. The approved-root allowlist remains the primary boundary.
3. **Licensing is tamper-resistant, not tamper-proof.** The HMAC secret ships in the binary. No DRM claim is
   made.
4. **Binaries are unsigned by decision** for this open-source release. SmartScreen will warn; the published
   SHA-256 is the integrity check. Code signing remains a distribution prerequisite for a commercial release.
5. **Vendor uninstallers that require elevation are refused** rather than escalated. That is a deliberate
   security trade-off; the user is told to use Windows Settings or run the vendor uninstaller themselves.
6. **A dialog window cannot be cryptographically verified by the user.** Cockpit confirmations and notices now use
   the themed `IDialogService`, but another process could mimic any window. The preview contract text and the
   default-No behavior remain the control; the native `MessageBox` is reserved for the app-crash fallback.
7. **No code signing / SBOM.** Dependency surface is one runtime package (`Microsoft.Data.Sqlite`), but release
   provenance is not yet complete.
8. **An unreadable governance file is treated as an empty policy.** The read failure is reported, but a previous
   `RestrictToApproved` setting in that file cannot be recovered. Repair or remove the file after reviewing the
   report; the engine will otherwise allow every non-excluded operation.

## OWASP-style mapping

| Category | Applicability | Note |
|---|---|---|
| Injection | Applies to local command construction | Uninstall policy, ProcessRunner allowlist/metacharacter guard, parameterised SQL |
| Broken access control | Applies to UAC and governance | Elevated allowlist, `RestrictToApproved`, exclusions, approval gate |
| Cryptographic failures | Applies to local licensing | HMAC is tamper-resistant only; documented |
| Security misconfiguration | Applies to DPI/manifest/logging | Per-monitor DPI, explicit manifest, audit failures surfaced |
| Vulnerable components | Applies | `dotnet list package --vulnerable` clean at audit time |
| Identification/authentication failures | N/A | No accounts |
| Software/data integrity failures | Partly | Report HMAC is tamper-evident, locally verified only; binaries unsigned |
| Logging/monitoring failures | Applies | JSONL audit log; write failures now visible |
| SSRF/CSRF/CORS | N/A | No network surface |

## Verification status

- **Static/build:** `dotnet build WinTune.sln -c Release` passes with 0 warnings. A self-contained single-file
  `win-x64` executable was published to `artifacts/publish/win-x64/WinTune.exe` (70 MB; SHA-256
  `4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c`); its PE header and .NET bundle signature
  were verified, but it was not executed on Windows here.
- **Windows CI:** the public `public-ci` workflow built and **ran the suite on a Windows runner** on 2026-10-31:
  1,183 of 1,188 cases passed, and the follow-up run `41125512412` is green: `Failed: 0, Passed: 1189, Skipped: 0`.
  The five failures were `BUG-040` to `BUG-044` in `BUGVILLA.md` — four test defects and one evidence-engine defect
  (A12). That runner is a Windows Server image; desktop UAC and windowing remain unexercised. The CI artifact's own
  SHA-256 is published beside it as `WinTune.exe.sha256`. For commit `a85cc44` that CI hash is `a3de33c61fb8f879e133196cff47aeaa7cafe4f7d66e64b2e2a1d1ce8b456f4f` while three
  local publishes of the same commit are byte-identical at the hash above — so a rebuild is stable on a machine,
  and reproducibility *across* machines is not claimed. Verify the sidecar that ships with the download.
- **Platform-independent runtime checks (39):** catalog invariant, destructive-preview coverage, uninstall
  policy, CLI reset refusal and exit codes, approval without preview, `RestrictToApproved`, audit-log failure
  exposure, `SaveMachine` failure path, theme cycle, browser-profile protection and NuGet audit (see
  `PROJECT_STATUS.md`).
- **Evidence, report and audit-log harnesses (30 + 10):** every question used by `EvidenceTests` and
  `UserAcceptanceTests` re-checked against the shipped and fixture corpora after the A12 gate, plus the rendered
  HTML report and the hostile-input audit log.
- **Not executed:** UAC prompts, actual uninstall classes, junction/reparse tests, DPI, themes rendering,
  screen-reader checks, installer and MSIX.

This audit is a code and contract audit. It is not a penetration test and does not claim runtime verification on
Windows.
