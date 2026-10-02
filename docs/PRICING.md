# Pricing and commercial terms

## Tiers

| | Free | Pro | Enterprise |
|---|---|---|---|
| **Price** | $0 | $49 one-time | $299 one-time (per organisation) |
| **Licence** | Apache-2.0 | Per user | Per organisation |
| **Commercial use** | Not permitted without reading the Apache terms | Permitted | Permitted |
| **Machines** | Unlimited | Unlimited | Unlimited internal machines |
| **Updates** | While the project ships them | Lifetime | Lifetime |
| **Support** | GitHub issues | Documentation only | Documentation only |
| **Subscription** | — | None | None |

**There is no subscription and nothing expires.** A customer who buys Pro in 2026 keeps working in 2036.

## Why one-time

WinTune runs entirely on the customer's machine. It makes no API calls, hosts no service, and runs no background
daemon, so there is no recurring cost to pass on. Charging monthly for a local binary would be charging for
something that is not being consumed.

## What the free tier will never lose

The following are permanent, in every tier, regardless of what is added later:

1. The safety model — path allowlist, UAC boundary, reparse protection, elevation allowlist.
2. Zero telemetry.
3. Full offline operation.
4. All 22 base maintenance operations.
5. JSON, HTML and TXT reports.
6. No registry cleaning, by policy.
7. No nag screens.
8. No crippling of the free tier.
9. No advertising.
10. No user accounts.

These are not aspirations. They are enforced in ungated code paths and covered by tests, so putting one behind a
licence check breaks the build instead of shipping.

## What Pro actually adds

Automation and reporting depth, not more maintenance power. Every repair, cleanup and diagnostic WinTune can do
is already available to everyone:

- Silent CLI, headless runs, and documented exit codes for CI.
- JSON runbook profiles and batch queues.
- Windows Task Scheduler integration.
- Custom cleanup targets, under the same safety guards.
- Cross-root duplicate scanning, including network shares.
- PDF executive reports.
- Before/after benchmark snapshots.
- SHA-256 + HMAC signed report bundles.
- CSV/JSON history export and report-to-report diffing.

## Enterprise

Not built. Intended scope is a signed MSI, air-gapped activation, multi-machine report aggregation, a local fleet
dashboard, bulk deployment scripts, audit log export, compliance baseline and drift detection, a runbook policy
engine, a local named-pipe API, a custom operation SDK, and SMART and hardware lifecycle prognostics.

Enterprise keys will unlock everything Pro does. Activation stays offline.

## Fair use and honesty

- WinTune ships **unsigned**. Windows SmartScreen will warn on first run. Verify the published SHA-256.
- The licence gate is tamper-**resistant**, not tamper-proof. This is a deliberate consequence of having no
  server. See [`LICENSING.md`](LICENSING.md).
- Support is documentation-only for paid tiers. If you need an SLA or bespoke work, that is a conversation, not
  a feature that is silently withheld.
- Roadmap priority is influenced by GitHub issues and public polls, not by who paid more.

## Selling it yourself

You may resell, bundle or white-label WinTune under your own name. The WinTune name and artwork are not part of
what you get — see [`../TRADEMARK.md`](../TRADEMARK.md). Enterprise tier includes a white-label option for MSPs;
at the Free and Pro tiers you must present it as a fork based on WinTune under Apache-2.0.