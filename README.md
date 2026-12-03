# CryoFile

A lightweight, native Windows desktop utility built with C# and WPF (.NET 10 LTS) to monitor virtual memory pressure, inspect NVMe/SSD wear and total bytes written, move or resize `pagefile.sys`, optimize RAM usage, and self-update securely from GitHub Releases.

## Why CryoFile

- **Prevent out-of-commit crashes (`0x8007000E`):** Games and D3D12 workloads can crash when total committed memory exceeds `Physical RAM + Page File`. CryoFile monitors RAM, Commit Charge, and Windows Memory Lists (`Modified` / `Standby`) in real time.
- **Reduce primary M.2 SSD wear:** When RAM fills up, Windows pages heavily to `C:\pagefile.sys`. CryoFile displays each physical disk's remaining health (%) and total data written (GB/TB) so you can move `pagefile.sys` onto a secondary drive.
- **Low RAM & Zero VRAM Overhead:** Runs WPF in `SoftwareOnly` render mode (avoiding ~25 MB of GPU VRAM surfaces while gaming), uses .NET DATAS GC (`GarbageCollectionAdaptationMode=1`, `RetainVMGarbageCollection=false`), and trims idle working set via `MemoryTrimService`.

## Features

- **Live Memory & Page File Monitor (2s polling, 10s when minimized):**
  - Displays `RAM Used` and `Commit Charge` with flat semantic usage bars (green, amber >= 80%, red >= 92%).
  - Shows active session `pagefile.sys` usage, peak MB, `Modified` / `Standby` RAM (`NtQuerySystemInformation`), CryoFile's own working set with a **Trim RAM** button, and next-boot configured status (`Enabled (Auto)`, `Enabled (Custom)`, or `Disabled`).
- **Disks Health & Total Written Reader:**
  - Maps physical disks (`MSFT_PhysicalDisk` + volume `IOCTL_STORAGE_GET_DEVICE_NUMBER`) to drive letters (`C:`, `E:`, etc.).
  - Reads NVMe SMART/Health Log (`0x02`) via `IOCTL_STORAGE_QUERY_PROPERTY` for remaining health %, temperature (°C), power-on hours, and **total data written in GB / TB**, with `MSFT_StorageReliabilityCounter` and ATA SMART fallbacks.
- **Custom Page File Size & Target Drive Picker:**
  - Choose any eligible fixed NTFS drive (>= 20 GB) with free space and disk health shown inline.
  - Interactive GB slider with numbered scale ticks and a clickable **Default** marker aligned beneath the Windows default size.
  - Quick presets (`8 GB`, `24 GB`, `32 GB`) plus an **Allow growth** toggle for fixed (`Initial == Maximum`) vs. dynamic (`Initial` to `Maximum`) sizing, with a 10 GB minimum free-space headroom guard.
- **Memory Management Tweaks:**
  - Toggle `ClearPageFileAtShutdown` and `DisablePagingExecutive` (Registry), plus live **Windows Memory Compression** (`PS_MMAgent`).
- **Hardened Self-Updater & Rollback (`ZeroNuxi/CryoFile`):**
  - Supports **Stable** and **Preview** GitHub release channels with ETag caching and rate-limit protection.
  - Automatically selects Full vs. Lite installers (when installed via Inno Setup), portable archives, or small delta patches (`CryoFile-Patch-*` / `CryoFile-Lite-Patch-*`).
  - Verifies `.sha256` checksums (`FixedTimeEquals`), Authenticode signatures (`WinVerifyTrust`), manifest paths, and ACL-protected `%ProgramData%\CryoFile` storage before applying updates, with automatic rollback restore on failure.
- **Flat Light & Dark Themes:**
  - Instant Light/Dark theme switch persisted in `%APPDATA%\CryoFile\settings.json` and synced with the native Windows DWM title bar.

## Requirements

- Windows 10 or Windows 11 (x64)
- Administrator privileges (prompted automatically on launch via `app.manifest`)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) for **Lite** builds (automatically downloaded by `CryoFile-Lite-Setup` if missing; not required for **Full Offline** builds)

## Project Architecture

