<#
.SYNOPSIS
    The owned-server lifecycle never stops a process it did not start (#2329).
.DESCRIPTION
    Needs no Elsa server and no build. This script listens on a free loopback port itself, then drives
    _ServerLifecycle.ps1 at that port the way a script that restarts a server would. Stopping the listener would end
    this script.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/_ElsaCommon.ps1"
. "$PSScriptRoot/_ServerLifecycle.ps1"

# The message of the error a script block throws, or $null when it does not throw.
function Get-ThrownMessage {
    param([Parameter(Mandatory)][scriptblock] $Action)
    try { & $Action | Out-Null; return $null } catch { return $_.Exception.Message }
}

$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try {
    $port = $listener.LocalEndpoint.Port
    $baseUrl = "http://127.0.0.1:$port"
    $unused = Join-Path ([IO.Path]::GetTempPath()) "elsa-guard-$([guid]::NewGuid().ToString('N'))"
    $attempts = [ordered]@{
        'choosing an occupied port'   = { Resolve-ElsaServerBaseUrl -BaseUrl $baseUrl }
        'starting on an occupied port' = { Start-OwnedElsaServer -BaseUrl $baseUrl -ContentRoot $unused }
    }
    foreach ($attempt in $attempts.GetEnumerator()) {
        $refusal = Get-ThrownMessage $attempt.Value
        Assert-That "$($attempt.Key) is refused, naming the port and the process" `
            ("$refusal" -match "Port $port\b" -and "$refusal" -match "pid $PID\b") "message: $refusal"
    }

    $restart = Get-ThrownMessage { Restart-OwnedElsaServer }
    Assert-That 'restart without an owned server is refused' ("$restart" -match 'has not started a server') "message: $restart"
    Stop-OwnedElsaServer
    Remove-OwnedElsaServer

    Assert-That 'the port derives from the base URL' ((Get-ElsaServerPort -BaseUrl 'http://localhost:5295/') -eq 5295)
    Assert-That 'an owned server without -BaseUrl gets a free port, not 5095' ((Get-ElsaServerPort -BaseUrl (Resolve-ElsaServerBaseUrl)) -ne 5095)
} finally {
    $listener.Stop()
}
