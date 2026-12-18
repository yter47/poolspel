<#
.SYNOPSIS
  Startar PoolSpel: backend (.NET, port 5000) och frontend (Angular, port 4200) i varsitt fönster.

.EXAMPLE
  .\start.ps1             # starta allt och öppna webbläsaren
  .\start.ps1 -NoBrowser  # starta utan att öppna webbläsaren
  .\start.ps1 -Stop       # stoppa backend och frontend

  Enklast: dubbelklicka på start.cmd (eller stop.cmd).
#>
param(
    [switch]$NoBrowser,
    [switch]$Stop
)

$ErrorActionPreference = 'Stop'

# Git Bash (mintty) reads our output through a pipe and expects UTF-8.
if ([Console]::IsOutputRedirected) { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 }

$root     = $PSScriptRoot
$backend  = Join-Path $root 'backend\PoolSpel.Api'
$frontend = Join-Path $root 'frontend'

$BackendPort  = 5000
$FrontendPort = 4200
$DbPort       = 5432

# Angulars dev-server lyssnar bara på IPv6 (::1), backend på båda – testa båda adresserna
function Test-Port([int]$Port) {
    foreach ($address in @('127.0.0.1', '::1')) {
        $ip = [System.Net.IPAddress]::Parse($address)
        $client = New-Object System.Net.Sockets.TcpClient($ip.AddressFamily)
        try {
            $connect = $client.BeginConnect($ip, $Port, $null, $null)
            if ($connect.AsyncWaitHandle.WaitOne(300) -and $client.Connected) {
                $client.EndConnect($connect)
                return $true
            }
        } catch {
            # prova nästa adress
        } finally {
            $client.Close()
        }
    }
    return $false
}

# Processer (bara dotnet/node/PoolSpel) som lyssnar på en port
function Get-AppProcessOnPort([int]$Port) {
    $owners = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique
    foreach ($id in $owners) {
        $p = Get-Process -Id $id -ErrorAction SilentlyContinue
        if ($p -and $p.ProcessName -match '^(dotnet|node|PoolSpel\.Api)$') { $p }
    }
}

# ---------------------------------------------------------------------------
# Stopp
# ---------------------------------------------------------------------------
if ($Stop) {
    $found = $false
    foreach ($port in @($BackendPort, $FrontendPort)) {
        foreach ($p in Get-AppProcessOnPort $port) {
            Write-Host "Stoppar $($p.ProcessName) (pid $($p.Id)) på port $port"
            Stop-Process -Id $p.Id -Force -Confirm:$false
            $found = $true
        }
    }
    if (-not $found) { Write-Host 'Inget PoolSpel körs på port 5000 eller 4200.' }
    return
}

# ---------------------------------------------------------------------------
# Förkontroller
# ---------------------------------------------------------------------------
function Assert-Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) {
        Write-Host "Saknas: $Name. $Hint" -ForegroundColor Red
        exit 1
    }
}
Assert-Command 'dotnet'  'Installera .NET 8 SDK: https://dotnet.microsoft.com/download'
Assert-Command 'npm.cmd' 'Installera Node.js 18+: https://nodejs.org/'

if (-not (Test-Port $DbPort)) {
    Write-Host "Varning: PostgreSQL svarar inte på port $DbPort - backend startar inte utan databasen." -ForegroundColor Yellow
    Write-Host '         Starta PostgreSQL-tjänsten först (Tjänster -> postgresql-x64-...).' -ForegroundColor Yellow
}

if (-not (Test-Path (Join-Path $frontend 'node_modules'))) {
    Write-Host 'Installerar npm-paket (första gången)...'
    Push-Location $frontend
    try { & npm.cmd install } finally { Pop-Location }
}

# Startar ett kommando i ett nytt PowerShell-fönster med titel
function Start-Window([string]$Title, [string]$Directory, [string]$Command) {
    $dir = $Directory.Replace("'", "''")
    $script = "`$host.UI.RawUI.WindowTitle = '$Title'; Set-Location -LiteralPath '$dir'; $Command"
    Start-Process powershell.exe -ArgumentList @('-NoExit', '-ExecutionPolicy', 'Bypass', '-Command', $script) | Out-Null
}

# ---------------------------------------------------------------------------
# Backend
# ---------------------------------------------------------------------------
if (Test-Port $BackendPort) {
    Write-Host "Backend kör redan på port $BackendPort - hoppar över." -ForegroundColor Yellow
} else {
    Write-Host "Startar backend  -> http://localhost:$BackendPort (Swagger: /swagger)"
    Start-Window 'PoolSpel backend' $backend 'dotnet run --launch-profile http'
}

# ---------------------------------------------------------------------------
# Frontend
# ---------------------------------------------------------------------------
if (Test-Port $FrontendPort) {
    Write-Host "Frontend kör redan på port $FrontendPort - hoppar över." -ForegroundColor Yellow
} else {
    Write-Host "Startar frontend -> http://localhost:$FrontendPort"
    Start-Window 'PoolSpel frontend' $frontend 'npm.cmd start'
}

# ---------------------------------------------------------------------------
# Vänta in och öppna webbläsaren
# ---------------------------------------------------------------------------
Write-Host 'Väntar på att frontend ska bli redo...'
$deadline = (Get-Date).AddSeconds(120)
while (-not (Test-Port $FrontendPort) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }

if (Test-Port $FrontendPort) {
    Write-Host "Klart! PoolSpel körs på http://localhost:$FrontendPort" -ForegroundColor Green
    if (-not $NoBrowser) { Start-Process "http://localhost:$FrontendPort" }
} else {
    Write-Host 'Frontend svarade inte inom 2 minuter - kolla fönstret "PoolSpel frontend".' -ForegroundColor Red
}

Write-Host 'Stäng fönstren (eller kör stop.cmd) för att stoppa.'
