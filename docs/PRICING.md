# Pricing and commercial terms

> **[TO CONFIRM]** The prices, update and support commitments, and the white-label option below are
> business decisions, not engineering facts. They must be confirmed by the owner before this document is
> shown to a customer. Everything else on this page describes what the shipped software does; engineering
> verification state — including the Windows suite that is still pending — is recorded in
> [`../PROJECT_STATUS.md`](../PROJECT_STATUS.md) and [`QA_MATRIX.md`](QA_MATRIX.md).

## Tiers

| | Free (Community) | Pro [TO CONFIRM] | Enterprise (not built) |
|---|---|---|---|
| **Price** | $0 | [TO CONFIRM] one-time | [TO CONFIRM] |
| **Licence** | Apache-2.0 | Per user [TO CONFIRM] | Per organisation [TO CONFIRM] |
| **Commercial use** | Permitted under Apache-2.0 | Permitted | Permitted |
| **Machines** | Unlimited | Unlimited | Unlimited internal machines |
| **Updates** | While the project ships them | [TO CONFIRM] | [TO CONFIRM] |
| **Support** | GitHub issues | [TO CONFIRM] | [TO CONFIRM] |
| **Subscription** | — | None [TO CONFIRM] | None [TO CONFIRM] |

**[TO CONFIRM]** "No subscription and nothing expires" is a business commitment the owner must stand behind.

## Why one-time

WinTune runs entirely on the customer's machine. It makes no API calls, hosts no service, and runs no background
daemon, so there is no recurring cost to pass on.

## What the free tier will never lose

The following are permanent, in every tier, regardless of what is added later:

1. The safety model — path allowlist, UAC boundary, reparse protection, elevation allowlist and the validated
   uninstall policy.
2. Zero telemetry.
3. Core operation with no cloud service and no account.
4. All 46 Community maintenance operations.
5. The cockpit, including dark/light/high-contrast themes, DPI scaling and accessibility.
6. JSON, HTML and TXT reports.
7. No registry cleaning, by policy.
8. No nag screens.
9. No crippling of the free tier.
10. No advertising.
11. No user accounts.

These are not aspirations. They are enforced in ungated code paths and covered by tests, so putting one behind a
licence check breaks the build instead of shipping.

## What Pro actually adds

Two things, both described exactly as shipped in [`FEATURE_TIERS.md`](FEATURE_TIERS.md):

1. **Automation and reporting depth** — silent CLI, headless runs, documented exit codes for CI, JSON runbook
   profiles, batch queues, Windows Task Scheduler integration, PDF executive reports, before/after benchmark
   snapshots, CSV/JSON history export, custom cleanup targets, and cross-root duplicate scanning, all under
   the same safety guards.
2. **The extended operation set** — application lifecycle management (inventory, update scan, uninstall
   planning), privacy posture (browser extensions and private-data classification, diagnostic-data posture),
   recovery planning (readiness, repair dependencies, repair journal), maintenance windows, and
   baseline-relative performance assessment.

The earlier wording on this page claimed Pro added "no more maintenance power" — written before the Pro
operation set existed, and contradicting the tier document that records what actually ships. The base repairs,
cleanups and diagnostics remain in the free tier; the Pro operations above are the ones that are not.

## Technician and Enterprise

The Technician operation set (14 catalog operations: package and publisher trust, signed runbooks, fleet
aggregation, machine inventory and selection, remediation certificates, governance, approvals, checklists, batch
planning, support bundles and hardware lifecycle) is implemented and licence-gated, but **the Technician edition
is not sold yet** — see [`FEATURE_TIERS.md`](FEATURE_TIERS.md). **[TO CONFIRM]** whether and when it is offered is
a business decision.

Enterprise is not built. Intended scope is a signed MSI, air-gapped activation, multi-machine report
aggregation, a local fleet dashboard, bulk deployment scripts, audit log export, compliance baseline and drift
detection, a runbook policy engine, a local named-pipe API, a custom operation SDK, and SMART and hardware
lifecycle prognostics. Enterprise keys will unlock everything Pro does. Activation stays offline.

## Fair use and honesty

- WinTune ships **unsigned**. Windows SmartScreen will warn on first run. Verify the published SHA-256.
- The licence gate is tamper-**resistant**, not tamper-proof. This is a deliberate consequence of having no
  server. See [`LICENSING.md`](LICENSING.md).
- **[TO CONFIRM]** Support commitments for paid tiers, and whether an SLA or bespoke work is offered, are
  business decisions.
- Roadmap priority is influenced by GitHub issues and public polls, not by who paid more.

## Selling it yourself

You may resell, bundle or white-label WinTune under your own name. The WinTune name and artwork are not part of
what you get — see [`../TRADEMARK.md`](../TRADEMARK.md). **[TO CONFIRM]** Whether the Enterprise tier includes
a white-label option for MSPs is a business decision that has not been made; at the Free and Pro tiers you must
present it as a fork based on WinTune under Apache-2.0.