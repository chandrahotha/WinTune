# Redistribution

WinTune is licensed under the [Apache License 2.0](../../LICENSE). You may redistribute it, modified or not,
commercially or not, in source or binary form. This file is the short version of what that requires, so you
do not have to read the licence hunting for the parts that apply to you.

It is a convenience summary. If it and the [LICENSE](../../LICENSE) disagree, the LICENSE governs.

## If you redistribute WinTune source

You must:

- Include a copy of the [LICENSE](../../LICENSE).
- Keep every existing copyright, patent, trademark and attribution notice in the files you keep.
- Include the contents of [NOTICE](../../NOTICE), or reproduce its attribution in your own NOTICE file if
  you distribute one.
- Add a `NOTICE` file of your own if your version adds attribution requirements.
- Mark any file you changed as changed. A line in the file header, or a section in your `NOTICE`, is enough.

You do not have to:

- Publish your modifications. Apache-2.0 has no copyleft requirement.
- Ask permission.
- Pay anything.

## If you redistribute a WinTune binary

Everything above, plus:

- Ship the `LICENSE` file where the user can find it. Do not strip it out of an installer.
- If you built it yourself and changed any behaviour, say so plainly wherever you describe the download.
  For a maintenance tool that runs elevated on someone's machine, a person who downloads a modified build
  needs to know it is not the official one.

## If you are the person running the installer

Nothing here restricts you. Redistribution obligations land on whoever distributes, not on whoever installs.
If you got WinTune from somewhere other than
[the releases page](https://github.com/chandrahotha/WinTune/releases), the build is unofficial, and this
project does not vouch for its contents.

## What the licence does not cover

- **The name and artwork.** Apache-2.0 Section 6 grants no trademark rights. See
  [TRADEMARK.md](../../TRADEMARK.md).
- **Any warranty.** See Sections 7 and 8 of the LICENSE.
- **Third-party components carried inside the build.** See
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Those have their own terms, and one of them — the
  bundled .NET runtime — requires notices that the current installer does not yet carry.

## Checklist before you publish a build

- [ ] `LICENSE` is present in the artifact or archive.
- [ ] `NOTICE` is present, or its attribution is reproduced in your own `NOTICE`.
- [ ] Everything you changed is marked as changed.
- [ ] The applicable entries in `docs/legal/THIRD_PARTY_NOTICES.md` are present, and you have dealt with the
      outstanding .NET runtime notice item recorded there.
- [ ] You are not using the WinTune name or icon in a way [TRADEMARK.md](../../TRADEMARK.md) forbids.
- [ ] You have not implied that the maintainer endorses or supports your build.
