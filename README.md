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
- **Disk Mania** – details of each disk, live read/write activity, and a speed test that compares disks.
- **Benchmark Mania** – CPU, memory and GPU benchmarks, saved over time and set beside the driver
  updates made between runs.
- **Light and dark** – follows the Windows app mode setting and switches live; `--theme dark` or
  `--theme light` on the command line overrides it.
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

Requires the .NET 10 SDK.

```powershell
dotnet build -c Release          # build
.\build-installer.ps1            # build the installer into .\Releases
```

## Releasing a new version

1. Raise `<Version>` in `SystemMania.csproj`.
2. Run `.\build-installer.ps1`.
3. Create a GitHub release tagged `v<version>` and attach every file from `.\Releases`.

Installed copies pick the new version up the next time they start.
