# HTF Side Candles v3.4.3 - safely upgrade an existing classic ATAS indicator.
# Requires PowerShell 5.1+ on Windows and the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'Source\HTF_Side_Candles.csproj'
$buildLog = Join-Path $root 'build.log'
$reportFile = Join-Path $root 'update-report.txt'
$assemblyId = 'HTF_Side_Candles'
$tfm = 'net10.0-windows'
$atas = 'C:\Program Files (x86)\ATAS Platform'
$report = New-Object 'System.Collections.Generic.List[string]'
function Note([string]$message) {
    Write-Host $message
    $script:report.Add($message)
}
function WriteReport {
    $script:report | Out-File -LiteralPath $script:reportFile -Encoding UTF8 -Force
}
function GetAssemblyIdentity([string]$path) {
    try { return [System.Reflection.AssemblyName]::GetAssemblyName($path) }
    catch { return $null }
}
function ConfirmFile([string]$target, [string]$source) {
    $expected = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
    $actual = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
    if ($expected -ne $actual) { throw "Hash mismatch after installing: $target" }
    return $actual
}
try {
    Note 'HTF Side Candles v3.4.3 | UPDATE EXISTING INSTALLATION'
    Note ('Started: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    # Force the user to close ATAS. Do not kill processes or hot-reload a DLL mid-trade.
    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.ProcessName -match '^(ATAS|ATAS Platform|OFT\.Platform)(\.|$)'
    })
    if ($running.Count -gt 0) {
        Note ('ATAS may still be running: ' + (($running | ForEach-Object { $_.ProcessName }) -join ', '))
        throw 'Close ATAS completely, then run UPDATE_EXISTING.bat again.'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $atas 'ATAS.Indicators.dll'))) {
        $atas = Read-Host 'Enter classic ATAS installation folder (containing ATAS.Indicators.dll)'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $atas 'ATAS.Indicators.dll'))) {
        throw "ATAS.Indicators.dll was not found in: $atas"
    }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The .NET SDK was not found. Install .NET 10 SDK for Windows.'
    }
    Note "ATAS SDK libraries: $atas"
    Note "Target framework: $tfm"
    Note 'Compiling new DLL before changing any installed files...'
    & dotnet build $project '-c' 'Release' '-f' $tfm "-p:ATAS_BASE=$atas" '--nologo' 2>&1 |
        Tee-Object -FilePath $buildLog | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Build failed. Nothing has been updated. See: $buildLog" }
    $builtDll = Join-Path $root "Source\bin\Release\$tfm\HTF_Side_Candles.dll"
    if (-not (Test-Path -LiteralPath $builtDll)) { throw "Build output missing: $builtDll" }
    $builtIdentity = GetAssemblyIdentity $builtDll
    if ($null -eq $builtIdentity -or $builtIdentity.Name -ne $assemblyId) {
        throw 'Build output assembly identity does not match HTF_Side_Candles.'
    }
    Note ('Built assembly version: ' + $builtIdentity.Version.ToString())
    $appData = [Environment]::GetFolderPath('ApplicationData')
    $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
    $atasHome = Join-Path $appData 'ATAS'
    $indicatorFolder = Join-Path $atasHome 'Indicators'
    $extensionFolder = Join-Path $atasHome 'Extensions'
    $candidates = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'
    foreach ($folder in @($indicatorFolder, $extensionFolder)) {
        if (-not (Test-Path -LiteralPath $folder)) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $folder -Filter '*.dll' -File -ErrorAction Stop)) {
            $id = GetAssemblyIdentity $f.FullName
            if (($null -ne $id -and $id.Name -eq $assemblyId) -or
                $f.Name.Equals('HTF_Side_Candles.dll', [StringComparison]::OrdinalIgnoreCase)) {
                $candidates.Add($f)
            }
        }
    }
    Note ('Existing copies found in classic ATAS loading folders: ' + $candidates.Count)
    foreach ($f in $candidates) {
        $id = GetAssemblyIdentity $f.FullName
        $version = if ($null -eq $id) { 'unknown' } else { $id.Version.ToString() }
        Note "  $($f.FullName) | assembly version $version"
    }
    # Preserve whichever directory had the old indicator. Indicators wins on ties.
    $primary = $null
    foreach ($f in $candidates) {
        if ($f.DirectoryName -ieq $indicatorFolder -and $f.Name -ieq 'HTF_Side_Candles.dll') { $primary = $f; break }
    }
    if ($null -eq $primary) {
        foreach ($f in $candidates) {
            if ($f.DirectoryName -ieq $indicatorFolder) { $primary = $f; break }
        }
    }
    if ($null -eq $primary -and $candidates.Count -gt 0) { $primary = $candidates[0] }
    if ($null -eq $primary) {
        $target = Join-Path $indicatorFolder 'HTF_Side_Candles.dll'
        Note 'No existing DLL found. Will install to classic ATAS Indicators folder.'
    } else {
        $target = $primary.FullName
        Note "Updating the original file in place: $target"
    }
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $backupRoot = Join-Path $localAppData "HTF_Side_Candles\Backups\$stamp"
    New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
    # Copy all existing DLLs first; abort with no changes if any backup fails.
    $backups = New-Object 'System.Collections.Generic.List[object]'
    foreach ($old in $candidates) {
        $folderName = if ($old.DirectoryName -ieq $extensionFolder) { 'Extensions' } else { 'Indicators' }
        $bakFolder = Join-Path $backupRoot $folderName
        New-Item -ItemType Directory -Path $bakFolder -Force | Out-Null
        $bak = Join-Path $bakFolder ($old.Name + '.bak')
        Copy-Item -LiteralPath $old.FullName -Destination $bak -Force -ErrorAction Stop
        if ((Get-FileHash -LiteralPath $old.FullName -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath $bak -Algorithm SHA256).Hash) {
            throw "Backup verification failed: $($old.FullName)"
        }
        $backups.Add([pscustomobject]@{ Original=$old.FullName; Backup=$bak })
    }
    Note "Backups: $backupRoot"
    $wasInstalled = Test-Path -LiteralPath $target
    $modified = $false
    try {
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        # Copy the compiled artifact to a temporary .tmp file before final replacement.
        $staged = Join-Path (Split-Path -Parent $target) 'HTF_Side_Candles.upgrade.tmp'
        Copy-Item -LiteralPath $builtDll -Destination $staged -Force -ErrorAction Stop
        ConfirmFile $staged $builtDll | Out-Null
        $modified = $true
        Copy-Item -LiteralPath $staged -Destination $target -Force -ErrorAction Stop
        Remove-Item -LiteralPath $staged -Force -ErrorAction SilentlyContinue
        $hash = ConfirmFile $target $builtDll
        Note "Updated DLL: $target"
        Note "SHA256: $hash"
        # A second copy can win during ATAS loading. Move all duplicates out of scan folders.
        foreach ($old in $candidates) {
            if ($old.FullName -ieq $target) { continue }
            if (Test-Path -LiteralPath $old.FullName) {
                Remove-Item -LiteralPath $old.FullName -Force -ErrorAction Stop
                Note "Removed duplicate from ATAS scan folder (backup retained): $($old.FullName)"
            }
        }
        # Only update the classic ATAS location. ATAS X has different runtime requirements.
        $xDirs = @((Join-Path $appData 'ATAS X\Indicators'), (Join-Path $appData 'ATAS X\Extensions'))
        foreach ($xDir in $xDirs) {
            if (Test-Path -LiteralPath $xDir) {
                $xMatches = @(Get-ChildItem -LiteralPath $xDir -Filter '*HTF*Side*Candles*.dll' -File -ErrorAction SilentlyContinue)
                if ($xMatches.Count -gt 0) { Note 'Note: ATAS X has a separate installation; no ATAS X files were changed.'; break }
            }
        }
        Note 'SUCCESS: Existing indicator library updated in place. Other matching copies are safely backed up.'
        Note 'Restart ATAS. Existing charts should load HTF Side Candles v3.4.3 after the restart.'
    }
    catch {
        $failure = $_.Exception.Message
        Note "Install failed: $failure"
        if ($modified) {
            foreach ($saved in $backups) {
                Copy-Item -LiteralPath $saved.Backup -Destination $saved.Original -Force -ErrorAction Continue
            }
            if (-not $wasInstalled -and (Test-Path -LiteralPath $target)) {
                Remove-Item -LiteralPath $target -Force -ErrorAction Continue
            }
            Note 'Rollback attempted using the saved DLL backups.'
        }
        throw "Installation failed. Previous DLLs restored if possible. Details: $failure"
    }
}
catch {
    Note ('ERROR: ' + $_.Exception.Message)
    WriteReport
    throw
}
WriteReport
Write-Host "Report: $reportFile" -ForegroundColor Cyan