# Installer

Run the Windows test suite and `docs\QA_MATRIX.md` first. The installer packages a published binary; it does not
prove the application is correct.

1. Build/publish the application with `scripts\publish.ps1 -Runtime win-x64`.
2. Install Inno Setup 6.x.
3. Open `WinTune.iss` in Inno Setup and build it.
4. The installer output is written to `installer\output`.

The script references the branding assets in `assets\`: `WinTune.ico` (setup icon and application icon) and `WinTune-Wizard.bmp` (wizard image). Keep that folder in place when building the installer.

`WinTune.iss` reads its payload from `..\artifacts\publish\win-x64`, so the publish step must run first.

The installer is configured as a per-user standard executable installation (`PrivilegesRequired=lowest`). Operations needing system privileges trigger Windows UAC only when the operation starts.

The installer shows the Apache License 2.0 page (`LicenseFile=..\LICENSE`, acceptance required) and installs `LICENSE`, `NOTICE`, and `docs\legal\THIRD_PARTY_NOTICES.md` next to the executable, so a redistributed install carries the licence and attribution the licence requires. Rebuild the installer with Inno Setup and confirm the licence page and the three files before publishing a release.

---

**Engineered by Digi Tracks** • [contact@digitracks.com](mailto:contact@digitracks.com) • [https://digitracks.com](https://digitracks.com)
