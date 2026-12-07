# PowerShell: functions, parameters, pipelines
param(
    [string]$Path = ".",
    [int]$Depth = 2
)

function Get-LargeFiles {
    param([string]$Root, [long]$MinSize = 1MB)
    Get-ChildItem -Path $Root -Recurse -File |
        Where-Object { $_.Length -gt $MinSize } |
        Sort-Object Length -Descending
}

$files = Get-LargeFiles -Root $Path
Write-Host "Found $($files.Count) files" -ForegroundColor Cyan
