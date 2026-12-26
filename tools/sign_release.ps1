# Signs the checksums of a draft release that the Release workflow made, so that the IDE accepts it as an update of
# itself (Atoll.Core/Updates/IdeUpdater.cs). Run on the computer that has the catalog's key, before publishing the draft:
#
#   powershell -ExecutionPolicy Bypass -File tools/sign_release.ps1 -Version 0.9.0
#
# Downloads every file of the release, compares it with SHA256SUMS.txt, signs the list with tools/CatalogSigner and
# uploads SHA256SUMS.txt.sig. Published or not, the release itself is not changed otherwise.
# Keep this file ASCII: Windows PowerShell 5.1 reads scripts without a BOM in the ANSI code page.
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Repo = 'atoll-ide/atoll'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root "artifacts\release-sign\$Version-$(Get-Date -Format yyyyMMdd-HHmmss)"
New-Item -ItemType Directory -Force $dir | Out-Null

gh release download "v$Version" --repo $Repo --dir $dir
if ($LASTEXITCODE -ne 0) { throw 'Download failed' }

$sums = Join-Path $dir 'SHA256SUMS.txt'
$listed = @{}
foreach ($line in [IO.File]::ReadAllLines($sums)) {
    if ($line -notmatch '^([0-9a-f]{64})  (Atoll-\S+)$') { throw "Odd line: $line" }
    $listed[$Matches[2]] = $Matches[1]
}
foreach ($name in $listed.Keys) {
    if ($name -notlike "Atoll-$Version-*") { throw "Not a file of ${Version}: $name" }
    $hash = (Get-FileHash (Join-Path $dir $name) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $listed[$name]) { throw "Checksum of $name is $hash" }
    Write-Host "  ok  $name"
}
foreach ($arch in 'x64', 'arm64') {
    if (-not $listed.ContainsKey("Atoll-$Version-Setup-$arch.exe")) { throw "No installer for $arch" }
}

dotnet run --project (Join-Path $root 'tools\CatalogSigner') -- sign $sums
if ($LASTEXITCODE -ne 0) { throw 'Signing failed' }
gh release upload "v$Version" "$sums.sig" --repo $Repo --clobber
if ($LASTEXITCODE -ne 0) { throw 'Upload failed' }
Write-Host "Signed: v$Version"