```text
CryoFile/
├── VERSION                             # Semantic version source of truth (1.2.0)
├── CryoFile.csproj                     # .NET 10 WPF + DATAS GC + x64 config
├── app.manifest                        # requireAdministrator + PerMonitorV2 DPI
├── build-installer.ps1                 # Full & Lite publisher + Inno Setup packager
├── .github/workflows/release.yml       # CI verification, installers, delta patches & release
├── Installer/CryoFile.iss              # Inno Setup 6 Full Offline & Lite installer script
├── Images/CryoFile.ico                 # Multi-size application icon
├── Models/
│   ├── AppSettings.cs                  # Persisted theme, channel, and update check state
│   ├── DiskHealthInfo.cs               # Physical disk health, temp, and TBW/GB written
│   ├── DriveOption.cs                  # Eligible NTFS volume options
│   ├── MemoryTweaksState.cs            # Memory management flag state
│   └── PageFileStatus.cs               # Page file mode & MemoryTelemetry snapshot
├── Services/
│   ├── AuthenticodeVerifier.cs         # WinVerifyTrust signature validation
│   ├── DiskHealthService.cs            # NVMe IOCTL SMART + WMI Storage fallback
│   ├── MemoryTrimService.cs            # Coalesced compacting GC + EmptyWorkingSet
│   ├── MemoryTweaksService.cs          # Registry memory flags & PS_MMAgent WMI
│   ├── NativeMethods.cs                # System32-hardened Win32 P/Invoke declarations
│   ├── PageFileService.cs              # HKLM Registry, GlobalMemoryStatusEx, drive mapping
│   ├── PowerService.cs                 # Confirmed shutdown /r /t 0 invocation
│   ├── RollbackReadinessService.cs     # Read-only rollback integrity verification
│   ├── SettingsService.cs              # Atomic %APPDATA%\CryoFile\settings.json storage
│   ├── ThemeService.cs                 # Light/Dark ResourceDictionary & DWM title bar
│   ├── UpdateBackupService.cs          # SHA-256 verified rollback snapshots
│   ├── UpdateCompletionService.cs      # Post-update completion marker tracking
│   ├── UpdateInstallationService.cs    # Inno Setup vs portable install detection
│   ├── UpdateService.cs                # GitHub Releases API, downloader & apply-update.ps1
│   ├── UpdateStatusService.cs          # Persistent check outcome state
│   └── UpdateStorage.cs                # ACL-hardened %ProgramData%\CryoFile storage
├── Tests/
│   ├── VerificationTests.cs            # /test & /test-unit verification suite
│   └── UpdateVerificationTests.cs      # /test-updates verification suite
├── ViewModels/
│   ├── MainViewModel.cs                # Live monitor, slider, presets, tweaks & updates
│   └── RelayCommand.cs                 # ICommand / ICommand<T> implementations
├── Themes/
│   ├── LightTheme.xaml                 # Flat neutral slate light palette
│   └── DarkTheme.xaml                  # Flat neutral charcoal dark palette
└── Views/
    ├── MainWindow.xaml                 # Two-column flat WPF layout
    └── MainWindow.xaml.cs              # ScaleCanvas tick rendering, trim hooks & dialogs
```

## Build, Test & Package

### Build & Run Built-In Verification Suites
```powershell
dotnet build CryoFile.csproj -c Release
dotnet bin\Release\net10.0-windows\CryoFile.dll /test
dotnet bin\Release\net10.0-windows\CryoFile.dll /test-updates
```

### Build Full & Lite Installers + Portable Zips
Requires [Inno Setup 6](https://jrsoftware.org/isdl.php):
```powershell
.\build-installer.ps1 -Variant All
```
Outputs:
- `Installer\Output\CryoFile-Setup-<version>.exe` (+ `.sha256`) — Full Offline Installer
- `Installer\Output\CryoFile-Lite-Setup-<version>.exe` (+ `.sha256`) — Lite Web-Runtime Installer
- `release\CryoFile-<version>-win-x64.zip` & `release\CryoFile-Lite-<version>-win-x64.zip` (+ `.sha256`)

## Security & Contributing

- See [SECURITY.md](SECURITY.md) for the security model, update hardening, and vulnerability reporting.
- See [CONTRIBUTING.md](CONTRIBUTING.md) for build verification and contribution guidelines.
- Licensed under the [MIT License](LICENSE).
