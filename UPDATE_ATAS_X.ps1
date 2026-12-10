# HTF Side Candles v3.4.11 - ATAS X automatic installation (Windows)
# Keeps ATAS X running; uses the same build steps as BUILD_DLL_ONLY.bat.
# Does not touch %APPDATA%\ATAS, the classic ATAS profile.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$reportFile = Join-Path $root 'atas-x-install-report.txt'
$appData = [Environment]::GetFolderPath('ApplicationData')
$localAppData = [Environment]::GetFolderPath('LocalApplicationData')
$xRoot = Join-Path $appData 'ATAS X'
$indicatorDir = Join-Path $xRoot 'Indicators'
$extensionsDir = Join-Path $xRoot 'Extensions'
$dllName = 'HTF_Side_Candles.dll'
$notes = New-Object System.Collections.Generic.List[string]
function Note([string]$message) {
    Write-Host $message
    [void]$script:notes.Add($message)
}
function SaveReport { $script:notes | Out-File -LiteralPath $script:reportFile -Encoding UTF8 -Force }
function Sha256([string]$path) { return (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
function AssemblyName([string]$path) {
    try { return [System.Reflection.AssemblyName]::GetAssemblyName($path).Name }
    catch { return $null }
}
function VerifyCopy([string]$original,[string]$copy) {
    if ((Sha256 $original) -ne (Sha256 $copy)) { throw "SHA256 mismatch: $copy" }
}
$failed = $false
$pending = $false
try {
    Note 'HTF SIDE CANDLES v3.4.11 | ATAS X AUTO INSTALL'
    Note ('Started: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    Note ('ATAS X indicators: ' + $indicatorDir)
    Note 'Classic ATAS installation: untouched.'
    Note 'ATAS X may remain open. The platform normally watches the Indicators folder.'
    # Critical: build with the exact same local builder that worked for manual DLL installation.
    Note 'PHASE 1/3: Building with the DLL-only project...'
    & (Join-Path $root 'BUILD_DLL_ONLY.ps1')
    if ($LASTEXITCODE -ne 0) { throw "Build failed (dotnet exit code $LASTEXITCODE). See build.log" }
    $built = Join-Path $root 'Output\HTF_Side_Candles.dll'
    if (-not (Test-Path -LiteralPath $built -PathType Leaf)) { throw "DLL not found: $built" }
    if ((AssemblyName $built) -ne 'HTF_Side_Candles') { throw 'Build output assembly identity is not HTF_Side_Candles.' }
    Note ('BUILD_OK | SHA256: ' + (Sha256 $built))

    Note 'PHASE 2/3: Finding existing copies in ATAS X...'
    $existing = New-Object System.Collections.Generic.List[string]
    foreach ($dir in @($indicatorDir, $extensionsDir)) {
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) { continue }
        foreach ($file in Get-ChildItem -LiteralPath $dir -Filter '*.dll' -File) {
            if ((AssemblyName $file.FullName) -eq 'HTF_Side_Candles') {
                [void]$existing.Add($file.FullName)
            }
        }
    }
    # Always install in the standard ATAS X Indicators folder. Previous versions
    # updated only existing copies, which could leave ATAS X watching a different
    # directory from the DLL selected through Add custom indicator.
    $canonical = Join-Path $indicatorDir $dllName
    if (-not $existing.Contains($canonical)) {
        [void]$existing.Insert(0,$canonical)
        Note 'Including canonical Indicators target (even if a manual DLL was loaded elsewhere).'
    }
    Note ('ATAS X target copies: ' + $existing.Count)
    foreach ($dest in $existing) { Note ('  ' + $dest) }
    # Back up all existing copies BEFORE modifying any of them.
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $backupDir = Join-Path $localAppData ("HTF_Side_Candles\ATAS_X_Backups\$stamp")
    $backups = @{}
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    foreach ($dest in $existing) {
        if (-not (Test-Path -LiteralPath $dest)) { continue }
        $label = if ((Split-Path -Parent $dest) -ieq $extensionsDir) { 'Extensions' } else { 'Indicators' }
        $bakFolder = Join-Path $backupDir $label
        New-Item -ItemType Directory -Path $bakFolder -Force | Out-Null
        $bak = Join-Path $bakFolder ((Split-Path -Leaf $dest) + '.bak')
        Copy-Item -LiteralPath $dest -Destination $bak -Force
        VerifyCopy $dest $bak
        $backups[$dest] = $bak
    }
    Note ('BACKUP_OK: ' + $backupDir)

    Note 'PHASE 3/3: Copying DLL into the monitored ATAS X folder...'
    $pendingDir = Join-Path $root 'Pending'
    # A new successful build supersedes stale pending binaries and target lists.
    if (Test-Path -LiteralPath $pendingDir) {
        Remove-Item -LiteralPath $pendingDir -Recurse -Force -ErrorAction Stop
    }
    $successes = 0
    foreach ($dest in $existing) {
        try {
            # ATAS documentation supports direct copying into this directory while running.
            New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
            # Ensure no unrelated same-named assembly is replaced.
            if ((Test-Path -LiteralPath $dest) -and (AssemblyName $dest) -ne 'HTF_Side_Candles') {
                throw "Refusing to replace unrelated DLL: $dest"
            }
            Copy-Item -LiteralPath $built -Destination $dest -Force -ErrorAction Stop
            VerifyCopy $built $dest
            $successes++
            Note ('COPY_OK: ' + $dest)
        } catch {
            $cause = $_.Exception.Message
            Note ('COPY_FAILED: ' + $dest + ' | ' + $cause)
            # Restore an existing DLL if a failed copy left incomplete bytes on disk.
            if ($backups.ContainsKey($dest) -and (Test-Path -LiteralPath $dest)) {
                try {
                    $bak = $backups[$dest]
                    if ((Sha256 $dest) -ne (Sha256 $bak)) {
                        Copy-Item -LiteralPath $bak -Destination $dest -Force -ErrorAction Stop
                        VerifyCopy $bak $dest
                        Note ('ROLLBACK_OK: ' + $dest)
                    }
                } catch {
                    Note ('ROLLBACK_FAILED: ' + $dest + ' | restore manually from ' + $backupDir)
                }
            }
            $pending = $true
            New-Item -ItemType Directory -Path $pendingDir -Force | Out-Null
            # Use a stable but non-loadable name in Pending, outside ATAS scan folders.
            $pendingDll = Join-Path $pendingDir $dllName
            Copy-Item -LiteralPath $built -Destination $pendingDll -Force
            VerifyCopy $built $pendingDll
            $pendingTargets = Join-Path $pendingDir 'targets.txt'
            Add-Content -LiteralPath $pendingTargets -Value $dest -Encoding UTF8
        }
    }
    Note ("COPIED: $successes / $($existing.Count)")
    if ($pending) {
        Note 'PENDING: Some DLLs were locked. Close ATAS X later and run APPLY_PENDING_AFTER_CLOSE.bat.'
        Note 'This is not an installation success for the locked DLL(s).'
    } else {
        if (Test-Path -LiteralPath $pendingDir) {
            Remove-Item -LiteralPath $pendingDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        Note 'INSTALL_TO_DISK_OK: all target DLLs match the compiled version.'
        Note 'ATAS X should auto-detect the DLL; if the active instance stays old, use its reload UI or restart ATAS X.'
    }
    Note 'This installer cannot verify that the platform has loaded the new indicator into the running chart.'
} catch {
    $failed = $true
    Note ('ERROR: ' + $_.Exception.Message)
} finally {
    SaveReport
    Note ('Report: ' + $reportFile)
}
if ($failed) { exit 1 }
if ($pending) { exit 2 }
exit 0
