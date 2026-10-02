# WinTune Agent Rules

## Mission

Build and maintain WinTune as a production-oriented native Windows maintenance center.

## Hard constraints

- C# / .NET / WPF.
- Local-first.
- No Docker/Kubernetes/backend server/database requirement for core functionality.
- No Rust/Cargo/Node/Python runtime requirement for the shipped application.
- Prefer Windows APIs, CIM/WMI, Services APIs and built-in Windows commands.
- UAC only for operations that need elevation.
- Diagnose before remediation where practical.
- Verify remediation before reporting FIXED.
- Never silently delete documents, passwords, browser credentials or Docker volumes.
- Do not build a registry-cleaner product.

## Code rules

- Keep OS behavior in services, not XAML code-behind.
- Use `OperationContext` for events/findings.
- Return `OperationResult` from significant operations.
- Add timeouts/cancellation to external processes.
- Treat locked files and permission failures as expected operational conditions.
- Do not swallow errors without recording useful context.
- Keep user-facing messages understandable.

## Before merging

- `dotnet build WinTune.sln -c Release`
- `dotnet test WinTune.sln -c Release`
- Run the app on supported Windows versions.
- Exercise all destructive/review operations manually.
- Validate installer and uninstall paths.

## Release truthfulness
Do not mark Windows-specific functionality as verified until it has been executed on supported Windows builds. Source-level completeness is not runtime verification.
