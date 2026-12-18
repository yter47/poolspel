<#
.SYNOPSIS
  Startar PoolSpel: backend (.NET, port 5000) och frontend (Angular, port 4200) i varsitt fönster.

.EXAMPLE
  .\start.ps1             # starta allt och öppna webbläsaren
  .\start.ps1 -NoBrowser  # starta utan att öppna webbläsaren
  .\start.ps1 -Lan        # starta så att mobilen når appen på samma nätverk
  .\start.ps1 -Firewall   # öppna port 4200 i brandväggen (privat nätverk, kräver admin)
  .\start.ps1 -App        # bygg appen, kör allt i backend (port 5000) + HTTPS via Tailscale
  .\start.ps1 -Stop       # stoppa backend och frontend

  Enklast: dubbelklicka på start.cmd (eller stop.cmd).
#>
param(
    [switch]$NoBrowser,
    [switch]$Lan,
    [switch]$App,
    [switch]$Firewall,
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
$FirewallRuleName = 'PoolSpel frontend (TCP 4200, privat nätverk)'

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

# Lyssnar frontend på alla nätverkskort (och inte bara localhost)?
function Test-FrontendOnLan {
    $addrs = Get-NetTCPConnection -LocalPort $FrontendPort -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty LocalAddress
    return [bool]($addrs | Where-Object { $_ -in @('0.0.0.0', '::') })
}

# IPv4-adresser som mobilen kan nå: hemnätverket (kortet med standard-gateway) och Tailscale
function Get-LanAddresses {
    $result = @()
    foreach ($cfg in Get-NetIPConfiguration -ErrorAction SilentlyContinue) {
        if ($cfg.NetAdapter.Status -ne 'Up' -or -not $cfg.IPv4Address) { continue }
        $isTailscale = $cfg.InterfaceAlias -like '*Tailscale*' -or $cfg.InterfaceDescription -like '*Tailscale*'
        if ($cfg.IPv4DefaultGateway -or $isTailscale) {
            foreach ($ip in $cfg.IPv4Address) {
                $result += [pscustomobject]@{
                    Alias     = $cfg.InterfaceAlias
                    Address   = $ip.IPAddress
                    Tailscale = $isTailscale
                    Category  = (Get-NetConnectionProfile -InterfaceIndex $cfg.InterfaceIndex -ErrorAction SilentlyContinue).NetworkCategory
                }
            }
        }
    }
    return $result
}

# ---------------------------------------------------------------------------
# Brandvägg: släpp in port 4200 på privata nätverk (körs som administratör)
# ---------------------------------------------------------------------------
if ($Firewall) {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host 'Brandväggsregeln kräver administratör - Windows frågar om lov...'
        $proc = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Firewall')
        if ($proc.ExitCode -eq 0) { Write-Host 'Klart.' -ForegroundColor Green } else { Write-Host 'Avbröts eller misslyckades.' -ForegroundColor Red }
        return
    }
    if (Get-NetFirewallRule -DisplayName $FirewallRuleName -ErrorAction SilentlyContinue) {
        Write-Host "Regeln '$FirewallRuleName' finns redan."
    } else {
        New-NetFirewallRule -DisplayName $FirewallRuleName -Direction Inbound -Action Allow `
            -Protocol TCP -LocalPort $FrontendPort -Profile Private | Out-Null
        Write-Host "Skapade brandväggsregeln '$FirewallRuleName'." -ForegroundColor Green
    }
    Start-Sleep -Seconds 2
    return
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
# App-läge: produktionsbygge som backend serverar, HTTPS via Tailscale
# ---------------------------------------------------------------------------
function Test-AppServed {
    try {
        $r = Invoke-WebRequest "http://localhost:$BackendPort/manifest.webmanifest" -UseBasicParsing -TimeoutSec 3
        return $r.StatusCode -eq 200
    } catch { return $false }
}

function Get-TailscaleExe {
    $cmd = Get-Command tailscale -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $path = Join-Path $env:ProgramFiles 'Tailscale\tailscale.exe'
    if (Test-Path $path) { return $path }
    return $null
}

if ($App) {
    Write-Host 'Bygger appen (produktionsbygge)...'
    Push-Location $frontend
    try { & npm.cmd run build --silent } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { Write-Host 'Bygget misslyckades.' -ForegroundColor Red; exit 1 }

    # En backend som startades före den här versionen serverar inte appen - starta om den.
    if ((Test-Port $BackendPort) -and -not (Test-AppServed)) {
        Write-Host 'Startar om backend så att den serverar appen...' -ForegroundColor Yellow
        foreach ($p in Get-AppProcessOnPort $BackendPort) { Stop-Process -Id $p.Id -Force -Confirm:$false }
        $wait = (Get-Date).AddSeconds(10)
        while ((Test-Port $BackendPort) -and (Get-Date) -lt $wait) { Start-Sleep -Milliseconds 300 }
    }
    if (-not (Test-Port $BackendPort)) {
        Write-Host "Startar PoolSpel -> http://localhost:$BackendPort"
        Start-Window 'PoolSpel' $backend 'dotnet run --launch-profile http'
    }

    Write-Host 'Väntar på att appen ska bli redo...'
    $deadline = (Get-Date).AddSeconds(120)
    while (-not (Test-AppServed) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 700 }
    if (-not (Test-AppServed)) {
        Write-Host 'Appen svarade inte inom 2 minuter - kolla fönstret "PoolSpel".' -ForegroundColor Red
        exit 1
    }
    Write-Host "Klart! PoolSpel körs på http://localhost:$BackendPort" -ForegroundColor Green

    $tailscale = Get-TailscaleExe
    if (-not $tailscale) {
        Write-Host ''
        Write-Host 'Tailscale hittades inte. Installera från https://tailscale.com/download och kör igen' -ForegroundColor Yellow
        Write-Host 'för att nå appen med HTTPS från mobilen, även hemifrån.' -ForegroundColor Yellow
    } else {
        $state = $null
        try { $state = ((& $tailscale status --json) | ConvertFrom-Json).BackendState } catch { }
    }
    if ($tailscale -and $state -ne 'Running') {
        Write-Host ''
        Write-Host "Tailscale är installerat men inte igång ($state)." -ForegroundColor Yellow
        Write-Host 'Logga in via Tailscale-ikonen i aktivitetsfältet och kör sedan "poolspel app" igen.' -ForegroundColor Yellow
    } elseif ($tailscale) {
        Write-Host ''
        Write-Host 'Delar appen i ditt tailnet med HTTPS (tailscale serve)...'
        # Första gången kan Tailscale be dig slå på HTTPS/Serve via en länk.
        & $tailscale serve --bg $BackendPort
        if ($LASTEXITCODE -eq 0) {
            $dns = $null
            try { $dns = ((& $tailscale status --json) | ConvertFrom-Json).Self.DNSName.TrimEnd('.') } catch { }
            if ($dns) {
                Write-Host ''
                Write-Host 'Öppna på mobilen (Tailscale påslaget):' -ForegroundColor Green
                Write-Host "  https://$dns" -ForegroundColor Cyan
                Write-Host '  Safari: Dela -> Lägg till på hemskärmen, så installeras den som app.'
                Write-Host '  Bara dina egna enheter i Tailscale kommer åt adressen.'
            }
        } else {
            Write-Host 'tailscale serve misslyckades - se meddelandet ovan.' -ForegroundColor Red
        }
    }

    if (-not $NoBrowser) { Start-Process "http://localhost:$BackendPort" }
    Write-Host ''
    Write-Host 'Stäng fönstret "PoolSpel" (eller kör stop.cmd) för att stoppa.'
    return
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
# I LAN-läge måste frontend lyssna på alla nätverkskort; körs den bara lokalt startas den om.
if ($Lan -and (Test-Port $FrontendPort) -and -not (Test-FrontendOnLan)) {
    Write-Host 'Frontend kör bara lokalt - startar om den för mobilen...' -ForegroundColor Yellow
    foreach ($p in Get-AppProcessOnPort $FrontendPort) { Stop-Process -Id $p.Id -Force -Confirm:$false }
    $wait = (Get-Date).AddSeconds(10)
    while ((Test-Port $FrontendPort) -and (Get-Date) -lt $wait) { Start-Sleep -Milliseconds 300 }
}

if (Test-Port $FrontendPort) {
    Write-Host "Frontend kör redan på port $FrontendPort - hoppar över." -ForegroundColor Yellow
} elseif ($Lan) {
    Write-Host "Startar frontend -> http://localhost:$FrontendPort (nåbar från mobilen)"
    Start-Window 'PoolSpel frontend (mobil)' $frontend 'npm.cmd start -- --host 0.0.0.0'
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

# ---------------------------------------------------------------------------
# Mobil: visa adresser och kontrollera brandvägg/nätverksprofil
# ---------------------------------------------------------------------------
if ($Lan -and (Test-FrontendOnLan)) {
    $addresses = @(Get-LanAddresses)
    Write-Host ''
    if ($addresses.Count -eq 0) {
        Write-Host 'Hittade ingen nätverksadress - är datorn ansluten till nätverket?' -ForegroundColor Red
    } else {
        Write-Host 'Öppna på mobilen:' -ForegroundColor Green
        foreach ($a in $addresses) {
            $label = if ($a.Tailscale) { 'via Tailscale, även hemifrån' } else { "samma nätverk ($($a.Alias))" }
            Write-Host ("  http://{0}:{1}   {2}" -f $a.Address, $FrontendPort, $label) -ForegroundColor Cyan
        }
        Write-Host '  Tips: Dela -> Lägg till på hemskärmen i Safari, så öppnas den som en app.'
    }

    $hasRule = [bool](Get-NetFirewallRule -DisplayName $FirewallRuleName -ErrorAction SilentlyContinue)
    $public = @($addresses | Where-Object { -not $_.Tailscale -and $_.Category -eq 'Public' })
    if (-not $hasRule -or $public.Count -gt 0) {
        Write-Host ''
        Write-Host 'Innan mobilen kommer åt datorn:' -ForegroundColor Yellow
        if (-not $hasRule) {
            Write-Host '  * Öppna port 4200 i brandväggen en gång: poolspel firewall  (eller .\start.ps1 -Firewall)' -ForegroundColor Yellow
        }
        foreach ($a in $public) {
            Write-Host "  * Nätverket '$($a.Alias)' är markerat som Offentligt. Om det är ditt hemnätverk:" -ForegroundColor Yellow
            Write-Host '    Inställningar -> Nätverk och internet -> ' -NoNewline -ForegroundColor Yellow
            Write-Host "$($a.Alias) -> Typ av nätverksprofil: Privat" -ForegroundColor Yellow
        }
        Write-Host '  * Om Windows frågar om Node.js får använda nätverket: tillåt för privata nätverk.' -ForegroundColor Yellow
    }
    Write-Host ''
}

Write-Host 'Stäng fönstren (eller kör stop.cmd) för att stoppa.'
