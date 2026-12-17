# Starts the Neon Arena server for LAN play and prints the link to share.
#   powershell -ExecutionPolicy Bypass -File scripts\lan-server.ps1 [-Solo]
# The first run asks for admin once, to add a Windows Firewall rule for TCP 8080.
param([int]$Port = 8080, [switch]$Solo)

$rule = "Neon Arena $Port"
if (-not (Get-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue)) {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrator')
    $cmd = "New-NetFirewallRule -DisplayName '$rule' -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow -Profile Any | Out-Null"
    if ($admin) { Invoke-Expression $cmd }
    else { Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -Command $cmd" }
}

$ips = Get-NetIPAddress -AddressFamily IPv4 | Where-Object {
    $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' -and $_.InterfaceAlias -notmatch 'WARP|vEthernet|VirtualBox|VMware|Loopback' }
Write-Host ""
Write-Host "Players on the same Wi-Fi/LAN open:" -ForegroundColor Cyan
foreach ($i in $ips) { Write-Host ("   http://{0}:{1}/" -f $i.IPAddress, $Port) -ForegroundColor Green }
Write-Host ""

$env:Path = "C:\Program Files\Go\bin;" + $env:Path
Set-Location (Join-Path $PSScriptRoot '..\server')
$args = @('run', '.', '-addr', "0.0.0.0:$Port", '-static', '../client-build')
if ($Solo) { $args += '-allow-solo' }
& go @args
