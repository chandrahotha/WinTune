# Contributing

WinTune changes the state of a real Windows machine using administrator rights, so contributions are held
to the project's safety rules as well as its style rules. Read [docs/SAFETY_MODEL.md](docs/SAFETY_MODEL.md)
and [AGENTS.md](AGENTS.md) before you start, and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) before you
interact with anyone here.

## Build binaries in this repository

One published binary is versioned: `artifacts/publish/win-x64/WinTune.exe`, plus its `.sha256` sidecar and the
matching `.pdb`. The exe goes through Git LFS (see `.gitattributes`), so **install git-lfs and run
`git lfs install` before cloning** — otherwise you get a 133-byte pointer where the executable should be, and a
commit made from that state can store the pointer as if it were the binary.

Everything else stays out, on purpose: `bin/` and `obj/` are regenerable, and `installer/output/` is ignored
because a 66 MB setup binary per rebuild is history nobody can reclaim. If you rebuild the portable exe, replace
the tracked file deliberately — LFS objects are content-addressed, so each distinct build is a new object against
the free 1 GiB storage and 1 GiB monthly bandwidth, and the recorded SHA-256 in `PROJECT_STATUS.md` has to be
updated in the same commit as the binary it describes.

## Licence of your contribution

WinTune is licensed under the [Apache License 2.0](LICENSE). By submitting a contribution — a pull request,
a patch, or a code snippet in an issue that is intended to be included — you agree that:

- The contribution is your own original work, or you otherwise have the right to submit it.
- You license it to the project and to everyone who receives it under the Apache License 2.0, on the same
  terms as the rest of the project, as described in Section 5 of the License. No separate contributor
  licence agreement is required.
- You grant the patent licence described in Section 3 of the License, for any patent claims you own or
  control that your contribution necessarily infringes.
- You are **not** granting permission to use the WinTune name or artwork. Those are governed separately by
  [TRADEMARK.md](TRADEMARK.md).
- You expect no payment, and you accept that your contribution may be modified or not merged at all.

If an employer or a client may own your work, clear it with them before opening a pull request.

## Before you start

- Open an issue describing the **user outcome** first, before a large change. An outcome is more useful
  than an implementation sketch.
- Keep the application local-first and dependency-light. Do not introduce a backend server, a cloud
  service, a database requirement, or a runtime the shipped application would need (Node, Python, Rust,
  Docker). This is a hard constraint, not a preference.
- Do not add an operation whose only effect is plausible-looking. No registry cleaner, no placebo
  "optimizer", no reporting success that was not observed.

## Development rules

Keep the application simple to deploy. Avoid adding infrastructure for local operations.

Use the existing patterns:

- Services contain Windows functionality. XAML code-behind does not.
- ViewModels orchestrate user interactions.
- `OperationContext` records execution; `OperationResult` is returned from significant operations.
- `ReportService` records results.
- `FileSafety` protects file operations, and deletions go through the allowlist in `CleanupService`. It
  re-checks reparse/offline attributes immediately before deleting and fails closed.
- `UninstallCommandPolicy` validates registry uninstall strings. Never pass a registry string to an elevated
  PowerShell process, and never elevate a vendor EXE or per-user MSI.
- Risk and `ReadOnly` must agree; `OperationCatalog` throws when they do not.
- Approval and `RestrictToApproved` are enforced by `OperationEngine`, including for operations without a
  preview. Do not add a caller-side shortcut around them.
- `reset-network` is escalation-only; do not make it directly invokable from the CLI, a runbook or the cockpit.
- Theme brushes live in `Resources/Themes/*.xaml` and are referenced with `DynamicResource`; do not introduce
  literal structural colours.
- External processes get a timeout and honour cancellation.
- Locked files and permission failures are expected operational conditions, not crashes.
- Never swallow an error without recording useful context. Never delete user documents, saved passwords,
  browser credentials, cookies, or Docker volumes as a side effect of generic maintenance.

## Pull request checklist

- Does the feature have a clear user outcome?
- Is the risk level documented, and is destructive behaviour gated behind a confirmation that names what
  will change?
- Does it state how many administrator approvals (UAC prompts) the operation costs? Use the table in
  [docs/SUPPORT_RUNBOOK.md](docs/SUPPORT_RUNBOOK.md).
- Are elevated commands built by passing the payload as an **argument** to an allowlisted binary, never by
  interpolating values into a command string? See the elevation notes in
  [docs/SAFETY_MODEL.md](docs/SAFETY_MODEL.md).
- Is there a verification step that re-checks real system state, so the operation cannot report FIXED
  without evidence?
- Are permission and failure paths handled, and are they visible in the report?
- Does the feature still work without an internet connection, where appropriate?
- Are tests added or updated for deterministic logic?
- Is the documentation updated? `docs/OPERATION_CATALOG.md` must change when you add or change an
  operation, and `docs/KNOWN_LIMITATIONS.md` when you knowingly leave something unverified.
- Does it build and test clean? `dotnet build WinTune.sln -c Release` and
  `dotnet test WinTune.sln -c Release` must both pass with no new warnings. The test project is
  Windows-only; a Linux build is not a test run.
- If you changed a theme or layout, did you check dark, light and high-contrast palettes at 100/150/200% DPI
  and update `ThemeManagerTests` for any new key?
- If you changed an operation's risk, preview, verifier or escalation level, did you update the catalog, the
  operation catalog document and `AGENTS.md`?
- Have you written down what you actually ran, on which Windows build, and what you observed?
  Source-level completeness is not verification.

By submitting a contribution you agree that your contributions are licensed under the Apache License 2.0.
