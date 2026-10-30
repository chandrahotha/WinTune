# WinTune Release Notes

## Unreleased — 2026-10-31 first public CI run

The repository went public and `public-ci` executed for the first time: a Linux compile job, then a Windows runner
that built the app, **ran 1,188 test cases**, published and hashed the self-contained executable. 1,183 passed;
five failed, and all five are fixed here (`BUG-040`–`BUG-044` in [`BUGVILLA.md`](../BUGVILLA.md), A12 in
[`SECURITY_AUDIT.md`](../SECURITY_AUDIT.md)).

- **The evidence engine no longer answers questions it has no evidence for.** A question that shared a single rare
  word with a passage was returned as `Grounded` with citations, because the inverse-document-frequency score
  measures how surprising a match is rather than how much of the question the passage accounts for. `EvidenceService`
  now requires the closest passage to share at least two of the terms asked, or at least half of them, and a refusal
  names the terms it could not account for. One-word questions stay answerable. This is a deliberate move toward
  precision: in the shipped corpus, `explain the quarterly revenue of the C-drive` and
  `how do i make the interface look nicer` are now `UNKNOWN` instead of quoted.
- **The catalog's license-gate refusal is reachable.** `WithProOperations` validated risk classification before
  the tier check, so an entry that was both misclassified and declared at a free tier threw the wrong refusal.
  The tier check — the one that stops automation bypassing licensing — now runs first.
- **Three tests were asserting the wrong contract.** The report test demanded that escaped text containing
  `onerror=alert` disappear (data loss, not safety) and separately demanded the *raw* `<script>` payload be
  present, which only passes if an injection survived; the audit-log test demanded that a forged timestamp appear
  nowhere in the file, when the correct outcome is that it survives escaped inside the `message` field of the entry
  that recorded the attempt. Both now assert structure: no live markup, escaped payload verbatim, real top-level
  timestamps and levels. The elevation-allowlist pin was stale after `msiexec.exe` was legitimately added by the
  uninstall hardening, and is re-pinned.
- **Concurrent first-open no longer crashes inside the SQLite provider** (`BUG-045`). The race threw
  `ArgumentOutOfRangeException` from `SqliteConnection.Open` on roughly one Windows run in three. Shared cache and
  pooling were removed - shared cache introduces table-level locks that `busy_timeout` does not wait on, and
  pooling hands provider state to several threads - and the open is retried a bounded four times, surfacing the
  database path if it still fails. The four-way test repeats instead of sampling once, and the configuration is
  pinned by a test. Not locally reproducible: 250 four-way rounds on Linux were clean, so the claim is bounded to
  "hazard removed". Run `41129132056` then passed the six-round race and the configuration pin on a Windows runner
  — `Failed: 0, Passed: 1190` — which is one clean pass at a race, not proof it is dead.
- **Green on the Windows runner, repeatedly.** `41136333755`, `41136931246` and `41137585516` each report
  `Failed: 0, Passed: 1191, Skipped: 0, Total: 1191` with every fix in this round present.
- **Green on re-run.** `41125512412` reports `Failed: 0, Passed: 1189, Skipped: 0, Total: 1189` on the Windows
  runner, the follow-up commit is green with the same totals (`41126410100`), and after `BUG-045` the suite is green
  again at 1,190 (`41129132056`, `41129973736`, `41130824499`, `41131439903`), the executable published and hashed
  (`WinTune.exe.sha256` in the run artifact, `a3de33c61fb8f879e133196cff47aeaa7cafe4f7d66e64b2e2a1d1ce8b456f4f`). Three local publishes of that same commit are
  byte-identical to each other, and different from CI's — the bundle is reproducible per machine and the source
  revision is embedded, so no hash in these documents can describe another machine's artifact. The sidecar
  published with a download is what describes it.
- Still unverified after a green run: the runner is a Windows Server image. UAC consent prompts, themes, DPI,
  screen-reader behaviour, real uninstall classes, the installer and MSIX remain desktop work nobody has done.

## Unreleased — 2026-10-30 production-hardening and UI pass

This pass is **compile- and harness-verified; its automated suite has since executed on a Windows CI runner** (see
the 2026-10-31 round above). Hardening commit `899e7ec`
plus the browser-profile safety follow-up; the local published artifact is `artifacts/publish/win-x64/WinTune.exe`
with SHA-256
`4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c`. The manual QA
matrix still has to be run; see `PROJECT_STATUS.md` and `docs/QA_MATRIX.md`.

### Diagnosis and CI

