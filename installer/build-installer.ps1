# Builds the Windows installer: publishes the tray app and the CLI self-contained (no .NET install needed on the
# user's PC) into publish\app, then compiles installer\RaceEngineer.iss with Inno Setup.
# Output: publish\installer\RaceEngineer-Setup-<version>.exe
#
#   .\installer\build-installer.ps1                 # version from Directory.Build.props
#   .\installer\build-installer.ps1 -Version 1.2.0  # override (also stamped into the exes)
param(
    [string]$Version,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3, got '$Version'." }

$iscc = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup" }

if (-not $SkipTests) {
    Write-Host "== Running tests" -ForegroundColor Cyan
    dotnet test --nologo -v q
    if ($LASTEXITCODE) { throw "Tests failed." }
}

$out = Join-Path $root 'publish\app'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

foreach ($proj in 'src\RaceEngineer.App', 'src\RaceEngineer.Cli') {
    Write-Host "== Publishing $proj $Version" -ForegroundColor Cyan
    dotnet publish $proj -c Release -r win-x64 --self-contained true -o $out -p:Version=$Version -p:DebugType=none --nologo
    if ($LASTEXITCODE) { throw "Publish of $proj failed." }
}

Write-Host "== Compiling installer" -ForegroundColor Cyan
& $iscc /Q "/DAppVersion=$Version" "/DSourceDir=$out" "/DOutputDir=$(Join-Path $root 'publish\installer')" installer\RaceEngineer.iss
if ($LASTEXITCODE) { throw "Inno Setup failed." }

$setup = Join-Path $root "publish\installer\RaceEngineer-Setup-$Version.exe"
Write-Host ("== Done: {0} ({1:N0} MB)" -f $setup, ((Get-Item $setup).Length / 1MB)) -ForegroundColor Green
