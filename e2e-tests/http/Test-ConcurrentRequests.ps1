<#
.SYNOPSIS
    Concurrent requests to one HTTP workflow each get their own answer and their own completed run.
.DESCRIPTION
    Publishes HttpEndpoint -> WriteHttpResponse, which answers with the route value it was called with, and calls it from
    several clients at once. Needs PowerShell 7 (ForEach-Object -Parallel) and the server running from source
    (see ../README.md).
#>
#requires -Version 7.0
[CmdletBinding()]
param(
    [string] $BaseUrl  = "http://localhost:5095",
    [string] $Username = "admin",
    [string] $Password = "Password123!",
    [int] $Clients = 16,
    [int] $Requests = 64
)
. "$PSScriptRoot/../_ElsaCommon.ps1"

Write-Host "== $Requests requests from $Clients clients ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password
$sequence = Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.Sequence'
$path = "concurrent-$(Get-Random -Maximum 999999)"

$endpoint = New-ActivityNode -NodeId 'http-in' -VersionId (Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.HttpEndpoint') -Inputs @(
    (New-LiteralInput -ReferenceKey 'Path' -Value "$path/{caller}"),
    (New-LiteralInput -ReferenceKey 'CanStartWorkflow' -Value $true),
    (New-LiteralInput -ReferenceKey 'SupportedMethods' -Value @('GET'))
)
$endpoint.outputs = @(@{ referenceKey = 'RouteData'; value = @{ value = @{ referenceKey = 'route' }; expressionType = 'Variable' } })
$response = New-ActivityNode -NodeId 'answer' -VersionId (Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.WriteHttpResponse') -Inputs @(
    @{ referenceKey = 'Body'; value = @{ value = "'caller ' + getVariable('route').caller"; expressionType = 'JavaScript' } }
)
$root = New-ActivityNode -NodeId 'root' -VersionId $sequence -Structure (New-SequenceStructure -Activities @($endpoint, $response))
$definition = Invoke-Step 'submit' { Submit-Workflow -Ctx $ctx -Name $path -RootActivity $root -Variables @((New-VariableDef -Key 'route' -Alias 'Object')) }
Invoke-Step 'publish' { Publish-WorkflowVersion -Ctx $ctx -VersionId $definition.version.id } | Out-Null

$answers = @(1..$Requests | ForEach-Object -ThrottleLimit $Clients -Parallel {
    $answer = Invoke-WebRequest "$using:BaseUrl/workflows/http/$using:path/$_" -SkipHttpErrorCheck
    [pscustomobject]@{ Right = $answer.StatusCode -eq 200 -and $answer.Content -ceq "caller $_"; Run = "$($answer.Headers['x-elsa-workflow-instance-id'])" }
})
Assert-That 'every request got its own answer' (@($answers | Where-Object Right).Count -eq $Requests) "right = $(@($answers | Where-Object Right).Count)"
Assert-That 'every request had its own run' (@($answers.Run | Sort-Object -Unique).Count -eq $Requests)

# A caller is answered from the committed response, which can be just before its run ends.
$deadline = (Get-Date).AddSeconds(15)
do {
    $completed = @((Invoke-RestMethod "$BaseUrl/runtime/workflows/instances/page?definitionId=$($definition.definition.id)&status=Completed&take=100" -WebSession $ctx.Session).items)
} while ($completed.Count -lt $Requests -and (Get-Date) -lt $deadline)
Assert-That 'every run completed' ($completed.Count -eq $Requests) "completed = $($completed.Count)"
