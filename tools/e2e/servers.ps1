<#
.SYNOPSIS
    Starts or stops the local test servers the fixture points at.

.DESCRIPTION
      SSH + SFTP echo server  127.0.0.1:2222  (demo / secret; any public key)
      FTP server              127.0.0.1:2121  (demo / secret)
      FTPS (explicit TLS)     127.0.0.1:2122  (demo / secret, self-signed)
      RDP                     127.0.0.1:3390  (demo / secret, self-signed) plain
                                              graphics, honours resize requests
      RDP, graphics pipeline  127.0.0.1:3391  the same, offering H.264

        tools\e2e\servers.ps1 start [-Dir <fixture>] [-ExitAfter <secs>] [-RdpArgs '<options>'] [-Only <name>]
        tools\e2e\servers.ps1 stop [-Only <name>]
        tools\e2e\servers.ps1 status

    -ExitAfter makes shells log out on their own (automatic pane close).

    -Only names one server (ssh, ftp, ftps, rdp, rdp-gfx): stop ends that
    one and leaves the others running, and start starts it again without
    touching them. Stopping the SSH server under a session is how a lost
    connection is played: the pane stays, saying so, to be reconnected once
    the server is back.

    The RDP servers start only when tools\e2e\make-rdp-server.ps1 has built
    them. Both paste whatever the app announces on its clipboard and log its
    size, never its contents (rdp_server.log, rdp_gfx_server.log). -RdpArgs
    replaces the options of the one on 3390, for example
    '--copy-text hello' to have it copy that text on its side instead,
    '--end-after 10' to have it end every session ten seconds after it
    started the way a host does over its idle time limit (the pane stays,
    to be reconnected), or '--sign-out-after 10' for a sign-out (the pane
    closes). Without --paste among them it never asks for what the
    clipboard holds.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('start', 'stop', 'status')]
    [string]$Action,
    [string]$Dir,
    [int]$ExitAfter = 0,
    [string]$RdpArgs = '--paste',
    [ValidateSet('', 'ssh', 'ftp', 'ftps', 'rdp', 'rdp-gfx')]
    [string]$Only = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$Core = Join-Path $Root 'core'
if (-not $Dir) { $Dir = Join-Path $Root 'build\e2e' }
$Bin = Join-Path $Core 'target\debug\examples'
$RdpBin = Join-Path $Root 'build\e2e-rdp\target\release'
$HasRdp = Test-Path (Join-Path $RdpBin 'rdpsrv.exe')
$Ports = [ordered]@{ ssh = 2222; ftp = 2121; ftps = 2122 }
if ($HasRdp) { $Ports['rdp'] = 3390; $Ports['rdp-gfx'] = 3391 }

$extra = @(
    (Join-Path $env:USERPROFILE '.cargo\bin'),
    'C:\Program Files\LLVM\bin',
    'C:\Program Files\CMake\bin'
) | Where-Object { (Test-Path $_) -and (($env:PATH -split ';') -notcontains $_) }
if ($extra) { $env:PATH = ($extra -join ';') + ';' + $env:PATH }

function Test-Port([int]$port) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $pending = $client.BeginConnect('127.0.0.1', $port, $null, $null)
        if (-not $pending.AsyncWaitHandle.WaitOne(500)) { return $false }
        $client.EndConnect($pending)
        return $true
    }
    catch { return $false }
    finally { $client.Close() }
}

function Get-TestServers {
    Get-Process -Name 'echo_server', 'ftp_server', 'rdpsrv' -ErrorAction SilentlyContinue | Where-Object {
        try {
            $_.Path -and ($_.Path.StartsWith($Bin, [System.StringComparison]::OrdinalIgnoreCase) -or
                          $_.Path.StartsWith($RdpBin, [System.StringComparison]::OrdinalIgnoreCase))
        }
        catch { $false }
    }
}

# The one test server that listens on a port: told apart from its
# neighbours of the same program by the "--port <n>" it was started with.
function Get-TestServerOn([int]$port) {
    $ids = @(Get-TestServers | ForEach-Object { $_.Id })
    if ($ids.Count -eq 0) { return @() }
    $listening = @(Get-CimInstance Win32_Process -Filter "Name = 'echo_server.exe' OR Name = 'ftp_server.exe' OR Name = 'rdpsrv.exe'" |
        Where-Object { ($ids -contains [int]$_.ProcessId) -and ($_.CommandLine -match "--port\s+$port(\s|$)") } |
        ForEach-Object { [int]$_.ProcessId })
    @(Get-TestServers | Where-Object { $listening -contains $_.Id })
}

