# Builds a release of Atoll IDE: the user build (core + Git + Markdown preview; everything else comes from
# the plugin catalog) for x64 and ARM64, self-contained (.NET inside) with ReadyToRun, packed into portable
# .zip files with SHA256SUMS.txt.
#
#   powershell -ExecutionPolicy Bypass -File tools/release.ps1                  build into artifacts/release/<version>
#   powershell -ExecutionPolicy Bypass -File tools/release.ps1 -Publish         ...and create the GitHub release v<version>
#
# The Release workflow on GitHub (.github/workflows/release.yml) runs this script too, with -RequireInstallers.
# The version is <Version> in src/Atoll.App/Atoll.App.csproj. Without -Publish nothing leaves the computer.
# Keep this file ASCII: Windows PowerShell 5.1 reads scripts without a BOM in the ANSI code page.
param(
    [switch]$Publish,
    [switch]$SkipTests,
    [switch]$RequireInstallers,
    [string]$Out,
    [string]$Repo = 'atoll-ide/atoll'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\Atoll.App\Atoll.App.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No <Version> in Atoll.App.csproj' }

if ($Out) {
    # A folder of the caller's: never emptied, so it has to be new or empty.
    $out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
    if ((Test-Path $out) -and (Get-ChildItem $out -Force | Select-Object -First 1)) { throw "Not empty: $out" }
}
else {
    $out = Join-Path $root "artifacts\release\$version"
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
}
New-Item -ItemType Directory -Force $out | Out-Null
Write-Host "Atoll IDE $version -> $out"

if (-not $SkipTests) {
    Write-Host 'Build and tests...'
    dotnet build (Join-Path $root 'Atoll.slnx') -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    dotnet test (Join-Path $root 'Atoll.slnx') -c Release --no-build --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

# Inno Setup's compiler for the installers (installer/atoll.iss); without it only the .zip files are made.
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc -and $RequireInstallers) { throw 'Inno Setup 7 not found' }
if (-not $iscc) { Write-Warning 'Inno Setup 7 not found: no installers, only .zip files' }

$files = @()
foreach ($rid in 'win-x64', 'win-arm64') {
    $dir = Join-Path $out "Atoll-$version-$rid"
    Write-Host "Publish $rid..."
    # One product name and version in every file of ours (code signing asks for it). Not the assembly version:
    # plugins from the catalog are bound to the Atoll.Sdk they were built with.
    dotnet publish $project -c Release -r $rid -p:IdeUserBuild=true '-p:Product=Atoll IDE' "-p:FileVersion=$version" "-p:InformationalVersion=$version" -o $dir --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Publish $rid failed" }
    $zip = "$dir.zip"
    Compress-Archive -Path (Join-Path $dir '*') -DestinationPath $zip -CompressionLevel Optimal
    $files += $zip
    $size = (Get-Item $zip).Length / 1MB
    Write-Host ("  {0}: {1:N1} MB" -f (Split-Path -Leaf $zip), $size)

    if ($iscc) {
        $arch = $rid.Substring(4)
        & $iscc /Q "/DAppVersion=$version" "/DArch=$arch" "/DSourceDir=$dir" "/DOutputDir=$out" (Join-Path $root 'installer\atoll.iss')
        if ($LASTEXITCODE -ne 0) { throw "Installer $rid failed" }
        $setup = Join-Path $out "Atoll-$version-Setup-$arch.exe"
        $files += $setup
        Write-Host ("  {0}: {1:N1} MB" -f (Split-Path -Leaf $setup), ((Get-Item $setup).Length / 1MB))
    }
}

$sums = Join-Path $out 'SHA256SUMS.txt'
$lines = foreach ($f in $files) { '{0}  {1}' -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $f) }
[IO.File]::WriteAllLines($sums, $lines)
$files += $sums
Get-Content $sums | ForEach-Object { Write-Host "  $_" }

if ($Publish) {
    # The IDE updates itself only from a release whose checksums are signed with the catalog's key (IdeUpdater).
    dotnet run --project (Join-Path $root 'tools\CatalogSigner') -- sign $sums
    if ($LASTEXITCODE -ne 0) { throw 'Signing the checksums failed' }
    $files += "$sums.sig"
    $notes = Join-Path $root 'docs\release-notes.md'
    if (-not (Test-Path $notes)) { throw "No release notes: $notes" }
    gh release create "v$version" --repo $Repo --title "Atoll IDE $version" --notes-file $notes --prerelease @files
    if ($LASTEXITCODE -ne 0) { throw 'GitHub release failed' }
}
