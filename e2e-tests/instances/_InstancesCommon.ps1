<#
.SYNOPSIS
    Shared helpers for the instance query scripts.
#>
. "$PSScriptRoot/../_ElsaCommon.ps1"

function ConvertTo-QueryString {
    param([hashtable] $Query)
    if (-not $Query -or $Query.Count -eq 0) { return "" }
    ($Query.GetEnumerator() | Where-Object { $null -ne $_.Value -and $_.Value -ne "" } |
        ForEach-Object { "{0}={1}" -f $_.Key, [uri]::EscapeDataString([string]$_.Value) }) -join '&'
}

# GET runtime/workflows/instances/page (paged contract). Returns the raw view ({ items, nextCursor|cursor, ... }).
function Get-InstancesPage {
    param([Parameter(Mandatory)] $Ctx, [hashtable] $Query = @{})
    $qs = ConvertTo-QueryString $Query
    $url = "$($Ctx.BaseUrl)/runtime/workflows/instances/page"
    if ($qs) { $url += "?$qs" }
    Invoke-RestMethod $url -WebSession $Ctx.Session -UseBasicParsing
}

# A SetCorrelationId intrinsic node (elsa.intrinsic.set-correlation-id@1) that stamps the instance correlation id.
function New-SetCorrelationIdNode {
    param([Parameter(Mandatory)][string] $NodeId, [Parameter(Mandatory)][string] $Value)
    @{
        nodeId = $NodeId; activityVersionId = "elsa.intrinsic.set-correlation-id@1"; outputs = @()
        intrinsic = @{ kind = "setCorrelationId"; valueType = @{ alias = "String"; collectionKind = "single" } }
        inputs = @( (New-LiteralInput -ReferenceKey "value" -Value $Value) )
    }
}