- **Full Check no longer shells out to answer "is a restart pending".** The probe used PowerShell, with a
  15-second budget, to test the existence of two machine-wide registry keys; on a loaded CI runner the cold start
  consumed the budget and the whole diagnosis failed with `TimeoutException` (`BUG-046`). `SystemHealthService`
  reads `Component Based Servicing\RebootPending` and `Auto Update\RebootRequired` itself now — no elevation, no
  process, nothing to time out — and reports *which* one is pending, and separately distinguishes "nothing pending"
  from "could not tell", which the old boolean collapsed. The type holds no process-launch dependency at all, pinned
  by `HealthServiceTests.TheHealthDiagnosisHoldsNoProcessLaunchDependency`. The timeout was not widened: the budget
  was never the problem, and a bigger number only makes a machine-dependent failure rarer instead of impossible.
  Proven on the Windows runner in run `41134030507`, where Full Check's smoke test passed.
- **The evidence engine ranks its ties, and the safety model now states the rule it was asked about** (`BUG-047`).
  Passages with equal scores were separated by file name, which decided that a question about the mandatory preview
  was answered by `ARCHITECTURE.md` and `CLI.md` instead of `SAFETY_MODEL.md` - an ordering that is not a ranking,
  used as one. Ties now break by which passage matched the rarer term. And `docs/SAFETY_MODEL.md` section 1, which
  listed five principles, now carries **Preview Before Write**: an operation classified Destructive or Critical
  enumerates exactly what it will change and shows that preview first, and an operation that writes state without a
  preview is refused rather than run. The engine has always enforced that; the safety model never said it, so no
  ranking could have found it. The test was not edited to fit - the same question now cites the safety model first.
- **The CLI writes to its own output sinks instead of seizing the process console** (`BUG-048`). A test that needed
  to read a run's stdout had no way to ask for it and replaced `Console.Out` globally; under xUnit's parallel classes
  in one shared process, that captured *another test's* CLI output and the JSON envelope failed to parse.
  `ProCliService` now exposes `StandardOut`/`StandardError` (defaulting to the console, so the app behaves exactly as
  before) and the tests set the sink on their own instance. `--quiet` still suppresses progress only: the audit log,
  history and reports are untouched.
- Node 20-based actions retired (`checkout`/`setup-dotnet` v5, `upload-artifact` v7), clearing the runner annotations.
- **The published binary is no longer only a hash in a document.** `artifacts/publish/win-x64/WinTune.exe` (plus
  its `.sha256` and the matching `.pdb`) is tracked through Git LFS, so a machine change stops losing build
  output; the LFS pointer's OID *is* the recorded SHA-256,
  `4cbbdb12ebcb08934c15827091279b6003454c703fff3f06cd63c0a611c62b1c`, verified by a fresh clone reproducing the
  file byte-for-byte. The same three files are assets of the **draft** release `build-2026-10-31-main` - draft,
  because the manual desktop QA has not been done and `AGENTS.md` withholds release status until it is. Its tag
  avoids `v*` so it does not trigger `release.yml`, which has still never run. Cloning without git-lfs gives a
  133-byte pointer rather than the executable, and GitHub's free LFS tier (1 GiB storage, 1 GiB monthly bandwidth)
  bounds how many distinct builds can live in the repo.

### Security and contract

- Uninstall commands are parsed and validated. Only a machine-wide MSI addressed by product code is elevated;
  vendor EXEs, per-user MSIs and MSIX run with current rights. Interpreters, ambiguous paths, shell
  metacharacters and invalid MSIX identities are refused with a reason. Elevated `msiexec` is additionally
  constrained to the canonical product-code uninstall shape.
- State-changing operations are no longer classified `ReadOnly`. The catalog now refuses a `ReadOnly`/`Risk`
  mismatch, so this cannot silently return.
- Approval is enforced even when an operation has no preview, and `RestrictToApproved` is enforced by the engine
  for every entry point.
- `reset-network` is escalation-only: direct `--run`, `--profile` and runbook steps are refused; the cockpit
  ladder executes through the engine and shows the reset preview.
- `ProgramFilesX86` is protected, and deletion re-checks reparse/offline attributes immediately before deleting.
- Edge, Chrome, Brave and Firefox profile roots are refused as custom cleanup targets, and browser credential
  filenames are protected against deletion.
- Command, report-save, audit-log and initial-inventory failures are visible instead of being swallowed.
- Network and Security tiles start "not checked" and only change after a diagnosis.

### CLI

- New exit codes: `7` partial success, `8` reboot required. A failure still outranks a pending restart, and a
  rollback maps to `4`.
- `--license-install --json` is a usage error instead of treating `--json` as the key.
- A WinExe attaches to its parent console, so `--dry-run` and status output are not lost.
- `--json` includes `rebootRequired`.

### UI/UX

- Dark, light and high-contrast themes with a runtime toggle and a persisted preference.
- Per-monitor DPI awareness; window fitting after the HWND exists and on DPI changes; minimum 880×480; adaptive
  tile wrapping, wrapping filters and a real splitter.
- Fixed the neutral verdict pill, the Pro busy-state omission, the misleading LICENSE tile and unbound
  install/remove-license and JSON-export actions.
