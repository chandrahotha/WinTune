# Privacy

WinTune is designed as a local-first Windows maintenance application.

Core logs and reports are stored locally under `%LOCALAPPDATA%\WinTune`.

## Network activity

WinTune's current source does not implement a telemetry backend, and it does not upload logs, reports,
file names, findings or machine identifiers anywhere.

It does make two kinds of outbound connection, and both exist only to answer "is the network working?":

- **Connectivity probe.** Network diagnosis and Internet repair send an HTTPS `HEAD` request to
  `https://www.microsoft.com` (and, for the diagnostic path, resolve `www.microsoft.com` with DNS).
  These requests carry no query string, no account information and no data about your machine. They are
  the same class of request Windows itself makes when it shows a connectivity indicator. If the probe
  fails, the result is simply reported as "unreachable" — nothing is retried in the background and
  nothing is stored beyond your local operation report.
- **The commands WinTune runs.** Repairs invoke built-in Windows tools (`DISM`, `SFC`, `netsh`,
  `ipconfig`, `defrag`) and built-in Windows PowerShell cmdlets. A few of those tools contact Microsoft
  on their own (for example, DISM downloading repair payloads from Windows Update). That traffic is
  Windows' own, governed by Windows' own policy, and WinTune does not add to it.

Everything else WinTune does is local: reading service state, file system sizes and names, event logs and
the registry, and deleting files under an explicit allowlist of cache and temporary locations.

Future telemetry, crash reporting or cloud features should be opt-in, documented and implemented
independently from the local maintenance engine.
