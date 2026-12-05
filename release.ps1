param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [Parameter(Mandatory = $true)]
    [string]$Notes
)

$ErrorActionPreference = "Stop"
Stop-Process -Name "Autocup.App" -Force -ErrorAction SilentlyContinue

# 1. Stamp version into Autocup.App.csproj and SettingsPage.xaml
$csprojPath = "src\Autocup.App\Autocup.App.csproj"
$csproj = Get-Content $csprojPath -Raw
$csproj = $csproj -replace '<Version>[^<]+</Version>', "<Version>$Version</Version>"
$csproj = $csproj -replace '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$Version.0</AssemblyVersion>"
$csproj = $csproj -replace '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$Version.0</FileVersion>"
Set-Content -Encoding UTF8 $csprojPath $csproj

$settingsPath = "src\Autocup.App\Views\SettingsPage.xaml"
$settings = Get-Content $settingsPath -Raw
$settings = $settings -replace 'Text="Autocup v[^"]+"', "Text=`"Autocup v$Version`""
Set-Content -Encoding UTF8 $settingsPath $settings

# 2. Clean publish lightweight release build
Remove-Item -Recurse -Force "artifacts\local-win-x64" -ErrorAction SilentlyContinue
dotnet publish $csprojPath -c Release -p:Platform=x64 -r win-x64 --self-contained false -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=false -o artifacts\local-win-x64

# 3. Package versioned ZIP archive
$zipPath = "artifacts\Autocup-v$Version-win-x64.zip"
Compress-Archive -Path "artifacts\local-win-x64\*" -DestinationPath $zipPath -Force

# 4. Commit, tag, push & publish GitHub Release
git add -A
git commit -m "Release v$Version - $Notes"
git tag -f "v$Version"
git push origin main
git push origin "v$Version" --force

gh release create "v$Version" $zipPath --title "Autocup v$Version" --notes $Notes
Write-Host "Published Autocup v$Version successfully!" -ForegroundColor Green
