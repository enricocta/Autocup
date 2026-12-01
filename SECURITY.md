# Security & Media Safety Policy

Autocup interacts directly with removable storage volumes (`FSCTL_LOCK_VOLUME`, `IOCTL_STORAGE_EJECT_MEDIA`, and `Win32_Volume.Format`).

- **Auto-Format Safeguards:** Formatting is disabled by default globally and requires an explicit per-card whitelist plus zero-error SHA-256 read-back verification.
- **Volume Guards:** OS system drives (`Environment.SystemDirectory`) and non-removable drives (`DriveType != DriveType.Removable`) are strictly rejected at multiple layers.
- Please report any safety bypasses or vulnerabilities via GitHub Security Advisories rather than public issues.
