# Security Policy

WinTune performs privileged operations on a local Windows machine: it restarts services, resets the network
stack, rebuilds the Windows Update store, runs `DISM` and `SFC`, and deletes files from an allowlist of
cache and temporary locations. A defect in that surface can damage a machine, so security reports are
handled differently from ordinary bugs.

## Supported versions

| Version | Supported with security fixes |
| --- | --- |
| The latest released build (currently 0.1.0) | Yes |
| Older releases | No |
| Self-built binaries from an unreviewed commit or a third-party fork | No |

Security fixes ship in the latest release only. Reproduce against the newest release build, or against
`main` if you are testing something that has not been released yet.

## Reporting a vulnerability

Do **not** open a public issue, discussion, or pull request for a security problem.

Report it privately through GitHub's private vulnerability reporting:

- Open the repository's **Security** tab on GitHub
- Click **Report a vulnerability**

Please include:

- The WinTune version (the window title, or the executable's file properties) and your Windows build number
- Whether the account was a standard user or an administrator, and which operations prompted for UAC
- Steps to reproduce, naming the exact operation and, if you have one, the operation ID from the report
- The impact you observed, and whether any state on the machine was actually changed

If private reporting is unavailable to you, open a regular issue asking the maintainer for a private
contact channel, **without technical details**.

## What to expect

- An acknowledgement that the report was received.
- An assessment of whether it is in scope, and a severity judgement.
- A fix, a mitigation, or a documented decision that the behaviour is intended — communicated to you
  before any public write-up.
- Credit in the release notes, if you want it.

Please keep the issue private until a fix or mitigation has been published. Publishing first removes the
maintainer's ability to get a fix to users before they are exposed.

Conduct issues, as opposed to software defects, belong in [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

## Scope

In scope:

- Anything that lets code run with administrator rights that the user did not approve, or that crosses the
  elevation boundary described in [docs/SAFETY_MODEL.md](docs/SAFETY_MODEL.md).
- Anything that makes WinTune delete, move, or modify a file outside its documented allowlist, or that
  touches user documents, saved passwords, browser credentials, cookies, or Docker volumes.
- Command injection, argument injection, path traversal, or reparse-point and symlink following in any
  operation that runs an external process or acts on a path.
- An elevation prompt appearing more often than the confirmation dialog announced, or an operation
  reporting success when its own verification step found that nothing was fixed.
- Any path by which data leaves the machine other than the two connectivity checks documented in
  [docs/PRIVACY.md](docs/PRIVACY.md).

Out of scope by design rather than by defect:

- Data loss from an operation the user explicitly confirmed, after the dialog described it accurately.
- Behaviour caused by enterprise policy, third-party endpoint security, or vendor drivers.
- The absence of deletion for browser credentials, cookies, user documents, or Docker volumes. Those are
  intentionally never targeted, so "WinTune does not clean X" is not a vulnerability.
- SmartScreen and signature warnings. WinTune ships unsigned on purpose; see the README.
- An attacker who can already write to WinTune's own installed program directory. Someone who can modify an
  elevated program's files has won by other means, and that is not a WinTune boundary.

If you believe WinTune deletes or modifies something it claims to protect, or that the elevation boundary
can be crossed, that is a genuine security issue and should be reported.

## Security properties

These are the properties WinTune intends to hold. A report showing that one of them is false is a valid
report.

- **Local-first.** No telemetry backend, no cloud service, no account, no database server. The only
  outbound traffic WinTune itself originates is the connectivity probe and DNS lookup described in
  [docs/PRIVACY.md](docs/PRIVACY.md), plus whatever the Windows tools it invokes do on their own.
- **Least privilege.** The application runs as the signed-in user. Elevation is requested per operation,
  never for the whole application, and `installer/WinTune.iss` installs per-user with
  `PrivilegesRequired=lowest`.
- **No arbitrary elevated code.** An elevated process can only ever be one of the allowlisted Windows
  binaries named in `ProcessRunner`; the privileged payload travels as an argument to that binary, and
  arguments containing shell metacharacters or line breaks are refused rather than escaped. `msiexec.exe` is
  accepted only for the canonical `/x {GUID} /qn /norestart` product-code uninstall.
- **Registry uninstall strings are untrusted.** `UninstallCommandPolicy` validates the command before anything
  runs. Only a machine-wide MSI addressed by product code is elevated; vendor EXEs, per-user MSIs and MSIX run
  with current rights, and interpreters/ambiguous paths/metacharacters are refused.
- **Application data stays local.** Everything WinTune writes lives under `%LOCALAPPDATA%\WinTune`,
  including the elevated capture directory and the theme preference.
- **Confirmation before change.** An operation that mutates state names what it will change, and states how
  many administrator approvals it will cost. Approval and `RestrictToApproved` are enforced by the engine even
  for operations that have no preview.
- **Verification before success.** Remediation is re-checked against real system state; a failed
  verification is reported as a failure rather than as a fix.
- **Deletion is checked at the point of deletion.** The approved-root allowlist, protected roots and a
  reparse/offline re-check immediately before each delete all apply.
- **Diagnosis is read-only.** Diagnostic operations do not mutate system state.

## If you are reviewing this project

In roughly the order that the security posture is decided:

1. `src/WinTune/Infrastructure/ProcessRunner.cs` — the elevation boundary and the elevated capture channel.
2. `src/WinTune/Services/UninstallCommandPolicy.cs` — the validation applied to user-writable registry commands.
3. `src/WinTune/Services/CleanupService.cs` — the allowlist of locations that may be deleted from.
4. `src/WinTune/Infrastructure/FileSafety.cs` — the path guard and the re-check applied before deletion.
5. The elevated script bodies in `src/WinTune/Services/*Service.cs` — the strings handed to PowerShell with
   administrator rights. `tests/WinTune.Tests/ElevatedScriptTests.cs` parses each of them with the real
   PowerShell parser as a guard.
6. `src/WinTune/Infrastructure/AppDataPaths.cs` — where persistent state is allowed to live.
7. `src/WinTune/Services/OperationEngine.cs` — approval, governance and verification gates.

## Known and accepted risks

WinTune's remaining weaknesses are written down in [docs/KNOWN_LIMITATIONS.md](docs/KNOWN_LIMITATIONS.md) and
[SECURITY_AUDIT.md](SECURITY_AUDIT.md) rather than kept quiet. The ones most relevant to a security reviewer:

- Elevated output is captured through a per-user file, so a program already running as the same user could race
  that file and sway diagnostic text WinTune displays. That cannot cause code to run as administrator, and the
  intended fix is a parent-created named pipe.
- File deletion verifies the parent chain before deleting, but a same-user process could still swap a parent
  after that verification. The approved-root allowlist remains the primary boundary.
- An unreadable governance file is treated as an empty policy; the read failure is reported, but a previous
  `RestrictToApproved` setting cannot be recovered from the file.
- The published binaries are unsigned; verify the SHA-256 from the release page.

The 2026-10-30 audit and its residual-risk register are in [SECURITY_AUDIT.md](SECURITY_AUDIT.md).

## Legal and disclosure

Reports are handled in good faith under the terms in [LICENSE](LICENSE) — see Sections 7 and 8, which
disclaim warranty and limit liability. Nothing in this policy obliges the maintainer to ship a fix, and no
bounty is offered. There is no fixed embargo; the maintainer will agree a disclosure date with the reporter.

---

## Security Contact

WinTune is engineered and secured by **Digi Tracks**.
- **Security Vulnerability Reporting:** [security@digitracks.com](mailto:security@digitracks.com)
- **General Security & Operations:** [contact@digitracks.com](mailto:contact@digitracks.com)
- **Website:** [https://digitracks.com](https://digitracks.com)