function Stop-TestServers {
    # Wrapped as a whole: an "if" used as a value hands back one process bare and none as nothing.
    $running = @(if ($Only) { Get-TestServerOn $Ports[$Only] } else { Get-TestServers })
    if ($running.Count -gt 0) {
        $running | Stop-Process -Force
        $running | ForEach-Object { try { $_.WaitForExit(3000) | Out-Null } catch { } }
    }
}

function Show-Status {
    $parts = foreach ($name in $Ports.Keys) {
        $state = if (Test-Port $Ports[$name]) { 'up' } else { 'DOWN' }
        "${name}: $state"
    }
    if (-not $HasRdp) { $parts += 'rdp: not built (tools\e2e\make-rdp-server.ps1)' }
    Write-Host ($parts -join '   ')
}

function Start-Server([string]$path, [string[]]$arguments, [string]$log) {
    if (-not (Test-Path $path)) { return $false }
    $quoted = ($arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
    # Through the shell, with cmd doing the redirection: started any other
    # way the server inherits this script's output handles, and a caller
    # piping the script's output would wait until the server exits.
    $logFile = Join-Path $Dir "$log.log"
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $env:ComSpec
    $psi.Arguments = "/d /c `"`"$path`" $quoted > `"$logFile`" 2>&1`""
    $psi.UseShellExecute = $true
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    [System.Diagnostics.Process]::Start($psi) | Out-Null
    return $true
}

switch ($Action) {
    'start' {
        if (-not (Test-Path (Join-Path $Dir 'host_key'))) { throw "no fixture at $Dir; run tools\e2e\make-fixture.ps1 first" }
        if ($Only -and -not $Ports.Contains($Only)) { throw "the $Only server is not built (tools\e2e\make-rdp-server.ps1)" }
        Stop-TestServers
        if (-not $Only) {
            Write-Host '==> building the test servers'
            Push-Location $Core
            try {
                cargo build -q --examples --features test-support
                if ($LASTEXITCODE -ne 0) { throw "cargo build failed (exit code $LASTEXITCODE)" }
            }
            finally { Pop-Location }
        }

        $echoArgs = @('--key', (Join-Path $Dir 'host_key'), '--port', '2222')
        if ($ExitAfter -gt 0) { $echoArgs += @('--exit-after', "$ExitAfter") }
        $ftpRoot = Join-Path $Dir 'ftp-root'
        $wants = { param($name) (-not $Only) -or ($Only -eq $name) }
        if (& $wants 'ssh') { Start-Server (Join-Path $Bin 'echo_server.exe') $echoArgs 'echo_server' | Out-Null }
        if (& $wants 'ftp') { Start-Server (Join-Path $Bin 'ftp_server.exe') @('--port', '2121', '--root', $ftpRoot) 'ftp_server' | Out-Null }
        if (& $wants 'ftps') { Start-Server (Join-Path $Bin 'ftp_server.exe') @('--port', '2122', '--root', $ftpRoot, '--tls') 'ftps_server' | Out-Null }
        if ($HasRdp) {
            $rdp = Join-Path $RdpBin 'rdpsrv.exe'
            $plain = @('--port', '3390') + @($RdpArgs -split '\s+' | Where-Object { $_ })
            if (& $wants 'rdp') { Start-Server $rdp $plain 'rdp_server' | Out-Null }
            if (& $wants 'rdp-gfx') { Start-Server $rdp @('--port', '3391', '--graphics-pipeline', '--paste') 'rdp_gfx_server' | Out-Null }
        }

        $wanted = @(if ($Only) { $Ports[$Only] } else { $Ports.Values })
        for ($i = 0; $i -lt 60; $i++) {
            if (@($wanted | Where-Object { -not (Test-Port $_) }).Count -eq 0) { break }
            Start-Sleep -Milliseconds 500
        }
        Show-Status
    }
    'stop' {
        if ($Only -and -not $Ports.Contains($Only)) { throw "there is no $Only server here" }
        Stop-TestServers
        if ($Only) { Write-Host "the $Only test server is stopped" } else { Write-Host 'test servers stopped' }
    }
    'status' {
        Show-Status
    }
}
