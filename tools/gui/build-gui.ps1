$ErrorActionPreference = "Stop"

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$src = Join-Path $PSScriptRoot "CcSwitchPortDoctorGui.cs"
$outDir = Join-Path $root "dist\ccswitch-port-doctor"
$exe = Join-Path $outDir "CCSwitchPortDoctor.exe"
$readme = Join-Path $outDir "README.txt"
$readmeCn = Join-Path $outDir "README_CN.txt"
$zip = Join-Path $root "dist\CCSwitchPortDoctor-win-x64.zip"

$cscCandidates = @(
    "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    throw "csc.exe not found. .NET Framework 4.x compiler is required."
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

& $csc /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /out:$exe `
    $src
if ($LASTEXITCODE -ne 0) {
    throw "C# compilation failed with exit code $LASTEXITCODE."
}

@(
    "CCSwitchPortDoctor",
    "",
    "Purpose:",
    "  Fix local port binding failures that can happen when CC Switch and Clash Verge/Mihomo run together:",
    "  - route service startup failed",
    "  - proxy server startup failed",
    "  - address bind failed",
    "  - os error 10013",
    "",
    "Usage:",
    "  1. Double-click CCSwitchPortDoctor.exe.",
    "  2. Click Check first to inspect port state.",
    "  3. Click Fix when the bind error appears. UAC will be requested automatically when admin rights are required.",
    "  4. Click Start Monitor if you want the tool to watch CC Switch / Clash Verge logs and repair automatically.",
    "",
    "Notes:",
    "  The tool checks CC Switch port 15721 and reads Clash Verge mixed-port / DNS listen ports from its generated config.",
    "  The default repair refreshes WinNAT and restarts CC Switch / Clash Verge according to selected options."
) | Set-Content -Encoding UTF8 -Path $readme

$sourceReadmeCn = Join-Path $PSScriptRoot "README_CN.txt"
if (Test-Path $sourceReadmeCn) {
    Copy-Item -LiteralPath $sourceReadmeCn -Destination $readmeCn -Force
}

if (Test-Path $zip) {
    Remove-Item -LiteralPath $zip -Force
}
Compress-Archive -Path (Join-Path $outDir "*") -DestinationPath $zip -Force

Write-Host "Built: $exe"
Write-Host "Package: $zip"
