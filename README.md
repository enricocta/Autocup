# Autocup

**Autocup** is a modern, open-source Windows desktop application built with **WinUI 3 (Windows App SDK 2.7)** and **.NET 11** for photographers, videographers, and visual creatives to automate memory card ingestion, organization, SHA-256 verification, optional formatting, and safe ejection.

## Core Capabilities
- **Automatic Volume Detection & Toast Prompts:** Detects SD, microSD, and CFexpress card insertions in real time with interactive **Backup Now / Skip** Windows App Notifications or hands-free **Full Auto** mode per card.
- **Flexible Media Filtering:** Supports **Full Content**, **Photos Only** (RAW + standard stills), **Videos Only** (`.mp4`, `.mov`, `.mxf`, `.braw`, `.r3d`, `.crm`, etc.), and **Photos & Videos** with optional sidecars (`.xmp`, `.thm`, `.xml`).
- **Customizable Date Formats & Folder Templates:** Configure presets (`mm-dd-yy`, `yy-mm-dd`, `dd-mm-yy`, `yyyy-MM-dd`, `dd.MM.yyyy`) or custom patterns and folder tokens (`{date}`, `{card_name}`, `{card_id}`, `{media_type}`, `{file_ext}`, `{session_index}`) with live path previews and automatic multi-card same-day collision disambiguation.
- **Duplicate Protection (`Skip` vs. `Rename`):** Scans destination folders and SQLite transfer history on re-backup to skip existing files or save incoming duplicates using customizable naming templates (`{name}_dup{n}{ext}`).
- **Atomic Copy, SHA-256 Read-Back & Safe Post-Actions:** Writes via `.autocup.tmp` staging files, cleans up immediately if a card is yanked mid-transfer, verifies SHA-256 checksums, and supports guarded auto-format (off by default, per-card whitelist required) and safe Win32 dismount/eject.
- **SQLite Session & File Audit Log:** Tracks every session and individual file outcome in `%LocalAppData%\Autocup\autocup.db`.

## One-Click GitHub Setup & Local Build (Windows)
```powershell
powershell -ExecutionPolicy Bypass -File .\setup-and-build.ps1
```

## Automated MSIX Releases via GitHub Actions
Pushing a semantic version tag (`v*`) triggers `.github/workflows/build-and-test.yml` to run all tests, build and sign `x64` and `ARM64` `.msix` installers, generate `SHA256SUMS.txt`, and publish a GitHub Release automatically:
```bash
git tag v1.0.0
git push origin v1.0.0
```

## License
Released under the [MIT License](LICENSE).
