# Contributing to Autocup

Thank you for helping improve **Autocup**!

## Development Setup
1. Install **Windows 11** (22H2 or newer) with **Developer Mode** enabled.
2. Install **.NET 11 SDK** (or .NET 10 SDK) and **Visual Studio 2026 / 2022** with the **WinUI application development** workload.
3. Clone your fork and open `Autocup.sln`.

## Pull Request Checklist
- Keep `Autocup.Core` free of WinUI or Win32 P/Invoke dependencies so core logic remains cross-testable.
- Never weaken volume-safety guards in `SafeVolumeService` (system and fixed internal drives must always be blocked from formatting).
- Run `dotnet test tests/Autocup.Core.Tests/Autocup.Core.Tests.csproj` before opening a PR.