- Added operation and history search, a "show more" history limit, a LICENSE & PRO tab, live regions, F5/Escape,
  access keys and default-No destructive confirmations.
- Replaced cockpit `MessageBox` calls with a themed, keyboard-accessible dialog service; the native dialog remains
  only as the app-crash fallback.
- Added `.github/workflows/public-ci.yml` and `release.yml`, gated on the repository being public, plus the
  existing bounded weekly private workflow.
- Removed "live telemetry" wording; WinTune collects no telemetry.

### Tests and documentation

- New regression suites for uninstall policy, risk classification, approval without preview, reset reachability,
  CLI contract, logging, themes and view-model wiring.
- `PROJECT_STATUS.md` and `SECURITY_AUDIT.md` added; `BUGVILLA.md`, `KNOWN_LIMITATIONS.md`, `QA_MATRIX.md`,
  `FEATURE_TIERS.md`, `SAFETY_MODEL.md`, `CLI.md`, `OPERATION_CATALOG.md`, `USER_GUIDE.md` and `README.md`
  updated.

### Known at this point

- The Windows suite has not been run after these changes.
- Vendor uninstallers that require elevation are refused rather than escalated.
- 1366×768 at 150% scaling fits the 880×480 minimum, but the compact layout has not been visually checked on
  Windows.
- The themed dialogs are compile-verified and covered by a headless regression test, but neither the suite nor the
  visual behaviour has been run on Windows; localization is not implemented and is a later phase.
- Binaries are unsigned by decision for this open-source release; verify the published SHA-256.

## v0.1.0 — first public release

> **Historical.** These notes describe the v0.1.0 release. The 2026-10-30 hardening pass above is newer and has
> not been released; its Windows verification is pending.

The first release of WinTune. Everything below shipped in this build; there is no earlier history to read.

### Positioning

WinTune is a native Windows diagnostics and maintenance centre. It starts with a read-only diagnosis, applies
only what the user chooses, and then verifies the result against real Windows state rather than assuming success.

What it deliberately does not do: no registry cleaning, no telemetry, no account, no advertisements, no "PC
boost" mode, no background service. Deletion is allowlisted and symlink-aware, and never touches documents, the
desktop, downloads, browser passwords or cookies, or Docker volumes.

### Maintenance operations (all free, forever)

**Diagnostic** — full system check · performance bottlenecks · hardware and PnP devices · network diagnostics ·
Windows service health · recent system errors · startup inventory · Defender and firewall health · power and
battery health · Windows support status · update health · security posture (BitLocker, Secure Boot, TPM, UAC) ·
scheduled task, service and proxy/WinHTTP inventories · crash and WHEA hardware-error history.

**Cleanup** — safe cache cleanup · deep component cleanup (DISM `/StartComponentCleanup` with a restore point) ·
Recycle Bin · browser caches · developer package and build caches · Docker safe prune.

**Repair** — DISM `/RestoreHealth` + `sfc /scannow` · Windows Update store repair with rollback · DNS and DHCP
internet repair · Winsock and TCP/IP reset · audio, Bluetooth and print spooler service repair.

**Storage** — drive capacity and volume health · large file finder · SHA-256 duplicate scanner · media-aware
drive optimization (TRIM for SSD, defrag for HDD).

**System** — startup program inventory with publisher and impact · Defender and firewall health · Windows event
log diagnostics · battery wear and `powercfg` HTML reports.

The complete, always-current list is `WinTune.exe --list-ops` — 46 Community operations at this build, tabulated
in [`OPERATION_CATALOG.md`](OPERATION_CATALOG.md).

### Platform

WPF operations cockpit with a local activity and audit feed · per-operation UAC elevation (runs as a standard user) · JSON, HTML
and TXT reports after every run · report pruning · single-file self-contained portable executable · Inno Setup
per-user installer · all data under `%LOCALAPPDATA%\WinTune` · zero telemetry · no cloud service for core work.

### Automation and reporting (Pro, [TO CONFIRM] one-time price)

The Free tier above is the product. Pro adds two things, exactly as
[`FEATURE_TIERS.md`](FEATURE_TIERS.md) records:

1. **Unattended operation and reporting depth** — silent CLI and headless runs with documented exit codes
   (`0` success, `2` usage, `3` license required, `4` operation failed, `5` user action required, `6`
   cancelled, `70` internal error) and a JSON envelope · JSON runbook profiles and batch queues, resolved
   only against the fixed operation catalog · scheduled maintenance via Windows Task Scheduler, visible in
   the normal Task Scheduler UI · PDF executive reports with a cover, summary, findings and an audit-stream
   appendix · benchmark snapshots for before/after memory, process count and boot time · history export
   (CSV/JSON) and report diffing · custom cleanup targets under the same safety guards as everything else ·
   advanced duplicate scanning across extra roots, including network shares.
