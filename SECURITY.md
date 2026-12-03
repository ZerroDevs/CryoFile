# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| 1.2.x | Yes |
| < 1.2.0 | No |

## Security Model

CryoFile is a native Windows desktop utility written in C# and WPF (.NET 10).

- **Elevation:** Requires Administrator privileges (`requireAdministrator` in `app.manifest`) to read physical disk SMART/NVMe health via `DeviceIoControl` and write virtual memory settings under `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management` and `PS_MMAgent`.
- **Network use:** Only contacts `api.github.com` and `github.com` (`ZerroDevs/CryoFile`) for release update checks and package downloads. Zero telemetry or tracking is collected.
- **Hardened Self-Updater:**
  - Enforces HTTPS release/asset URLs and validates `.sha256` digests with `CryptographicOperations.FixedTimeEquals`.
  - Verifies digital signatures via `WinVerifyTrust` (`AuthenticodeVerifier`, rejecting tampered signatures).
  - Isolates downloads, staging, and rollback snapshots inside ACL-protected `%ProgramData%\CryoFile` directories (`Administrators`, `SYSTEM`, `TrustedInstaller` only) and blocks reparse points/junctions.
  - Validates `update-manifest.json` relative paths, Windows reserved device names, and per-file SHA-256 hashes before modifying files.
  - Refuses elevated self-updates from directories writable by unprivileged users.
- **P/Invoke Hardening:** All Win32 imports declare `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`.
- **Disk safety:** Custom Page File allocations validate that at least 10 GB of free space remains on the selected NTFS drive before writing to the Registry.

## Reporting a Vulnerability

If you discover a security issue (such as unsafe Registry/path handling, update verification bypass, ACL weakness, or IOCTL buffer handling bugs):

1. **Do not** open a public issue with exploit details.
2. Report privately via GitHub Security Advisories on the `ZerroDevs/CryoFile` repository.
3. Include affected version, reproduction steps, and expected vs. actual behavior.
