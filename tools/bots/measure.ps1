<#
  Runs the measurement matrix for docs/measurements.md.

  For every configuration it starts a fresh server on a private port, runs the bots against
  it, stops the server, and stores the bots' report. Raw reports go to -Out, and rows.md
  holds the markdown table rows. Needs Go on PATH (or in C:\Program Files\Go\bin).

    pwsh tools\bots\measure.ps1                 # full matrix, about 8 minutes
    pwsh tools\bots\measure.ps1 -Duration 10    # quick pass
#>
param(
  [int]$Duration = 30,
  [int]$Warmup = 5,
  [string]$Out = "$PSScriptRoot\..\..\docs\measurements-raw",
  [int]$Port = 18080
)
$ErrorActionPreference = "Stop"
$env:Path = "C:\Program Files\Go\bin;" + $env:Path
$root = Resolve-Path "$PSScriptRoot\..\.."
$bin = Join-Path $env:TEMP "neon-measure"
New-Item -ItemType Directory -Force $bin, $Out | Out-Null

Push-Location "$root\server";      go build -o "$bin\server.exe" .; Pop-Location
Push-Location "$root\tools\bots";  go build -o "$bin\bots.exe" .;   Pop-Location

# label, bots, proto, delta, tick Hz
$matrix = @(
  @("A1 10 bots",            10,  "binary", $true,  30),
  @("A2 50 bots",            50,  "binary", $true,  30),
  @("A3 100 bots",           100, "binary", $true,  30),
  @("A4 200 bots (stress)",  200, "binary", $true,  30),
  @("B1 50 bots JSON",       50,  "json",   $false, 30),
  @("B2 50 bots binary full",50,  "binary", $false, 30),
  @("B3 50 bots binary delta",50, "binary", $true,  30),
  @("C1 100 bots 20 Hz",     100, "binary", $true,  20),
  @("C2 100 bots 60 Hz",     100, "binary", $true,  60)
)

$rows = @()
foreach ($m in $matrix) {
  $label, $n, $proto, $delta, $tick = $m
  Write-Host "=== $label ($proto, delta=$delta, $tick Hz) ==="
  $deltaArg = if ($delta) { "-delta=true" } else { "-delta=false" }
  $srv = Start-Process -FilePath "$bin\server.exe" -PassThru -WindowStyle Hidden `
    -ArgumentList "-addr","127.0.0.1:$Port","-join-limit","0","-allow-solo","-tick","$tick","-proto",$proto,$deltaArg `
    -RedirectStandardError "$bin\server.err" -RedirectStandardOutput "$bin\server.out"
  Start-Sleep -Seconds 1
  try {
    $botsDelta = if ($delta) { "-delta=true" } else { "-delta=false" }
    $text = & "$bin\bots.exe" -url "http://127.0.0.1:$Port" -n $n -duration "${Duration}s" -warmup "${Warmup}s" `
      -proto $proto $botsDelta -row $label | Out-String
  } finally {
    Stop-Process -Id $srv.Id -Force
    Start-Sleep -Seconds 1
  }
  $file = ($label -replace '[^A-Za-z0-9]+', '_') + ".txt"
  Set-Content -Path (Join-Path $Out $file) -Value $text -Encoding utf8
  Write-Host $text
  $rows += ($text -split "`r?`n" | Where-Object { $_ -match '^\| ' })
}
Set-Content -Path (Join-Path $Out "rows.md") -Value $rows -Encoding utf8
Write-Host "done: $Out"
