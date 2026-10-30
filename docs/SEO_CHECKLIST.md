# Topics and repository metadata checklist for the maintainer

> These settings live on GitHub itself, not in the repository files, so they cannot be applied from here.
> Apply them at `https://github.com/chandrahotha/WinTune` → gear icon next to **About**.

## 1. Description (About box, ~first 160 characters matter most)

```text
Free open-source Windows maintenance and repair center — PC cleaner, system repair, disk cleanup and analyzer, DISM/SFC, Windows Update fix, network reset, drive optimization (WPF C#)
```

Why this exact text: GitHub and Google both use it as the snippet. It front-loads the highest-volume search phrases (`free`, `windows maintenance`, `pc cleaner`, `system repair`, `disk cleanup`, `dism`, `sfc`, `windows update fix`, `network reset`) and ends with the stack (`WPF C#`) that developer searchers filter on.

## 2. Website field

Set to the Releases page so every external click consolidates ranking signals on one URL:

```text
https://github.com/chandrahotha/WinTune/releases
```

## 3. Topics (20 max — these are GitHub's ranking tags; fill all 20, highest-traffic first)

```text
windows, windows-10, windows-11, desktop-app, pc-cleaner, system-repair, disk-cleanup, disk-analyzer,
duplicate-finder, windows-maintenance, windows-tools, system-tools, diagnostics, dotnet, dotnet10, wpf,
csharp, developer-tools, free, open-source
```

Current topics already set (`desktop-app`, `developer-tools`, `diagnostics`, `disk-cleanup`, `dotnet`, `dotnet10`, `free`, `open-source`, `pc-cleaner`, `system-repair`, `system-tools`, `windows`, `windows-10`, `windows-11`, `windows-maintenance`, `windows-tools`, `wpf`) are kept; this checklist only **adds** the missing high-volume ones: `disk-analyzer`, `duplicate-finder`, `system-tools` (already set), `csharp`, `diagnostics` (already set), `windows` (already set). Net new to add: `disk-analyzer`, `duplicate-finder`, `csharp`, `dotnet10` (check whether already present — the live list shows it).

## 4. Social preview image (the Open Graph card shown on X/LinkedIn/Discord/Google Discover)

1. Export `assets/WinTune-Logo.png` (1.2 MB source) to **1280×640 PNG, under 1 MB**.
2. Repository → **Settings → General → Social preview → Edit → Upload image**.
3. Keep the existing hero image in the README too — GitHub indexes README images, the social card does not replace that.

## 5. Releases (each release page is an indexed landing page — keep them keyword-rich)

- Keep publishing both assets with stable names: `WinTune.exe` and
  `WinTune_v<version>_Setup_x64.exe`, plus the `.sha256` sidecar for each.
- Do not publish a release until the Windows test suite and `docs/QA_MATRIX.md` pass.
- Title each release `WinTune <version> — Free Windows Maintenance & Repair Center`, not just the version number.
- First line of every release body should repeat: `Free, open-source Windows PC cleaner, system repair, disk cleanup, and diagnostics for Windows 10/11.`
- Attach the same two-sentence feature summary (cleanup, DISM/SFC repair, Windows Update fix, network repair and the escalation-only reset, drive optimization, Docker prune) so release pages rank independently.

## 6. Pin the repository

Profile → **Customize your pins** → pin WinTune first. Pinned repos get crawled first and receive the profile's authority.
