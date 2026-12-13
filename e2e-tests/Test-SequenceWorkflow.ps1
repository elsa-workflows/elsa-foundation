<#
.SYNOPSIS
    Multi-activity workflow: a Sequence root running several WriteLine children in order.
.DESCRIPTION
    Demonstrates a composite (container) activity. The root is a Sequence whose children live in
    its Structure payload (kind 'elsa.sequence.structure'). Submits -> publishes -> executes -> observes,
    proving the children complete. Pass ServerOutputPath to assert the WriteLine output order in
    owned server stdout. ExpectedOutputPrefix is for the temporary source-edit exercise.
    Requires the server running from source.
.EXAMPLE
    pwsh ./e2e-tests/Test-SequenceWorkflow.ps1
    pwsh ./e2e-tests/Test-SequenceWorkflow.ps1 -Lines "one","two","three","four"
#>
[CmdletBinding()]
param(
    [string]   $BaseUrl  = "http://localhost:5095",
    [string]   $Username = "admin",
    [string]   $Password = "Password123!",
    [string[]] $Lines    = @("Sequence line 1", "Sequence line 2", "Sequence line 3"),
    [string]   $ServerOutputPath,
    [string]   $ExpectedOutputPrefix = ''
)
. "$PSScriptRoot/_ElsaCommon.ps1"
. "$PSScriptRoot/_WorkflowSmokeActivityEvidence.ps1"
. "$PSScriptRoot/_SequenceWorkflowVerdict.ps1"

Write-Host "== Sequence of WriteLines ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password

$writeLine = Invoke-Step "resolve WriteLine" { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.WriteLine' }
$sequence  = Invoke-Step "resolve Sequence"  { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.Sequence' }

# One WriteLine child per line.
$children = @()
for ($n = 0; $n -lt $Lines.Count; $n++) {
    $children += New-ActivityNode -NodeId "line-$n" -VersionId $writeLine -Inputs @(
        (New-LiteralInput -ReferenceKey "text" -Value $Lines[$n])
    )
}
$root = New-ActivityNode -NodeId "sequence-root" -VersionId $sequence -Structure (New-SequenceStructure -Activities $children)

$def = Invoke-Step "submit"  { Submit-Workflow -Ctx $ctx -Name "Sequence-$(Get-Date -Format HHmmss)-$(Get-Random -Max 9999)" -Description "sequence of $($Lines.Count) WriteLines" -RootActivity $root }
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
$expected = $Lines.Count + 1   # children + the Sequence root itself
$deferred = Get-DeferredWorkflowSmokeActivities -Ctx $ctx -Instance $inst -ExecutionId $run.workflowExecutionId -Publication $pub -ExpectedCount $expected
$outputEvidence = @{}
if ($PSBoundParameters.ContainsKey('ServerOutputPath')) {
    $stdout = [string](Get-Content -LiteralPath $ServerOutputPath -Raw)
    if (-not $stdout.StartsWith($outputStart, [StringComparison]::Ordinal)) {
        throw 'Owned server stdout changed before the captured Sequence output.'
    }
    $newOutput = $stdout.Substring($outputStart.Length)
    if ($outputStart.Length -gt 0) {
        $lastCharacter = $outputStart[$outputStart.Length - 1]
        if ($lastCharacter -ne [char]13 -and $lastCharacter -ne [char]10) {
            # Output that began before dispatch cannot witness a WriteLine in this run.
            $firstTerminator = [regex]::Match($newOutput, '\r\n|\n|\r')
            $newOutput = if ($firstTerminator.Success) {
                $newOutput.Substring($firstTerminator.Index + $firstTerminator.Length)
            } else { '' }
        } elseif ($lastCharacter -eq [char]13 -and $newOutput.StartsWith("`n", [StringComparison]::Ordinal)) {
            $newOutput = $newOutput.Substring(1)
        }
    }
    $outputEvidence = @{
        ServerOutput = $newOutput
        ExpectedOutputLines = @($Lines | ForEach-Object { "$ExpectedOutputPrefix$_" })
    }
}
Assert-SequenceWorkflowResult -Instance $inst -ExpectedLineCount $Lines.Count -DeferredActivities $deferred @outputEvidence

$activities = $inst.activities
if ($null -ne $deferred) { $activities = $deferred }
$recordEvidence = @()
foreach ($activity in @($activities)) {
    $nodeId = Get-SequenceWorkflowRequiredProperty -Object $activity -Name 'executableNodeId'
    $activityType = Get-SequenceWorkflowRequiredProperty -Object $activity -Name 'activityType'
    $activityStatus = Get-SequenceWorkflowRequiredProperty -Object $activity -Name 'status'
    $shortType = ($activityType -split '\.')[-1]
    $recordEvidence += "${nodeId}=${shortType}:${activityStatus}"
}
$reportedActivityCount = if ($null -eq $inst.instance.activityCount) { 'unavailable' } else { $inst.instance.activityCount }
$reportedIncidentCount = if ($null -eq $inst.instance.incidentCount) { 'unavailable' } else { $inst.instance.incidentCount }
$returnedIncidentCount = @($inst.incidents).Count
Write-Host ("[sequence verdict] instance={0} reportedActivities={1} returnedActivities={2} reportedIncidents={3} returnedIncidents={4} records={5}" -f $inst.instance.status, $reportedActivityCount, @($activities).Count, $reportedIncidentCount, $returnedIncidentCount, ($recordEvidence -join ','))
if ($outputEvidence.Count -gt 0) {
    Write-Host "SUCCESS - sequence completed with $expected activity records and exact ordered server output." -ForegroundColor Green
} else {
    Write-Host "SUCCESS - sequence completed with $expected activity records. Verify these lines in order in the server console:"
    $Lines | ForEach-Object { Write-Host "  $_" }
}
