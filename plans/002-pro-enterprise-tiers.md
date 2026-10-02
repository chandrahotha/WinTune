# 002 — WinTune Pro + Enterprise tiers (features 36–90)

Source of truth: `WinTune — Complete Feature List Fre.md` (Free 35 features + Pro 20 + Enterprise 35 = 90).

## Locked decisions

- Build **all Pro features (36–55)** next. Enterprise (56–90) only on first paying demand.
- **Single `WinTune.exe`, key-gated**: Pro code paths check an offline HMAC license; Free works fully without a key.
- **Sacred rules never gated**: safety model, zero telemetry, no cloud service for core work, all base operations,
  JSON/HTML/TXT reports, no registry cleaning, no nag screens, no accounts.
- Free stays Apache-2.0. Pro = per-user $49, Enterprise = per-org $299, both one-time, sold as-is, docs-only support.
- **No new third-party runtime deps** (keeps "zero bloat" + Store/MSIX story clean):
  PDF = minimal hand-rolled writer (BCL only), history DB = existing JSONL store (no SQLite),
  scheduler = `schtasks.exe`, crypto = BCL `HMACSHA256`/`SHA256`.

## Module breakdown (all OS behavior in services, per AGENTS.md)

| # | Module | New files | Notes |
|---|--------|-----------|-------|
| 1 | Pro foundation | `Services/ProLicensingService.cs` | HMAC-signed key `WT1-PRO-*`, validate, store in `%LOCALAPPDATA%\WinTune\license.key`. No phone-home. Symmetric secret in binary = obfuscation, documented as-is. |
| 2 | CLI / headless / exit codes | `Services/ProCliService.cs` + `App.xaml.cs` hook | `wintune.exe --profile safe --json --quiet`, `--list-ops`, `--run <op>`, JSON envelope to stdout, documented exit codes. UI skipped in headless mode. |
| 3 | Runbooks + batch queue | `Services/RunbookService.cs` | JSON sequences (Diagnose→Clean→Repair→Report) validated against allowlisted op names, sequential, cancellable, each step via `OperationContext`. |
| 4 | Scheduler | `Services/ScheduleService.cs` | `schtasks.exe` create/delete/list: `WinTune.exe --profile X --quiet`. `OperationResult` everywhere, timeouts. |
| 5 | Custom targets | extend `CleanupService` + `FileSafety` | User paths with existing guardrails; never outside allowlist semantics. |
| 6 | Advanced dedup | extend `DuplicateFileService` | Extra roots incl. network shares; same SHA-256 pipeline. |
| 7 | PDF reports | `Services/PdfReportService.cs` | Hand-rolled valid PDF: cover, summary, findings, appendix. No libs. |
| 8 | Benchmark | `Services/BenchmarkService.cs` | Before/after snapshot: boot time, disk I/O, memory. |
| 9 | Signed bundles | `Services/ReportSigningService.cs` | SHA-256 + HMAC manifest over report files. |
| 10 | Export/diff/history | extend `HistoryService` + `ReportService` | CSV/JSON export, multi-format one-run export, run diff. |
| 11 | Commercial/docs | docs + installer | License text, Gumroad/Winget/Store listing copy, MSIX packaging for Microsoft Store (later, no arch change). |

## Implementation order

1. Foundation (1–2): nothing Pro works without license gate + CLI.
2. Automation (3–5): scheduler + runbooks + custom targets.
3. Reporting (7–10): PDF + benchmark + signing + export/diff.
4. Power tools (6) + commercial docs (11).
5. Enterprise: only when first org asks.

## Verification gate (per AGENTS.md)

- `dotnet build WinTune.sln -c Release` + `dotnet test WinTune.sln -c Release` (SDK 10.0.401 installed 2026-10-02).
- New tests per module in `tests/WinTune.Tests/` (mirror existing style: marker parsing, guardrails, exit codes).
- Manual: Free runs with no key; Pro paths refuse without valid key with understandable message.
- Never push anything referencing `chandrahotha/WinKit` — that remote stays frozen.
