# Contributing to CryoFile

Contributions that keep CryoFile fast, safe, and focused on Windows virtual memory, SSD wear control, and hardened updates are welcome.

## Prerequisites

- Windows 10 or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- [Inno Setup 6.3+](https://jrsoftware.org/isdl.php) (for building Full and Lite installers)
- Administrator session for running full `/test` and `/test-updates` suites

## Project Structure

- `Models/` - Data records and settings (`PageFileStatus`, `DriveOption`, `DiskHealthInfo`, `MemoryTweaksState`, `AppSettings`)
- `Services/` - System, memory trim, and update services (`PageFileService`, `DiskHealthService`, `MemoryTweaksService`, `MemoryTrimService`, `NativeMethods`, `SettingsService`, `UpdateService`, `UpdateStorage`, `UpdateBackupService`, etc.)
- `Tests/` - Built-in verification suites (`VerificationTests`, `UpdateVerificationTests`)
- `ViewModels/` - MVVM logic, timer polling, slider scale calculation, and commands (`MainViewModel`, `RelayCommand`)
- `Views/` - Flat WPF window and code-behind (`MainWindow.xaml`, `MainWindow.xaml.cs`)
- `Themes/` - Flat Light and Dark `ResourceDictionary` palettes (`LightTheme.xaml`, `DarkTheme.xaml`)
- `Installer/` - Inno Setup 6 Full & Lite installer script (`CryoFile.iss`)

## Development Guidelines

- **Keep UI flat and accessible:** Use semantic `SolidColorBrush` resources in both `LightTheme.xaml` and `DarkTheme.xaml`, and keep `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`.
- **Harden native & update boundaries:** Put all P/Invokes in `Services/NativeMethods.cs` with `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`, and maintain reparse-point/ACL/SHA-256 checks in update paths.
- **Verify before submitting:** Run the Release build, built-in test suites, and installer build:

```powershell
dotnet build CryoFile.csproj -c Release
dotnet bin\Release\net10.0-windows\CryoFile.dll /test
dotnet bin\Release\net10.0-windows\CryoFile.dll /test-updates
.\build-installer.ps1 -Variant All
```

## Pull Request Checklist

- [ ] `dotnet build CryoFile.csproj -c Release` succeeds with 0 warnings and 0 errors
- [ ] `/test` and `/test-updates` pass completely
- [ ] Both Light and Dark themes render cleanly with no missing resource keys
- [ ] `README.md` or inline doc comments updated where behavior changed
