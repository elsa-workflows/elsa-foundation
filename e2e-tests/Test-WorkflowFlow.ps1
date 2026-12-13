<#
.SYNOPSIS
    Single-activity workflow: login -> submit (definition + version) -> publish -> execute -> observe.
.DESCRIPTION
    Simplest end-to-end backend flow. Builds a one-node WriteLine workflow, runs it, and prints
    the resulting instance (status + activity executions). Pass ServerOutputPath to verify the exact
    WriteLine output from an owned host. The platform source harness also runs FaultControl and expects
    the same verdict to reject it. Requires the server running from source:
        dotnet run --project server/apps/Elsa.Workbench.Host/Elsa.Workbench.Host.csproj --launch-profile http
.EXAMPLE
    pwsh ./e2e-tests/Test-WorkflowFlow.ps1
    pwsh ./e2e-tests/Test-WorkflowFlow.ps1 -Message "Hi there"
#>
[CmdletBinding()]
param(
    [string] $BaseUrl  = "http://localhost:5095",
    [string] $Username = "admin",
    [string] $Password = "Password123!",
    [string] $Message  = "Hello World from the single-activity flow!",
    [string] $ServerOutputPath,
    [switch] $FaultControl
)
. "$PSScriptRoot/_ElsaCommon.ps1"
. "$PSScriptRoot/_WorkflowSmokeActivityEvidence.ps1"
. "$PSScriptRoot/_WorkflowFlowVerdict.ps1"

$activityType = if ($FaultControl) { 'Elsa.Fault' } else { 'Elsa.WriteLine' }
$inputKey = if ($FaultControl) { 'message' } else { 'text' }
Write-Host "== Single $activityType workflow ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password

$version = Invoke-Step "resolve $activityType" { Get-ActivityVersionId -Ctx $ctx -TypeKey $activityType }
$root = New-ActivityNode -NodeId 'write-root' -VersionId $version -Inputs @(
    (New-LiteralInput -ReferenceKey $inputKey -Value $Message)
)

$def = Invoke-Step "submit"  { Submit-Workflow -Ctx $ctx -Name "$activityType-$(Get-Date -Format HHmmss)-$(Get-Random -Max 9999)" -Description "single $activityType" -RootActivity $root }
Write-Host ("[submit]  definition={0} version={1}" -f $def.definition.id, $def.version.id)

$pub = Invoke-Step "publish" { Publish-WorkflowVersion -Ctx $ctx -VersionId $def.version.id }
Write-Host ("[publish] artifact={0}" -f $pub.artifactId)

$outputStart = ''
if ($PSBoundParameters.ContainsKey('ServerOutputPath')) {
    $outputStart = [string](Get-Content -LiteralPath $ServerOutputPath -Raw)
}

$run = Invoke-Step "execute" { Invoke-Artifact -Ctx $ctx -ArtifactId $pub.artifactId -SourceReferenceId $pub.sourceReferenceId }
Write-Host ("[execute] execution={0} dispatch={1}" -f $run.workflowExecutionId, $run.commandDispatchStatus)

Write-Host "[observe] instance detail:"
$inst = Wait-WorkflowInstance -Ctx $ctx -ExecutionId $run.workflowExecutionId -AwaitAdmission
Show-WorkflowInstance -Instance $inst
$faultedControl = $FaultControl -and $inst.instance.status -is [string] -and $inst.instance.status -ceq 'Faulted'
$deferred = Get-DeferredWorkflowSmokeActivities -Ctx $ctx -Instance $inst -ExecutionId $run.workflowExecutionId -Publication $pub -ExpectedCount 1
if ($faultedControl) {
    $faultActivities = Get-WorkflowSmokeActivityRows -Instance $inst -DeferredActivities $deferred
    $faultActivity = $faultActivities[0]
    if ($faultActivities.Count -ne 1 -or $faultActivity.executableNodeId -isnot [string] -or
        $faultActivity.executableNodeId -cne 'write-root' -or $faultActivity.activityType -isnot [string] -or
        $faultActivity.activityType -cnotmatch '(?:^|\.)Fault$' -or $faultActivity.status -isnot [string] -or
        $faultActivity.status -cne 'Faulted') {
        throw 'The fault control did not record the deliberately faulted activity.'
    }
}
$outputEvidence = @{}
if ($PSBoundParameters.ContainsKey('ServerOutputPath')) {
    $outputEvidence = @{
        ServerOutput = Get-WorkflowSmokeOutputAfterSnapshot -Path $ServerOutputPath -Snapshot $outputStart
        ExpectedMessage = $Message
    }
}
Assert-WorkflowFlowResult -Instance $inst -DeferredActivities $deferred @outputEvidence

if ($outputEvidence.Count -gt 0) {
    Write-Host "[server stdout] observed exact WriteLine message: $Message"
} else {
    Write-Host "Workflow and activity completed. Verify the exact line in the server console:"
    Write-Host "  $Message"
}