2. **The extended operation set** — application lifecycle management (inventory, update scan, uninstall
   planning), privacy posture (browser extensions and private-data classification, diagnostic-data posture),
   recovery planning (readiness, repair dependencies, repair journal), maintenance windows, and
   baseline-relative performance assessment.

The Technician operation set (package and publisher trust, signed packages and runbooks, fleet aggregation,
governance and approvals) is implemented and license-gated, but the Technician edition is not sold yet.

### Licensing, honestly

Keys are HMAC-verified on the local machine. There is no account, no activation server and no phone-home, so
activation works on an air-gapped machine and no server outage can lock a customer out.

The corresponding limitation: the signing secret ships inside the binary, so the gate is **tamper-resistant, not
tamper-proof**. That is why the safety model, the 46 Community operations and the report formats are enforced in code
paths that no licence check guards — and why the test suite fails the build if anyone puts one behind the gate.

Enterprise (price [TO CONFIRM], per organisation) is **not built**. Its scope is documented in
[`plans/003-enterprise-tier.md`](../plans/003-enterprise-tier.md), including a list of features that should not be
built and why.

### Release artifacts

| File | Size | SHA-256 |
| :--- | ---: | :--- |
| `WinTune.exe` (portable, self-contained) | 71,637,475 | `6C1652057990CA67DC224D49416F56BC80404DDBDDB025DA6DFCE2D5E5A684D2` |
| `WinTune_v0.1.0_Setup_x64.exe` (Inno Setup, per-user) | 66,297,310 | `2F8C133E9ADC05337584CDAB0E3312D664DB7E6FB556D0E780E396AD3C7BEF02` |

Both are **unsigned**, so SmartScreen will warn on first run. Verify the SHA-256 above, or click
**More info → Run anyway**.

### The operation contract

This release introduces it, and it is the main thing to know about:

- Every operation declares its **risk**, **privilege**, **escalation level**, **reboot requirement** and
  whether it can be **undone** — before it runs, not after.
- Anything classified **destructive or critical enumerates its real targets first**: exact file count, byte
  total and paths, plus anything it would skip and why. An operation that cannot produce a preview is refused
  rather than run, in the cockpit and from a script alike.
- A result is only reported as **fixed** when WinTune re-read the system and confirmed it. An unverified change
  is reported as **partial**.
- A fix that needs a restart reports **restart required**, not success. That outranks the success states on
  purpose.
- Repairs **escalate**: read-only diagnosis → non-destructive → targeted → recovery-assisted → system reset. A
  Winsock/TCP-IP reset is level 4 and is only reached when a diagnosis justifies it. `NETWORK RESET` is no longer
  a top-level button.

```powershell
wintune.exe --describe reset-network      # what is this, and what does it destroy?
wintune.exe --dry-run --run cleanup-deep  # what would it change? (changes nothing)
```

### Licensing, honestly

Keys are HMAC-verified on the local machine. There is no account, no activation server and no phone-home, so
activation works on an air-gapped machine and no server outage can lock a customer out.

The corresponding limitation: the signing secret ships inside the binary, so the gate is **tamper-resistant, not
tamper-proof**. That is why the safety engine, the base operations and the report formats are enforced in code
paths that no licence check guards — and why the test suite fails the build if anyone puts one behind the gate.

Four editions are defined — Community, Pro, Technician, Enterprise. Community is complete and shipping. Pro is
implemented. Technician's 14-operation set and licence gate are implemented but the edition is **not sold**;
Enterprise is **not built**. The tier document records that rather than implying otherwise.

### Verification status

- `dotnet build WinTune.sln -c Release` — clean, 0 warnings.
- `dotnet test WinTune.sln -c Release` — **1,110 tests passing at v0.1.0**, covering marker parsing, elevated-script
  injection prevention, the elevation boundary, process handle disposal, licence verification, runbook
  validation, scheduler argument quoting, PDF structure, baseline statistics, report redaction, the escalation
  ladder, the evidence engine's citation and integrity rules, the PowerShell-JSON careful-reader guard, and
  the safety boundaries no paid edition may weaken.
- Headless CLI verified end to end on Windows 11 build 26200: `--help`, `--version`, `--list-ops`,
  `--describe`, `--dry-run`, `--license-status`, `--run`, `--profile`, and every documented exit code.
- Cockpit verified running; status band and preview gate exercised.
- **Not verified:** elevated repair operations. DISM/SFC, the Windows Update store repair and the Winsock reset
  each need interactive UAC and were not run against this machine.
- **Not verified:** the Microsoft Store MSIX path. See [`docs/MSIX.md`](MSIX.md) — the `%LOCALAPPDATA%\WinTune`
  and `schtasks.exe` behaviour inside a package identity cannot be confirmed from source.