# Launch copy

Ready-to-paste. **One post each, then walk away.** Do not reply to every comment, do not repost, and do not
edit the title after submission where a subreddit discourages it.

Post these **after** the Winget manifest is merged — a launch post that sends people somewhere they cannot install
from wastes the traffic.

---

## Reddit — r/sysadmin

**Title**
> Built a local-first Windows maintenance suite (C#/.NET/WPF, Apache-2.0, zero telemetry) — free, no accounts, no ads

**Body**
> I'm not a Windows internals engineer. I built this with AI assistance over a few evenings and I'd rather have
> sysadmins tear it apart than take a silent promotion.
>
> **What it is:** a native Windows diagnostics and maintenance app. 46 operations across diagnostics, cleanup,
> repair, storage and system health.
>
> **The parts I'd argue about:**
>
> • **Diagnose before remediation.** Diagnosis is separate and read-only. Nothing changes until you choose to
>   change it, and a risky repair escalates from the weakest step instead of starting with the strongest.
>
> • **Verified repairs.** After DISM/SFC, service restarts, or a Winsock reset, it re-reads the actual service
>   state and CIM instances to confirm the fix. I was tired of "optimizers" that print a progress bar and claim
>   success. If a fix can't be verified, it reports that rather than claiming it worked.
>
> • **Runs as a normal user.** Least privilege: UAC is requested per operation, only when needed, and the UI
>   tells you how many prompts you're about to get.
>
> • **Zero telemetry, no cloud service, no account, no accounts.** The only outbound request in the whole app is an optional
>   connectivity probe during network diagnostics.
>
> • **No registry cleaning.** Deliberately, and it's a hard rule in the codebase. Arbitrary registry deletion
>   doesn't help modern Windows and can break it.
>
> • **Hard data boundaries.** Deletion goes through an allowlist, is symlink/junction-aware, and never touches
>   documents, the desktop, downloads, browser passwords or cookies, or Docker volumes. There are tests
>   asserting this.
>
> **What it won't do:** background services, "boost" modes, placebo counters, ads, upsells, or an account.
>
> Source: github.com/chandrahotha/WinTune (Apache-2.0). The suite has more than 1,000 test methods, and it
> includes assertions that the safety model cannot be quietly gated behind a licence.
>
> I'd genuinely like to be told where this is wrong. The elevated-script handling and the file-deletion
> allowlist are the parts I expect scrutiny on.

*Note: check the subreddit's self-promotion rule before posting. If self-posts are barred, ask for permission or
skip it — do not work around it.*

---

## Hacker News — Show HN

**Title**
> Show HN: WinTune – Local-first Windows maintenance suite (C#/.NET/WPF, no telemetry, Apache-2.0)

**Text**
> WinTune is a Windows diagnostics and maintenance app I built to replace the "PC optimizer" category, which
> mostly does placebo counters and blind registry edits.
>
> Three design decisions drove it:
>
> 1. **Diagnose, then remediate.** Read-only analysis first; you choose what changes.
> 2. **Verify, don't claim.** Repairs are confirmed by re-reading real service state and CIM instances.
> 3. **Local-first, permanently.** No telemetry, no accounts, no backend. Single-file self-contained binary.
>
> It's C#/.NET 10/WPF, bundles one managed SQLite dependency and needs no separate runtime or service (the PDF
> writer is hand-rolled against base-14 fonts), has more than 1,000 test methods, and is Apache-2.0.
>
> Not a Windows internals expert here — happy to be corrected. The elevated-command boundary and the deletion
> allowlist are the parts most likely to have real problems, and I'd like to know about them.

---

## Reddit — r/Windows11, r/software, r/opensource

Adapt the above. Lead with the user-facing outcome rather than the engineering:

> Free, open-source Windows maintenance app that diagnoses before it changes anything and verifies its own repairs.
>
> No account, no telemetry, no ads, no "PC boost" mode. It tells you what's wrong, asks before touching anything
> that needs admin rights, and then confirms the fix actually worked.
>
> It deliberately does *not* clean the registry, doesn't touch your documents or browser passwords, and never
> touches Docker volumes.
>
> github.com/chandrahotha/WinTune — Apache-2.0, ~70 MB, one file.

One post per subreddit. Do not cross-post the same text more than once.

---

## Dev.to — permanent article

**Title**
> I built a Windows maintenance suite in an evening with AI — here's what held up and what didn't

This is the piece that keeps earning inbound for years, so write it as engineering rather than marketing. The
structure that works:

1. **The category problem.** Why most "PC optimizers" are placebo counters and blind registry edits.
2. **The three invariants** and why each one is a design constraint, not a feature.
3. **What AI assistance was genuinely good for** — boilerplate, test scaffolding, XAML, the PDF byte-writer.
4. **What it got wrong, specifically.** Real examples: severity enums whose declaration order made a *fixed*
   finding compare as a regression; a `JsonElement.TryGetProperty` that throws on a string element; a scheduler
   command line that could be injected through a task name. Each found by a test that asserted the wrong thing
   first.
5. **The tamper-resistance vs. tamper-proofing distinction**, and why a no-server product has to accept it.
6. **What I would do differently.**

The mistakes section is the whole article. Engineering posts that only describe successes get ignored; posts that
show what went wrong get bookmarked.

---

## AlternativeTo

> **Tagline:** Local-first Windows maintenance. No telemetry, no ads, no accounts. Diagnose before remediation, and verify every repair.

Add as an alternative to: **CCleaner**, **BleachBit**, **Advanced SystemCare**, **Glary Utilities**, **Wise Disk Cleaner**.

Feature comparison rows to fill in honestly — win where you genuinely win, lose where you do:

| | WinTune | Typical cleaner |
|---|---|---|
| Telemetry | None | Often yes |
| Accounts required | No | Varies |
| Registry cleaning | Never, by design | Common |
| Verifies its own repairs | Yes | Rarely |
| Offline operation | Core operation needs no cloud service and no account | Varies |
| Price | Free, Apache-2.0 | Freemium |

---

## Product Hunt

**Tagline:** Diagnose before remediation. Verify every repair. Zero telemetry.

Launch **only after** Winget is live, so the listing has real install numbers. Prepare:

- Logo: 240×0 or 1:1, transparent PNG
- Gallery: the cockpit, the findings list, a before/after benchmark, the elevation prompt
- First comment: the honest positioning, including "the free tier is the product; a [TO CONFIRM] one-time price
  adds unattended runs"
- Maker comment within the first hour, then step away

You get one shot. Spend it when the install path is frictionless.

---

## Slant

Add to "Best Windows cleaner" and related lists. Short blurb:

> Local-first Windows maintenance suite. Diagnose-first workflow, verified repairs, zero telemetry, no accounts.
> Free and open source.

---

## What to do with comments

- Report a real bug → thank them, open an issue, link it, tell them when it is fixed.
- "How is this different from CCleaner?" → answer the honest difference: no placebo counters, no registry
  cleaning, verified repairs, zero telemetry, Apache-2.0.
- "Does it phone home?" → no. The only outbound requests WinTune itself originates are the connectivity checks
  described in `docs/PRIVACY.md`; Windows tools it invokes may contact Microsoft on their own.
- "Is the free tier crippled?" → no, and the tests enforce it. Point at the sacred rules.
- Hostile or arguing for the sake of it → do not reply. One post each, then walk away.