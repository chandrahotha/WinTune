# WinTune — Release Readiness

> **Status of this snapshot (updated 2026-11-22, second revision).** This is the 2026-11-07 assessment, kept
> unedited below. Of its blockers: C1 and C2 were fixed the same day and the documentation contradictions
> corrected; the 2026-11-08 weekly CI run then surfaced **9 test failures at the head of main**, fixed on
> 2026-11-22 (commit `814e4a8`). The repository was then made public again, and `public-ci` runs
> `44995893510` and `45000579217` both went **green on the Windows runner: 0 failed, 1,271 passed, 0 skipped**,
> the first green Windows runs since 2026-11-01. The CI-built executable replaced the stale tracked artifact
> (`b0faa29fc7fc03c86209a42f02ce21f09506d31c6f329a5c9e7615bcd740d331`). What remains is exactly section 2's
> desktop half: the manual QA matrix on physical Windows 10 and 11, and the first watched `release.yml` run,

**Assessed:** 2026-11-07, from this working tree. No Windows machine was used.
**Verdict: NOT READY FOR RELEASE.** Not because the code is wrong — the safety architecture is the strongest part
of this product — but because the desktop half has never run and this tree contains a Critical defect of my own
making.

---

## 1. What is verified

| Check | Result | How |
|---|---|---|
| `dotnet build WinTune.sln -c Release` | **Pass** — 0 warnings, 0 errors, SDK 10.0.403 | Executed on Linux for this audit |
| `dotnet test` on Linux | **Not executable** — test host needs `Microsoft.WindowsDesktop.App 10.0.0` | Attempted: `Test Run Aborted`, "No frameworks were found" |
| Catalog census 85 = 46 + 25 + 14 | **Verified in source** | `OperationCatalog.cs:169-276`; `ServiceContainer.cs:245-392` |
| Destructive/Critical without preview = 0 | **Verified** | `PreviewService.cs:52-62`, `AppPreviewService.cs:35`; asserted by `RiskClassificationTests.cs:57-75` |
| `ReadOnly`/`Risk` invariant enforced | **Verified** | `OperationCatalog.cs:321-328` called at `:284`, `:302` |
| Safety allowlists, reparse re-checks, elevation allowlist, msiexec shape, metacharacter rules, 7000-char cap | **Verified in source** | `FileSafety.cs:50-89,154-173,349-387,398-447`; `ProcessRunner.cs:47-48,58-60,67,83-87,230-260,445-492` |
| Engine gate order; refusal without preview; `Fixed` downgraded without a verifier | **Verified** | `OperationEngine.cs:136-209,273-309` |
| Sacred rules never gated | **Verified** | no safety type takes a licence service; `SafetyBoundaryTests.cs:259-284`; `ServiceContainerIntegrationTests.cs:53-144` |
| `reset-network` escalation-only | **Verified** | four independent mechanisms (§2.2 of the audit) |
| Only `MessageBox` is the crash path | **Verified** | `App.xaml.cs:135-139` |
| Themes: 29 keys in each dictionary, none missing, no literal structural colour except one | **Verified** | `Resources/Themes/*.xaml`; `MainWindow.xaml:702` is the exception |
| Uninstall policy classes and the elevation rule | **Verified** | `UninstallCommandPolicy.cs:63-267` |
| Automation cannot bypass the engine | **Verified** | `RunbookService.cs:381`, `SignedRunbookRunner.cs:166`, `ScheduleService.cs:74-75`, `MainViewModel.cs:755` |
| Exit codes, `--json` envelope, BUG-048 sinks | **Verified** | `ProCliService.cs:12-23,96-99,340-353,569-586`; `docs/CLI.md` matches |
| Evidence two-term gate | **Verified** | `EvidenceService.cs:36,42,316-322`; `EvidenceTests.cs:118-137` |
| Licensing: offline, constant-time compare, fails closed to Community | **Verified** | `ProLicensingService.cs:133-145,172,194-197,214-218` |

## 2. What is NOT verified

**Everything that needs a Windows desktop.** `docs/QA_MATRIX.md` has **50 unchecked items**, including:

- Every UAC path: prompt counts per operation, cancelled-UAC behaviour
- Real uninstalls of each class (machine MSI, per-user MSI, vendor EXE, MSIX)
- DPI at 100/150/200% and multi-monitor moves, both secondary windows
- Themes rendered in light and high contrast
- Screen-reader announcement of status and result
- Installer and uninstaller on Windows 10 and 11, as standard user and administrator
- Themselves: `docs/KNOWN_LIMITATIONS.md:24-29` states the elevated launch path "has **not** been executed on a
  real machine"
- `release.yml` has never executed; the one tag `v0.1.0` predates the workflow

The published binary has never been launched. The CI runner is a Windows **Server** image and never starts the
GUI. **A green CI run is not a desktop verification, and this report does not claim one.**

## 3. Blockers

| # | Blocker | Owner |
|---|---|---|
| 1 | **C1: the reports-directory prune deletes foreign files.** Introduced by this tree's in-flight work. Must be fixed and tested before any artifact is produced from it. | Developer |
| 2 | C2: partial history import strands the rest of a user's history silently. | Developer |
| 3 | The 10 unreachable capabilities mean the product ships *less* than it claims. | Developer |
| 4 | 50 manual QA items on Windows 10 and 11, including the four uninstall classes and the escalation ladder. | QA |
| 5 | `release.yml` first execution must be watched, not assumed. | Developer |
| 6 | Installer and MSIX validation (`docs/MSIX.md` unvalidated). | Developer |
| 7 | Documentation contradictions (14 listed in the audit) — all doc-side, all fixable. | Developer |

## 4. Suggested release gates

Before a `v0.1.1` tag:

1. P0-1 through P0-4 merged, each with a test.
2. `dotnet build` clean; full Windows CI green at the final commit.
3. P1-1, P1-2 merged (an unreachable sacred rule is not shippable).
4. The documentation contradictions corrected — the product's honesty rules are part of it.
5. The 30-case evidence harness re-run after any corpus edit.

Before calling anything *runtime-verified*:

6. The full QA matrix executed on physical Windows 10 and Windows 11, standard-user and administrator, SSD and
   HDD, with the four uninstall classes and the escalation ladder.
7. DPI 100/150/200% and all three themes checked, including both secondary windows.
8. `release.yml` run watched end-to-end; assets and sidecars verified; the LFS route re-hashed by a second
   machine.

## 5. Honesty statement

This report was produced from source reading on Linux. Nothing in it should be read as evidence of Windows
behaviour. Where a claim could not be tested, it is marked unverified. The tree it describes contains
uncommitted work that builds clean and contains a Critical defect of mine, which is reported as such rather than
omitted.
