# Enterprise tier (features 56–90) — design, not built

**Status: not implemented.** Nothing in this document is shipped. It exists so the scope is decided before someone
is asked to pay for it, and so the Free/Pro boundary is not quietly renegotiated later.

**Trigger to build:** the first organisation that asks and pays. Until then this is a design note.

## Why defer

Enterprise features are mostly *fleet* features — they operate across machines, which means identity, trust and
signing between hosts. That is a genuinely different product from a local-first desktop app, and it is where the
"no cloud service, no accounts" promise becomes hardest to keep. Building it speculatively would mean either
shipping something untested or weakening those promises to make fleet work convenient.

**The air-gapped requirement is a hard constraint, not a feature.** If Enterprise activation needs a server, the
product has violated its own positioning. Every design below stays offline.

---

## Fleet & deployment

### 56. Signed MSI installer
WiX v4/v5 toolset, x64, per-machine. A per-user EXE installer already exists (Inno Setup) for the Free channel.

*Dependency:* signing certificate. A self-signed MSI is worse than an unsigned EXE because enterprises trust MSI
implicitly. If no certificate, do not ship MSI.

### 57. Silent install flags
`msiexec /i WinTune.msi /qn LICENSEKEY="WT1-..."`. MSI property, not a custom action parsing argv — MSI already
has a properties mechanism and reusing it avoids a code-execution path.

*Hardening:* custom actions must be `Type 51`/`Type 7` properly deferred, and the property must be validated
through `ProLicensingService.Verify` before use. Never interpolate a raw property into a shell.

### 58. Air-gapped mode
A flag that disables the connectivity probe and the DNS lookup in `NetworkService`. Today the probe is the only
outbound call in the entire application, so this is a small, honest change.

*Test:* assert with a network capture or firewall rule that zero packets leave. This is verifiable and should be
tested, not assumed.

### 59. Multi-machine report aggregation
Merge JSON reports from N machines into one view.

*Approach:* WinTune already writes a self-contained JSON `OperationResult` per run. Aggregation is a **separate
read-only tool** that consumes a directory of reports, not a change to the running app. That keeps the agent
dumb and the aggregation dumb, which is the right split for a tool that must work on 5,000 machines.

*Do not* build a coordination service. There is no server.

### 60. Fleet health dashboard
Static HTML generated from the merged reports. Same principle as the aggregation tool: files in, HTML out.
No database, no service, openable from a USB stick.

### 61. Bulk deployment scripts
PowerShell DSC, Ansible, Chef, Puppet. These call `WinTune.exe --profile <name> --json --quiet` and read the exit
code. **They add no new capability** — they are thin wrappers over the Pro CLI that already exists.

---

## Compliance & governance

### 62. Audit log export
The JSONL audit trail already exists at `%LOCALAPPDATA%\WinTune\logs\wintune.jsonl`. Export means copying it to a
path the customer chooses: a local folder, a mapped SMB share, or syslog via `EventLog`-style forwarding.

*Careful:* an SMB destination is a network write. It must be opt-in per destination, never implicit, and it must
be one of the very few places the product writes off-machine. Say so in the docs.

### 63. Compliance baseline
A customer defines a "golden config" — expected service states, Defender settings, firewall profiles. WinTune reads
the live state and reports drift. This is exactly what `WindowsServiceHealthService` and `SecurityService` already
collect; the feature is persistence and comparison, not new probing.

### 64. Signed operation definitions
An HMAC over each operation's identity, so a security team can verify that a given operation definition has not
been altered. Same construction as `ReportSigningService`, applied to the catalog rather than the output.

*Honest limit, same as the license gate:* the key ships in the binary, so this is tamper-evidence, not
non-repudiation. For real attestation the customer must verify the **binary** hash against a known-good list
they control — which is the honest answer, and the one the documentation should give.

### 65. Compliance pack
Pre-filled CAIQ, SOC 2-lite, DPA template, indemnification clause. Mostly documents, plus an honest
"known limitations" section that this project already maintains in
[`docs/KNOWN_LIMITATIONS.md`](../docs/KNOWN_LIMITATIONS.md).

### 66. Regulatory report templates
HIPAA, PCI-DSS, GDPR, SOX report layouts over the existing JSON. Formatting, not new data collection — and
WinTune deliberately does not collect the personal data these regimes regulate, which should be stated plainly
rather than used as a compliance claim.

### 67. Change tracking
"Who changed what, on which machine, when." The history store and audit log already record operations; this adds
*file-level* deltas for cleanup operations. That means cleanup must record what it removed, which it currently
only counts. **This is a real behavioural change and needs its own safety review** — more recorded data is not
automatically better.

### 68. Rollback verification
Confirms a remediation is reversible. Meaningful only where rollback actually exists: the Windows Update store
staging, restore points, and `netsh` import/export. For repairs that genuinely have no rollback, the honest
answer is "not reversible" and the report should say so rather than implying otherwise.

---

## Automation at scale

### 69. Runbook policy engine
Conditional execution: `if disk_free < 15% then deep_clean()`.

