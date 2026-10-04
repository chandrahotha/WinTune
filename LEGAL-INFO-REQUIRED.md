# LEGAL-INFO-REQUIRED — facts the owner must confirm before handover

> This file exists so that no unconfirmed business or legal claim is presented as fact anywhere in this
> repository. Each item below is a decision or a piece of information that only the product owner can
> supply. Until an item is confirmed, the documents that touch it carry a **[TO CONFIRM]** marker rather
> than an invented answer. Nothing here is legal advice.

## Commercial

- **[TO CONFIRM]** Pro and Enterprise pricing. `docs/PRICING.md` previously stated $49 / $299 one-time;
  those numbers had no confirmed owner decision behind them and are now marked. Confirm or replace them.
- **[TO CONFIRM]** Update policy for paid tiers ("lifetime"? "while supported"?) and support commitments
  (GitHub issues only? documentation-only? paid support?).
- **[TO CONFIRM]** Whether the Technician edition is sold at all, and at what terms.
- **[TO CONFIRM]** Whether a white-label / MSP option is part of any tier.
- **[TO CONFIRM]** Refund policy, if paid licences are sold.

## Entity and jurisdiction

- **[TO CONFIRM]** The legal entity (or individual) that publishes WinTune and signs its licences, its
  jurisdiction of operation, and any registration numbers required for invoicing.
- **[TO CONFIRM]** Tax treatment of paid licences (VAT/GST/sales tax) and who collects it.
- **[TO CONFIRM]** Export-control review: WinTune contains only standard .NET and Windows components and
  implements no cryptography beyond .NET's built-in HMAC/ECDSA use, but the owner must confirm whether any
  export filing applies to their distribution channel.

## Trademark

- **[TO CONFIRM]** Whether the "WinTune" name has been searched for prior conflicts in the classes the
  product is used in, and whether registration is intended. `TRADEMARK.md` currently asserts a brand policy
  and originality of the artwork; the *policy* is the project's own rule, but its enforceability depends on
  facts only the owner can confirm.
- **[TO CONFIRM]** That the artwork listed in `TRADEMARK.md` (`assets\WinTune.ico`, `WinTune-Wizard.bmp`,
  `WinTune-Icon.png`, `WinTune-Logo.png`, and the generated brand mark) is original work or properly
  licensed, with no stock-library or third-party claims attached.

## Code signing and distribution

- **[TO CONFIRM]** Procurement of a real code-signing certificate (OV or EV), the signing identity it will
  carry, and the timestamp service to be used. **Until this is done, release binaries remain unsigned and
  SmartScreen will warn on first run** — this is the largest open release blocker.
- **[TO CONFIRM]** The owner decision on the Microsoft Store / MSIX path: `docs/MSIX.md` documents the
  package identity questions that have **not** been validated on a real Store build
  (`%LOCALAPPDATA%\WinTune` data and `schtasks.exe` registration inside the package identity).
- **[TO CONFIRM]** Account ownership for: GitHub repository and settings, the winget manifest submission
  channel, the code-signing certificate vendor, and any future Store account. Each is an operational
  credential that must not default to a personal account nobody else can recover.

## Licensing mechanics

- **[TO CONFIRM]** Before any public release: **rotate the embedded HMAC licence-signing secret** in
  `ProLicensingService`. The current secret ships in the binary and invalidates all keys issued before the
  rotation; the owner must decide whether any keys exist in the wild that must survive.
- **[TO CONFIRM]** The issuer process for paid keys (who mints them, where the signing secret used for
  issuance is stored, how a customer receives a key).

## Privacy and data

Nothing to confirm about collection: WinTune keeps all data local, sends nothing to any service, and
`docs/PRIVACY.md` documents that posture. The owner should confirm only that the published `PRIVACY.md`
matches how they intend to run releases (for example, that release assets are hosted where the document says
they are).

## Support and community

- **[TO CONFIRM]** The support channel for the free tier (GitHub issues is the documented default).
- **[TO CONFIRM]** The response expectations, if any, the owner is prepared to commit to in writing.

---

When an item above is confirmed, update this file and the corresponding **[TO CONFIRM]** marker in the
affected document in the same change, so the two can never disagree.
