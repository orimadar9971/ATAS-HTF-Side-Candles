$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'Source\HTF_Side_Candles.csproj'
$log = Join-Path $root 'build.log'
$atas = 'C:\Program Files (x86)\ATAS Platform'
if (-not (Test-Path (Join-Path $atas 'ATAS.Indicators.dll'))) {
    $atas = Join-Path $env:ProgramFiles 'ATAS X'
    if (-not (Test-Path (Join-Path $atas 'ATAS.Indicators.dll'))) {
        $atas = Read-Host 'ATAS or ATAS X installation folder (containing ATAS.Indicators.dll)'
    }
}
if (-not (Test-Path (Join-Path $atas 'ATAS.Indicators.dll'))) {
    throw "ATAS.Indicators.dll not found: $atas"
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Missing dotnet SDK. Install .NET 10 SDK for Windows.'
}
$tfm = 'net10.0-windows'
Write-Host "ATAS libraries: $atas"
Write-Host "Target framework: $tfm"
Write-Host 'Building HTF Side Candles Multi TF v3.4.11 (multi-TF EMA)...'
$buildArgs = @('build', $project, '-c', 'Release', '-f', $tfm, "-p:ATAS_BASE=$atas", '--nologo')
& dotnet @buildArgs 2>&1 | Tee-Object -FilePath $log
if ($LASTEXITCODE -ne 0) { throw "Build failed. Log: $log" }
$dll = Join-Path $root "Source\bin\Release\$tfm\HTF_Side_Candles.dll"
if (-not (Test-Path $dll)) { throw "DLL was not created: $dll" }
$out = Join-Path $root 'Output'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exportDll = Join-Path $out 'HTF_Side_Candles.dll'
Copy-Item -LiteralPath $dll -Destination $exportDll -Force
Write-Host "DLL created: $exportDll" -ForegroundColor Green
Write-Host 'BUILD ONLY: Nothing has been installed into ATAS.' -ForegroundColor Yellow
