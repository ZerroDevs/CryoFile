# Security Policy

## Supported Versions

| Version | Supported |
| --- | --- |
| 1.1.x | Yes |
| < 1.1.0 | No |

## Security Model

CryoFile is a local-only Windows desktop utility written in C# and WPF (.NET 10).

- **Elevation:** Requires Administrator privileges (`requireAdministrator` in `app.manifest`) to read physical disk SMART/NVMe health via `DeviceIoControl` and write virtual memory settings under `HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management` and `PS_MMAgent`.
- **No network activity:** CryoFile makes zero outbound network requests, collects no telemetry, and executes no external downloads.
- **System changes:** Reboot actions invoke `%SystemRoot%\System32\shutdown.exe /r /t 0` only after explicit user confirmation.
- **Disk safety:** Custom Page File allocations validate that at least 10 GB of free space remains on the selected NTFS drive before writing to the Registry.

## Reporting a Vulnerability

If you discover a security issue (such as unsafe Registry/path handling, privilege boundary bypass, or IOCTL buffer handling bugs):

1. **Do not** open a public issue with exploit details.
2. Report privately via GitHub Security Advisories on the `ZerroDevs/CryoFile` repository.
3. Include affected version, reproduction steps, and expected vs. actual behavior.
