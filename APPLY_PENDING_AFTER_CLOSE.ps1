# Apply a previously staged DLL only after ATAS X is closed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$pendingDir = Join-Path $root 'Pending'
$source = Join-Path $pendingDir 'HTF_Side_Candles.dll'
$targetList = Join-Path $pendingDir 'targets.txt'
if (!(Test-Path -LiteralPath $source) -or !(Test-Path -LiteralPath $targetList)) {
    throw 'No pending update found. Run UPDATE_ATAS_X.bat first.'
}
if (@(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '^(OFT\.PlatformX|ATASX|ATAS X)$' }).Count -gt 0) {
    throw 'ATAS X is still open. Exit the platform before applying a previously locked DLL.'
}
$xRoot = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'ATAS X'
$allowed = @((Join-Path $xRoot 'Indicators'),(Join-Path $xRoot 'Extensions'))
foreach ($target in Get-Content -LiteralPath $targetList) {
    if ([string]::IsNullOrWhiteSpace($target)) { continue }
    $target = $target.Trim()
    if ($allowed -inotcontains (Split-Path -Parent $target)) { throw "Invalid pending target: $target" }
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Force
    if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash) {
        throw "Copy verification failed: $target"
    }
    Write-Host "APPLIED: $target"
}
Remove-Item -LiteralPath $pendingDir -Recurse -Force
Write-Host 'SUCCESS: Pending ATAS X update applied.'
