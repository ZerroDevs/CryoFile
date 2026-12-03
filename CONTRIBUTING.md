# Contributing to CryoFile

Contributions that keep CryoFile fast, safe, and focused on Windows virtual memory and SSD wear control are welcome.

## Prerequisites

- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Administrator session for testing live Registry writes, WMI `PS_MMAgent`, and `\\.\PhysicalDriveN` IOCTLs

## Project Structure

- `Models/` - Immutable records and enums (`PageFileStatus`, `DriveOption`, `DiskHealthInfo`, `MemoryTweaksState`)
- `Services/` - System integrations (`PageFileService`, `DiskHealthService`, `MemoryTweaksService`, `PowerService`, `ThemeService`)
- `ViewModels/` - MVVM logic, live monitor `DispatcherTimer`, slider scale calculation, and commands (`MainViewModel`, `RelayCommand`)
- `Views/` - Flat WPF window and code-behind (`MainWindow.xaml`, `MainWindow.xaml.cs`)
- `Themes/` - Flat Light and Dark `ResourceDictionary` palettes (`LightTheme.xaml`, `DarkTheme.xaml`)

## Development Guidelines

- **Keep UI flat and accessible:** Use semantic `SolidColorBrush` resources defined in both `LightTheme.xaml` and `DarkTheme.xaml`. Avoid gradients and ensure readable contrast in both themes.
- **Validate system boundaries:** Guard all Registry, WMI, and Win32 IOCTL calls against invalid inputs, missing hardware counters, and insufficient disk space.
- **Preserve modularity:** Keep system I/O in `Services/` and UI state in `ViewModels/`; avoid placing business logic in code-behind.
- **Verify before submitting:** Run a Release build and single-file publish check:

```powershell
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

## Pull Request Checklist

- [ ] `dotnet build -c Release` succeeds with 0 warnings and 0 errors
- [ ] Both Light and Dark themes render cleanly with no missing resource keys
- [ ] New system interactions handle permission and hardware fallback errors gracefully
- [ ] `README.md` or inline doc comments updated where behavior changed
