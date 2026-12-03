# CryoFile

A lightweight, native Windows desktop utility built with C# and WPF (.NET 10 LTS) to monitor virtual memory pressure, inspect NVMe/SSD wear and total bytes written, move or resize `pagefile.sys`, and manage Windows memory tweaks without digging through `sysdm.cpl` or `regedit`.

## Why CryoFile

- **Prevent out-of-commit crashes (`0x8007000E`):** Games and D3D12 workloads can crash when total committed memory exceeds `Physical RAM + Page File`. CryoFile monitors RAM and Commit Charge in real time so you can size virtual memory safely.
- **Reduce primary M.2 SSD wear:** When RAM fills up, Windows pages heavily to `C:\pagefile.sys`. CryoFile lets you monitor each physical disk's remaining health (%) and total data written (GB/TB) and move `pagefile.sys` onto a secondary drive.

## Features

- **Live Memory & Page File Monitor (2s polling):**
  - Displays `RAM Used` and `Commit Charge` with flat semantic usage bars (green, amber >= 80%, red >= 92%).
  - Shows active session `pagefile.sys` usage, peak MB, and next-boot configured status (`Enabled (Auto)`, `Enabled (Custom)`, or `Disabled`).
- **Disks Health & Total Written Reader:**
  - Maps physical disks (`MSFT_PhysicalDisk` + volume `IOCTL_STORAGE_GET_DEVICE_NUMBER`) to drive letters (`C:`, `E:`, etc.).
  - Reads NVMe SMART/Health Log (`0x02`) via `IOCTL_STORAGE_QUERY_PROPERTY` for remaining health %, temperature (°C), power-on hours, and **total data written in GB / TB**, with `MSFT_StorageReliabilityCounter` and ATA SMART fallbacks.
- **Custom Page File Size & Target Drive Picker:**
  - Choose any eligible fixed NTFS drive (>= 20 GB) and view available free space and disk health directly in the dropdown.
  - Interactive GB slider with numbered scale ticks and a clickable **Default** marker aligned beneath the Windows default size.
  - Quick presets (`8 GB`, `24 GB`, `32 GB`) plus an **Allow growth** toggle to switch between fixed (`Initial == Maximum`) and dynamic range (`Initial` to `Maximum`).
  - Enforces a 10 GB minimum free-space headroom guard before writing to the Registry.
- **Memory Management Tweaks:**
  - Toggle `ClearPageFileAtShutdown` (Registry) to avoid full page file wipes on every shutdown.
  - Toggle `DisablePagingExecutive` (Registry) to keep kernel/drivers in RAM (recommended for 32 GB+ systems).
  - Live toggle for **Windows Memory Compression** via WMI `Root\Microsoft\Windows\PS_MMAgent:PS_MMAgent`.
- **One-Click Toggle & Safe Reboot Banner:**
  - **Disable Page File** and **Reset to Windows Auto** (`?\pagefile.sys`) buttons automatically disable when matching the active configuration.
  - Conditional **Restart Required to Apply Changes** banner with confirmation-gated **Restart Now** (`shutdown /r /t 0`) and **Restart Later** options.
- **Flat Light & Dark Themes:**
  - Instant Light/Dark theme switch in the header, synced with the native Windows DWM title bar.

## Requirements

- Windows 10 or Windows 11 (x64)
- Administrator privileges (prompted automatically on launch via `app.manifest`)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) for framework-dependent builds (not required if published `--self-contained true`)

## Project Architecture

```text
CryoFile/
├── CryoFile.csproj
├── app.manifest                  # requireAdministrator + PerMonitorV2 DPI
├── App.xaml / App.xaml.cs        # Startup wiring & unhandled exception guard
├── Models/
│   ├── DiskHealthInfo.cs         # Physical disk health, temp, and TBW/GB written
│   ├── DriveOption.cs            # Eligible NTFS volume options
│   ├── MemoryTweaksState.cs      # Memory management flag state
│   └── PageFileStatus.cs         # Page file mode & MemoryTelemetry snapshot
├── Services/
│   ├── DiskHealthService.cs      # NVMe IOCTL SMART + WMI Storage fallback
│   ├── MemoryTweaksService.cs    # Registry memory flags & PS_MMAgent WMI
│   ├── PageFileService.cs        # HKLM Registry, GlobalMemoryStatusEx, drive mapping
│   ├── PowerService.cs           # Confirmed shutdown /r /t 0 invocation
│   └── ThemeService.cs           # Light/Dark ResourceDictionary & DWM title bar
├── ViewModels/
│   ├── MainViewModel.cs          # Live monitor timer, slider scale, presets, commands
│   └── RelayCommand.cs           # ICommand / ICommand<T> implementations
├── Themes/
│   ├── LightTheme.xaml           # Flat neutral slate light palette
│   └── DarkTheme.xaml            # Flat neutral charcoal dark palette
└── Views/
    ├── MainWindow.xaml           # Two-column flat WPF layout
    └── MainWindow.xaml.cs        # ScaleCanvas tick rendering & dialogs
```

## Build & Publish

### Build (Debug / Release)
```powershell
dotnet build -c Release
```

### Publish Single-File Executable (Framework-Dependent)
Produces a compact single-file `CryoFile.exe` (requires .NET 10 Desktop Runtime on target PC):
```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```
Output: `bin\Release\net10.0-windows\win-x64\publish\CryoFile.exe`

### Publish Self-Contained Executable (Zero Runtime Prerequisites)
```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Security & Contributing

- See [SECURITY.md](SECURITY.md) for the security model and vulnerability reporting.
- See [CONTRIBUTING.md](CONTRIBUTING.md) for build verification and contribution guidelines.
- Licensed under the [MIT License](LICENSE).
