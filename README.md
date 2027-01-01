# System Mania

A Windows desktop app that inventories the drivers and firmware on your PC, shows the installed
version of each, and finds, explains and installs available updates.

## What it does

- **Inventory** – lists every driver and firmware component (UEFI firmware, BIOS, NVMe/SATA drive
  firmware) with its current version, date and provider.
- **Scan for updates** – checks Windows Update (including optional drivers) and LVFS, the open
  service where PC and drive makers publish their own firmware.
- **Release notes** – shows the description, details and links for each update.
- **Install** – downloads and installs the Windows Update items you tick, optionally creating a
  system restore point first. Manufacturer firmware packages are downloaded and checksum-verified
  for you to apply with the maker's tool.
- **Update history** – lists the drivers that have been updated, with each one's version history,
  and notes which updates were installed through System Mania. Windows keeps only a short log, so
  the app saves what it finds on every run and the history builds up over time.
- **Earlier driver versions** – from the update history, an earlier version of a driver can be
  installed again when Windows still holds it, for when a new driver causes trouble.
- **Home** – a health score out of 100 with the reasons behind it, a timeline of everything on
  record, and a monthly report saved as a web page.
- **Updates of System Mania itself** – “Updates…” at the top sets when it looks for them: as it starts, and daily, weekly
  or monthly while it is left open.
- **App Mania** – updates for installed programs through winget.
- **Disk Mania** – details of each disk, live activity, speed tests judged against each drive's
  rating, a life forecast, and where the space went (folder sizes, largest and duplicate files).
- **Benchmark Mania** – CPU, memory and GPU benchmarks saved over time, "what changed?" when a
  score falls, before-and-after comparison, a stress test, and comparison with results other
  people shared (`community-results.json`).
- **Performance Mania** – startup items, background services, registry, junk files, boot time,
  power settings and profiles, with a history of every change and undo.
- **Monitor Mania** – live readings, thermal throttling detection, resource alerts, battery
  health and a mini monitor.
- **Crash Mania** – blue screens, crashes and freezes, with what changed beforehand.
- **Network Mania** – tests each leg of the connection and its speed.
- **Security Mania** – a read-only check of the PC's protection.
- **Themes** – follows Windows, light, dark, any Theme Mania theme, or whichever theme
  Theme Mania last applied. The themes are read from Theme Mania's own list, so new ones appear by themselves;
  `--theme <name>` on the command line overrides it.
- **Self-updating** – on start-up the splash screen checks this repository's releases and installs
  a newer version of System Mania automatically.

## Install

Download `SystemMania-win-Setup.exe` from the
[latest release](https://github.com/mdoggett76/system-mania/releases/latest) and run it.
It installs for the current user, with no administrator rights needed. The installer is not
code-signed, so Windows SmartScreen may ask you to confirm.

Requires Windows 10 or 11 (64-bit). Administrator rights are requested only when you choose to
install driver updates.

## Build

Requires the .NET 10 SDK. The code shared with the other Mania programs is a git submodule in `common`.

```powershell
git submodule update --init      # once after cloning, and after pulling
dotnet build -c Release          # build
dotnet test tests/SystemMania.Tests  # open every screen without a display
.\build-installer.ps1            # build the installer into .\Releases
```

## Releasing a new version

1. Raise `<Version>` in `SystemMania.csproj`.
2. Run `.\build-installer.ps1`.
3. Create a GitHub release tagged `v<version>` and attach every file from `.\Releases`.

Installed copies pick the new version up the next time they start.
