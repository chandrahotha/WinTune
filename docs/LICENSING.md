# Licensing

WinTune ships as **one binary** in every tier. Pro and Enterprise code paths are present in every copy and are
unlocked at run time by a locally verified key. There is no separate Pro download, no activation server, and no
account.

## What is and is not gated

| Always free, in every tier | Pro |
|---|---|
| All 46 Community maintenance operations | Silent CLI and headless runs |
| The full safety model | Scheduled maintenance |
| The cockpit, themes, DPI scaling and accessibility | Custom runbook profiles |
| JSON, HTML and TXT reports | PDF executive reports |
| Zero telemetry, no cloud service, no account | PDF executive reports |
| No registry cleaning | Benchmark snapshots |
| | History export and report comparison |
| | Custom cleanup targets |
| | Advanced (cross-root) duplicate scanning |
| | Application lifecycle, privacy and recovery operations |

The Technician operation set (14 operations: package and publisher trust, signed runbooks, fleet aggregation,
machine inventory and selection, remediation certificates, governance, approvals, checklists, batch planning,
support bundles and hardware lifecycle) is implemented and gated but not sold as an edition yet — see
[`FEATURE_TIERS.md`](FEATURE_TIERS.md).

A paid feature is never hidden or disabled in the interface. Clicking one explains what a license would unlock,
which is not a nag screen.

## Activating

Activation is entirely local. Nothing is sent anywhere, and it works on an air-gapped machine.

```powershell
# Check the current license
WinTune.exe --license-status

# Verify a key without installing it
WinTune.exe --license-status WT1-LIC1...

# Install
WinTune.exe --license-install WT1-LIC1...
```

In the cockpit: copy the key to the clipboard, then use **INSTALL LICENSE** in the AUTOMATION category or the
**LICENSE & PRO** tab. **CHECK LICENSE** re-reads the local state and **REMOVE LICENSE** returns to Community.

The key is stored at `%LOCALAPPDATA%\WinTune\license.key`. Remove it with
`WinTune.exe --license-remove`, or **REMOVE LICENSE** from the cockpit.

## Key format

```
WT1-LIC1<base64url(payload)>.<base64url(HMAC-SHA256(payload))>
```

The payload is JSON carrying the tier, the licensee, the issue time and an optional expiry. The signature is
verified against the build's own signing secret with `HMACSHA256` and a fixed-time comparison.

| Prefix | Meaning |
|--------|---------|
| `WT1-` | Every WinTune key starts with this. |
| `LIC1` | License version. |

Malformed keys, keys with a broken signature, keys edited after issue, and expired keys are all rejected with a
specific reason rather than a bare failure.

## How strong is this?

**Be precise about this, because it is a real limitation rather than a marketing detail.**

The signing secret lives in the shipped binary. That means:

- A customer cannot be locked out by an unreachable server, a shut-down product or a lost network. **Good.**
- Anyone who patches the binary can bypass the gate entirely. **This is tamper-resistance, not tamper-proofing.**

That trade-off is deliberate. A server-backed licence system would mean accounts, a network call on every launch,
and a vendor that can switch a customer off — which would break the air-gapped and zero-backend promises that the
product is built on.

The consequence for the design is that **the promises that matter are not left to the licence check**. The safety
model, telemetry freedom, offline operation, the 46 Community operations and the report formats are enforced in code
paths that no licence check guards. `SafetyBoundaryTests` and `ServiceContainerIntegrationTests` assert this, so a
future change that put a sacred rule behind the gate would fail the build rather than ship quietly.

## Tiers

Prices are **[TO CONFIRM]** — see [`../LEGAL-INFO-REQUIRED.md`](../LEGAL-INFO-REQUIRED.md). The shipped reality
is what the tiers contain, not what they cost:

| | Free | Pro | Enterprise |
|---|---|---|---|
| Price | $0 | [TO CONFIRM] one-time | [TO CONFIRM] — not built yet |
| Licence | Apache-2.0 | Per user, commercial use allowed | Per organisation, unlimited internal machines |
| Community operations | All | All | All |
| Automation & reporting | — | Included | Included |
| Fleet, compliance, SDK | — | — | Not built yet |
| Support | GitHub issues | [TO CONFIRM] | [TO CONFIRM] |

Both paid tiers are one-time purchases. There is no subscription and no renewal.

## Issuing a key

Keys are minted offline by the maintainer, out of band. Issuance lives in the internal
`LicenseKeyIssuer`; the runtime verifier (`ProLicensingService`) only ever verifies, so the shipped
product's public API cannot grant an edition to itself:

```csharp
var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Customer Name");                      // never expires
var expiring = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Customer Name",
    DateTimeOffset.UtcNow.AddYears(1));                                                   // with an expiry
```

`CreateKey` refuses `ProTier.None` and `ProTier.Community`, because a "free key" would be a
contradiction — there is nothing for it to unlock.

### The limit, stated plainly

The key format is HMAC-SHA256 over a JSON payload, verified with a secret compiled into the
application. That makes a key **tamper-evident**: editing the tier, expiry or seat count invalidates
the signature, and a test asserts that. It does **not** make it tamper-proof, because the secret that
verifies is the same one that signs and both ship in the binary.

This is not DRM and is never described as such. The fix is asymmetric signing — the product carries
only a public key, and issuance happens in a tool that is not shipped. `ProLicensingService` is
already shaped for that change, so it is confined to `LicenseKeyIssuer`, and it is required before
Technician or Enterprise sales rather than after.

## Enterprise

Not built. When it is, activation stays offline (air-gapped mode is an explicit requirement), and Enterprise
keys will unlock everything Pro does plus the fleet and compliance features. See
[`plans/003-enterprise-tier.md`](../plans/003-enterprise-tier.md).

## Refunds and support

Paid tiers are sold as-is with documentation-only support. There is no SLA. See
[`docs/legal/TERMS_OF_SERVICE.md`](legal/TERMS_OF_SERVICE.md).