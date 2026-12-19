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
$runStatus = Get-WorkflowSmokeRequiredProperty -Object $inst.instance -Name 'status'
$faultedControl = $FaultControl -and $runStatus -is [string] -and
    [string]::Equals($runStatus, 'Faulted', [StringComparison]::Ordinal)
$deferred = Get-DeferredWorkflowSmokeActivities -Ctx $ctx -Instance $inst -ExecutionId $run.workflowExecutionId -Publication $pub -ExpectedCount 1
if ($faultedControl) {
    $faultActivities = Get-WorkflowSmokeActivityRows -Instance $inst -DeferredActivities $deferred
    if ($faultActivities.Count -ne 1) {
        throw 'The fault control did not record exactly one activity.'
    }
    $faultActivity = $faultActivities[0]
    $node = Get-WorkflowSmokeRequiredProperty -Object $faultActivity -Name 'executableNodeId'
    $type = Get-WorkflowSmokeRequiredProperty -Object $faultActivity -Name 'activityType'
    $status = Get-WorkflowSmokeRequiredProperty -Object $faultActivity -Name 'status'
    $startedAt = Get-WorkflowSmokeRequiredProperty -Object $faultActivity -Name 'startedAt'
    $parsedStart = [DateTimeOffset]::MinValue
    $hasStart = $startedAt -is [datetime] -or $startedAt -is [datetimeoffset] -or
        ($startedAt -is [string] -and $startedAt -cmatch '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})\z' -and
            [DateTimeOffset]::TryParse($startedAt, [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::None, [ref]$parsedStart))
    if ($node -isnot [string] -or -not [string]::Equals($node, 'write-root', [StringComparison]::Ordinal) -or
        $type -isnot [string] -or $type -cnotmatch '(?:^|\.)Fault\z' -or
        $status -isnot [string] -or -not [string]::Equals($status, 'Faulted', [StringComparison]::Ordinal) -or -not $hasStart) {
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
try {
    Assert-WorkflowFlowResult -Instance $inst -DeferredActivities $deferred @outputEvidence
} catch {
    if ($faultedControl -and $_.Exception.Message -ceq "Expected workflow status 'Completed'; got 'Faulted'.") {
        # The platform harness distinguishes this verified rejection from an unrelated script failure.
        Write-Host $_.Exception.Message
        exit $WorkflowSmokeFaultControlExitCode
    }
    throw
}

if ($outputEvidence.Count -gt 0) {
    Write-Host "[server stdout] observed exact WriteLine message: $Message"
} else {
    Write-Host "Workflow and activity completed. Verify the exact line in the server console:"
    Write-Host "  $Message"
}
