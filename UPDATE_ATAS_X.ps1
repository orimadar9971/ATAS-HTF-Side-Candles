# HTF Side Candles v3.4.4 - ATAS X-only upgrade/installation for Windows.
# This deliberately never modifies %APPDATA%\ATAS (classic ATAS).
# Close ATAS X first. Requires .NET 10 SDK (Windows).
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'Source\HTF_Side_Candles.csproj'
$buildLog = Join-Path $root 'build.log'
$reportFile = Join-Path $root 'atas-x-update-report.txt'
$assemblyId = 'HTF_Side_Candles'
$tfm = 'net10.0-windows'
$appData = [Environment]::GetFolderPath('ApplicationData')
$localAppData = [Environment]::GetFolderPath('LocalApplicationData')
$xHome = Join-Path $appData 'ATAS X'
$indicators = Join-Path $xHome 'Indicators'
$extensions = Join-Path $xHome 'Extensions'
$report = New-Object 'System.Collections.Generic.List[string]'

function Note([string]$message) {
    Write-Host $message
    [void]$script:report.Add($message)
}
function Report {
    $script:report | Out-File -LiteralPath $script:reportFile -Encoding UTF8 -Force
}
function AssemblyIdentity([string]$path) {
    try { return [System.Reflection.AssemblyName]::GetAssemblyName($path) }
    catch { return $null }
}
function Sha256([string]$path) {
    return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
}
function Verify([string]$a, [string]$b) {
    if ((Sha256 $a) -ne (Sha256 $b)) { throw "SHA256 verification failed: $a" }
}
function PickBuildLibraries {
    # ATAS documents one net10.0-windows DLL for classic and X. Compiling against
    # classic assemblies is preferable for WPF Color settings; ATAS X converts it.
    $dirs = New-Object 'System.Collections.Generic.List[string]'
    $guess = @(
        (Join-Path ${env:ProgramFiles(x86)} 'ATAS Platform'),
        (Join-Path $env:ProgramFiles 'ATAS Platform'),
        (Join-Path $env:ProgramFiles 'ATAS X'),
        (Join-Path ${env:ProgramFiles(x86)} 'ATAS X')
    )
    foreach ($candidate in $guess) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and -not $dirs.Contains($candidate)) {
            [void]$dirs.Add($candidate)
        }
    }
    foreach ($candidate in $dirs) {
        if (Test-Path -LiteralPath (Join-Path $candidate 'ATAS.Indicators.dll')) {
            $core = @( 'ATAS.Indicators.dll', 'OFT.Rendering.dll', 'OFT.Attributes.dll', 'ATAS.DataFeedsCore.dll', 'ATAS.Indicators.Technical.dll' )
            $missing = @($core | Where-Object { -not (Test-Path -LiteralPath (Join-Path $candidate $_)) })
            if ($missing.Count -eq 0) { return $candidate }
        }
    }
    $manually = Read-Host 'Enter folder containing ATAS.Indicators.dll (ATAS Platform or ATAS X program folder)'
    $core = @( 'ATAS.Indicators.dll', 'OFT.Rendering.dll', 'OFT.Attributes.dll', 'ATAS.DataFeedsCore.dll', 'ATAS.Indicators.Technical.dll' )
    $missing = @($core | Where-Object { -not (Test-Path -LiteralPath (Join-Path $manually $_)) })
    if ($missing.Count -gt 0) { throw ('Missing build assemblies in: ' + $manually + ' (' + ($missing -join ', ') + ')') }
    return $manually
}
try {
    Note 'HTF SIDE CANDLES v3.4.4 | ATAS X FOR WINDOWS'
    Note ('Started: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    Note ('Destination: ' + $indicators)
    Note 'Classic ATAS files will not be changed.'

    $xProcess = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.ProcessName -match '^(OFT\.PlatformX|ATASX|ATAS X)$'
    })
    if ($xProcess.Count -gt 0) {
        throw 'ATAS X is running. Close ATAS X completely and retry to avoid trading-session disruption.'
    }
    if (-not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
        throw 'dotnet SDK not found. Install .NET 10 SDK for Windows.'
    }
    $xExeFolders = @(
        (Join-Path $env:ProgramFiles 'ATAS X'),
        (Join-Path ${env:ProgramFiles(x86)} 'ATAS X')
    )
    $xInstalled = ($xExeFolders | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'OFT.PlatformX.exe') } | Measure-Object).Count -gt 0
    if (-not $xInstalled -and -not (Test-Path -LiteralPath $xHome)) {
        Note 'WARNING: ATAS X installation not detected in common folders; confirm its location if the indicator does not appear.'
    }
    $atasBase = PickBuildLibraries
    Note ('Build references: ' + $atasBase)
    Note ('Target: ' + $tfm)
    Note 'Building DLL before touching any loaded indicator files...'
    & dotnet build $project '-c' 'Release' '-f' $tfm "-p:ATAS_BASE=$atasBase" '--nologo' 2>&1 |
        Tee-Object -FilePath $buildLog | Out-Host
    if ($LASTEXITCODE -ne 0) { throw ('Build failed, no installed files changed. See ' + $buildLog) }
    $built = Join-Path $root "Source\bin\Release\$tfm\HTF_Side_Candles.dll"
    if (-not (Test-Path -LiteralPath $built)) { throw "Build output missing: $built" }
    $identity = AssemblyIdentity $built
    if ($null -eq $identity -or $identity.Name -ne $assemblyId) { throw 'Unexpected built DLL assembly identity' }
    Note ('Assembly version: ' + $identity.Version.ToString())

    # Only inspect the ATAS X scan folders (not classic ATAS).
    $found = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'
    foreach ($dir in @($indicators,$extensions)) {
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File -ErrorAction Stop)) {
            $oldId = AssemblyIdentity $f.FullName
            if ($null -ne $oldId -and $oldId.Name -eq $assemblyId) {
                [void]$found.Add($f)
            } elseif ($f.Name -ieq 'HTF_Side_Candles.dll') {
                # Do not clobber an unrelated DLL named the same.
                throw ('Suspicious DLL with same filename but different/unknown assembly identity: ' + $f.FullName)
            }
        }
    }
    Note ('Existing ATAS X copies: ' + $found.Count)
    foreach ($f in $found) { Note ('  ' + $f.FullName) }

    $target = Join-Path $indicators 'HTF_Side_Candles.dll'
    $preferred = @($found | Where-Object { $_.DirectoryName -ieq $indicators -and $_.Name -ieq 'HTF_Side_Candles.dll' } | Select-Object -First 1)
    if ($preferred.Count -gt 0) { $target = $preferred[0].FullName }
    elseif ($found.Count -gt 0) { $target = $found[0].FullName }
    Note ('Target: ' + $target)

    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $backupRoot = Join-Path $localAppData ("HTF_Side_Candles\ATAS_X_Backups\$stamp")
    $saved = New-Object 'System.Collections.Generic.List[object]'
    New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
    foreach ($old in $found) {
        $dirLabel = if ($old.DirectoryName -ieq $extensions) { 'Extensions' } else { 'Indicators' }
        $backupDir = Join-Path $backupRoot $dirLabel
        New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
        $bak = Join-Path $backupDir ($old.Name + '.bak')
        Copy-Item -LiteralPath $old.FullName -Destination $bak -Force -ErrorAction Stop
        Verify $old.FullName $bak
        [void]$saved.Add([pscustomobject]@{Original=$old.FullName;Backup=$bak})
    }
    Note ('Backups: ' + $backupRoot)

    $oldTarget = Test-Path -LiteralPath $target
    $changed = $false
    $staged = $null
    try {
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        $staged = Join-Path (Split-Path -Parent $target) ('HTF_Side_Candles.' + $stamp + '.tmp')
        Copy-Item -LiteralPath $built -Destination $staged -Force -ErrorAction Stop
        Verify $staged $built
        $changed = $true
        Copy-Item -LiteralPath $staged -Destination $target -Force -ErrorAction Stop
        Verify $target $built
        Remove-Item -LiteralPath $staged -Force -ErrorAction SilentlyContinue
        Note ('Installed: ' + $target)
        Note ('SHA256: ' + (Sha256 $target))
        # Remove duplicate loaders only after every duplicate was backed up.
        foreach ($old in $found) {
            if ($old.FullName -ieq $target) { continue }
            Remove-Item -LiteralPath $old.FullName -Force -ErrorAction Stop
            Note ('Duplicate removed from ATAS X loader; backup retained: ' + $old.FullName)
        }
        Note 'SUCCESS. Launch ATAS X. It should show HTF Side Candles Multi TF v3.4.4.'
        Note 'If ATAS X rejects the assembly, check %APPDATA%\ATAS X\Logs for the loader error.'
    }
    catch {
        $reason = $_.Exception.Message
        Note ('Install failed: ' + $reason)
        if ($changed) {
            foreach ($item in $saved) {
                Copy-Item -LiteralPath $item.Backup -Destination $item.Original -Force -ErrorAction Continue
            }
            if (-not $oldTarget -and (Test-Path -LiteralPath $target)) {
                Remove-Item -LiteralPath $target -Force -ErrorAction Continue
            }
            Note 'Rollback attempted. Backups retained.'
        }
        throw $reason
    }
} catch {
    Note ('ERROR: ' + $_.Exception.Message)
    Report
    throw
}
Report
Note ('Report: ' + $reportFile)