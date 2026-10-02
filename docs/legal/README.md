# Legal documentation

This folder is the single place to look for WinTune's legal and compliance documents. Everything here is
written to be readable by someone who is not a lawyer, and to be specific about what WinTune does and does
not promise. None of it is legal advice.

## Which document governs what

| Document | Answers |
| --- | --- |
| [`LICENSE`](../../LICENSE) | What you are allowed to do with the code. The Apache License 2.0, unmodified. |
| [`NOTICE`](../../NOTICE) | Who owns the copyright, and the attribution that must travel with redistributed builds. |
| [`DISCLAIMER.md`](DISCLAIMER.md) | Comprehensive warranty disclaimers and limitation of liability for high-risk system operations. |
| [`TERMS_OF_SERVICE.md`](TERMS_OF_SERVICE.md) | Permissible use, local-first guarantee, and corporate governance agreement. |
| [`TRADEMARK.md`](../../TRADEMARK.md) | What you may and may not do with the WinTune name and artwork. Not covered by the code licence. |
| [`CONTRIBUTING.md`](../../CONTRIBUTING.md) | The terms contributions are accepted under. |
| [`CODE_OF_CONDUCT.md`](../../CODE_OF_CONDUCT.md) | Behaviour expectations for anyone interacting with the project. |
| [`SECURITY.md`](../../SECURITY.md) | How to report a vulnerability, what is in scope, and the properties the project claims. |
| [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) | Third-party code and tools that are bundled with, or invoked by, WinTune. |
| [`REDISTRIBUTION.md`](REDISTRIBUTION.md) | What you must carry and disclose if you ship WinTune or a modified build. |
| [`../PRIVACY.md`](../PRIVACY.md) | What data leaves the machine, and what does not. |

## Licence: Apache License 2.0

WinTune is licensed under the Apache License 2.0. This section records why, so the choice does not have to
be re-litigated later.

### Why Apache-2.0 rather than MIT

Both licences are permissive, and both permit commercial use, closed-source redistribution and
sublicensing, so nothing about adoption is lost by choosing Apache-2.0. Apache-2.0 adds four things that
matter for a tool in this category:

1. **An express patent grant (Section 3).** MIT grants copyright rights and says nothing about patents,
   leaving every downstream user to rely on an implied licence that may or may not exist. WinTune's most
   valuable engineering is in *how* it elevates safely — the allowlisted binary, the payload-as-argument
   design, and the refusal rules. Under MIT a contributor keeps the patent rights over the very security
   fix that users depend on. Under Apache-2.0 every contributor grants a royalty-free patent licence for
   their contribution, and that grant terminates for anyone who attacks others with a patent claim over the
   work.
2. **An explicit trademark reservation (Section 6).** WinTune ships a name, an icon and a generated wordmark,
   and is distributed from a public download page. Section 6 states plainly that the licence does not grant
   trademark rights, which is what lets [`TRADEMARK.md`](../../TRADEMARK.md) exist as a real policy rather
   than an assertion.
3. **A stronger disclaimer for an inherently risky tool (Sections 7 and 8).** WinTune resets the TCP/IP
   stack, rebuilds the Windows Update store, runs `DISM` and `SFC`, and deletes files with administrator
   rights. Apache-2.0 adds "You are solely responsible for determining the appropriateness of using or
   redistributing the Work and assume any risks associated with Your exercise of permissions under this
   License", which MIT does not contain in those terms.
4. **A NOTICE mechanism, and a duty to disclose modifications (Section 4).** For a tool that runs elevated
   on other people's machines, keeping the provenance of a redistributed binary visible is a safety
   property, not paperwork. Apache-2.0 obliges a redistributor to carry the licence, to preserve the NOTICE
   attribution, and to mark modified files as modified.

Trade-offs accepted:

- Apache-2.0 is not compatible with GPLv2-only code. WinTune has no GPLv2-only dependency — the application
  has no NuGet dependencies at all, and the test-only packages are MIT and Apache-2.0 — so this costs
  nothing here.
- Apache-2.0 places slightly more obligation on a redistributor than MIT does. That is the intended effect,
  and [`REDISTRIBUTION.md`](REDISTRIBUTION.md) spells it out.
- Apache-2.0 is longer, and it is not the licence most casual readers have memorised. [`NOTICE`](../../NOTICE)
  and this folder exist to compensate.

### Relicensing record

- **Up to and including the 2.0.0 release, WinTune was published under the MIT License.**
- **From this commit onward, the project is licensed under the Apache License 2.0.**
- Releases and source snapshots published under MIT **remain MIT** for those artifacts. An open-source
  licence already granted cannot be withdrawn retroactively, and nothing in this change tries to withdraw
  it.
- The change was made by the copyright holder of the code in this repository.

If you already hold an MIT-licensed build, you may keep using and redistributing it under MIT. New builds
taken from this repository are Apache-2.0.

### Compatibility

| If you want to... | Apache-2.0 lets you |
| --- | --- |
| Use WinTune internally at a company, including a for-profit one | Yes |
| Modify it and keep your modifications private | Yes |
| Ship it inside a closed-source product | Yes |
| Sell a product that includes it | Yes, subject to [`TRADEMARK.md`](../../TRADEMARK.md) |
| Combine it with GPLv3 code | Yes |
| Combine it with GPLv2-only code | No |
| Re-license your own fork under different terms | Only if you hold the copyright in every part you keep |

## Copyright ownership

The copyright holder is stated in [`NOTICE`](../../NOTICE). Two things are worth confirming once, because
they are cheap to check now and expensive to untangle later:

1. **Employer or client ownership.** If any part of this code was written on employer time, with employer
   equipment, or under a contract that assigns work product to someone else, that party may own it. A
   licence grant can only be made by whoever actually owns the rights.
2. **Contributor identity.** Commits in this repository have been made under more than one author name and
   address. They should all resolve to the same rights holder. If a commit came from someone else, that
   contribution is covered by the terms in [`CONTRIBUTING.md`](../../CONTRIBUTING.md), and their attribution
   belongs in [`NOTICE`](../../NOTICE).

## Not legal advice

These documents were written by the project's maintainers, not by a lawyer, and they describe the project's
own intent. They create no obligation on the maintainers, and they reduce no right granted by the
[Apache License 2.0](../../LICENSE). If you need certainty for a commercial or enterprise deployment,
obtain your own advice — the [LICENSE](../../LICENSE) and the verbatim texts it incorporates are the
authoritative documents, not this folder.

## Open items

These are known gaps, recorded here rather than left implied:

- Confirm the two ownership points in "Copyright ownership" above.
- Correct the copyright line in [`NOTICE`](../../NOTICE) if the rights holder is not the name printed there.
- The shipped installer does not yet carry the bundled .NET runtime's licence and third-party notices. See
  the status note in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
- The installer now shows a licence page and installs `LICENSE`, `NOTICE` and the notices files. That
  change is declarative only until someone rebuilds the installer with Inno Setup and confirms it.
- GitHub's repository sidebar picks up the licence from `LICENSE`. It will report Apache-2.0 after this
  change is pushed; if it still says MIT, re-check that `LICENSE` was committed unmodified.