*Design:* policies evaluated **locally against the machine's own state**, not centrally. A policy engine that
needed a fleet controller to decide would break air-gapped mode. Each policy is a runbook with conditions; the
conditions read the same diagnostics already collected.

### 70. Local RPC / named pipe API
A named pipe other tools can call.

*Security, and this is the sharp edge:* a pipe is a remote-code-execution surface. It must be ACL'd to
`Administrators` only, named with a per-boot random suffix to block squatting, and every call must resolve through
`OperationCatalog` — exactly like the CLI. No reflection, no script execution, no user-supplied process launch.
Default state should be *pipe not created*.

### 71. Custom operation SDK
Let customers write operations in C#.

*This is the most dangerous item on the list* and deserves a hard design position: a custom operation runs with the
same privilege as WinTune, and WinTune can elevate. Shipping an SDK that can load third-party code means the
elevation boundary is only as strong as the least-trusted plugin. Options, in order of preference:

1. **Don't ship an SDK.** Document the CLI and the runbook format. Both are safe surfaces; a plugin loader is not.
2. Ship a declarative, non-code operation format (JSON steps only) — which is what runbooks already are.
3. Ship a code SDK only for Enterprise, signed-plugin-only, disabled by default, never used from an elevated path.

Recommendation: **option 1 or 2.** A plugin SDK that can reach the elevation boundary is a security regression
waiting to happen, and it would undermine the one sacred rule that cannot be compromised.

### 72. Pre/post snapshots
Restore point before, verify after. Largely exists in `DeepCleanupAsync`.

### 73. Conditional execution
Part of the policy engine above.

### 74. Parallel fleet execution
The customer runs parallelism, with `Start-Job` / Ansible forks. **WinTune should not build a fleet
orchestrator.** A single-machine operation mutating shared Windows state, run in parallel across 500 machines,
produces failures nobody can diagnose.

### 75. Webhook / event triggers
"On file change, run X." WMI permanent event subscriptions or a scheduled poll.

*Caution:* permanent WMI event subscriptions are a known malware persistence technique. If built, it must be
opt-in, clearly listed in the UI, and removable. Given the low demand, **defer.**

---

## Premium intelligence

### 76. Storage prognostics
SMART data and failure prediction.

*Caveat that belongs in the docs:* Windows exposes SMART attributes but interpreting them into a failure
probability is unreliable, and vendors disagree on attribute meaning. WinTune should report the raw attributes
and let the customer interpret them, rather than publish a confident "33% chance of failure". A confidently wrong
prediction is worse than no prediction.

### 77. Hardware lifecycle reports
Battery degradation curves over time. Natural fit for the existing `BenchmarkService` snapshot mechanism — store
a battery reading per run and plot the trend. Cheap and genuinely useful.

### 78. Deep network diagnostics
Packet-level stack inspection. `netsh trace` already does this and is a documented Windows tool. Wrap it rather
than reimplement a capture engine.

### 79–81. Performance baselines, anomaly detection, capacity forecasting
Baseline capture and drift comparison are extensions of `BenchmarkService`. Genuine ML-based forecasting is out of
scope and out of character — it needs training data WinTune deliberately does not collect, and a linear
projection labeled as prediction would overstate what is knowable from one machine.

### 82. Thermal & power analysis
Requires vendor-specific hardware access. Genuinely varies per machine and cannot be a reliable cross-vendor
feature. **Defer indefinitely** rather than ship something that works on one laptop model.

---

## Premium differentiators

| # | Feature | Build? |
|---|---------|--------|
| 83 | White-label / co-brand | **Yes** — branding is already isolated in `scripts\brand-assets.ps1` and `Branding\BrandAssets.Generated.cs` |
| 84 | Custom branding | **Yes** — same work as above, extended to installer and reports |
| 85 | Extended indemnification | Legal, not code |
| 86 | Lifetime Enterprise updates | Policy |
| 87 | Priority roadmap influence | Policy |
| 88 | Multi-site licence | Licensing model |
| 89 | Subsidiary coverage | Licensing model |
| 90 | Bespoke operation development | Contracted work |

---

## Recommended scope if Enterprise is ever built

**Build (high value, low risk):**
- Signed MSI + silent flags · Air-gapped mode · Report aggregation tool · Static fleet dashboard ·
  Deployment script examples · Compliance baseline · Report comparison · White-label branding ·
  Battery lifecycle trends

**Build carefully (needs a security review before shipping):**
- Audit log export to a share · Local named-pipe API (default off, admin-only ACL, catalog-only dispatch)

**Do not build:**
- A plugin/operation SDK that can load third-party code into the elevation path · a fleet orchestrator ·
  a learning-based failure predictor · a thermal feature that only works on one machine model

**Defer until asked:**
- Regulatory report templates · WMI event triggers · storage failure prediction

---

## The boundary test

If Enterprise work ever requires any of the following, it is the wrong product and should be refused:

- A server that must be reachable
- An account, or a phone-home
- Telemetry of any kind
- A code-loading path that can reach administrator rights
- Putting a sacred rule behind the licence check

Each of those would break a promise in [`FEATURE_TIERS.md`](../docs/FEATURE_TIERS.md) that is tested in the build.