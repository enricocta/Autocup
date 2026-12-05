<p align="center">
  <img src="src/Autocup.App/Assets/StoreLogo.png" width="96" height="96" alt="Autocup Logo" />
</p>

<h1 align="center">Autocup</h1>

<p align="center">
  Fast, automatic camera memory card backups for Windows 11.
</p>

---

## Features

- **1-Click & Auto Backup:** Detects camera SD cards and copies photos and videos to your chosen folder with live speed and progress.
- **Clean Folder Organization:** Sorts files automatically by date, camera, card name, or media type (`Photos` / `Videos`).
- **Safe & Verified Transfers:** Optional checksum verification to confirm every file matches the original, plus automatic card ejection when done.
- **Quick History Search:** Find past transfers by card name, folder, or filename and open destination folders in one click.
- **Native Windows 11 Design:** Runs quietly in the system tray and follows Windows Light and Dark mode automatically.

## Quick Start

1. Download the latest release ZIP from the **[Releases](../../releases)** page and extract it.
2. Launch **`Autocup.App.exe`** (requires Windows 10/11 x64, [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/), and [Windows App Runtime](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)).
3. Choose your backup folder on the **Backup** tab, insert a memory card, and click **Backup Now**.

## Build from Source

```powershell
dotnet publish src/Autocup.App/Autocup.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=false -o artifacts/local-win-x64
```
