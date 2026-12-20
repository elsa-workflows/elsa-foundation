<#
    Strict result assertion for the documented one-activity WriteLine workflow smoke.
    Kept separate so its pass/fail contract can be exercised without a server.
#>

$WorkflowSmokeFaultControlExitCode = 3

function Assert-WorkflowFlowResult {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowNull()] $Instance,
        [AllowNull()] $DeferredActivities,
        [AllowEmptyString()][string] $ServerOutput,
        [AllowEmptyString()][string] $ExpectedMessage
    )

    $workflow = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'instance'
    $status = Get-WorkflowSmokeRequiredProperty -Object $workflow -Name 'status'
    if ($status -isnot [string]) { throw 'Expected a string workflow status.' }
    if (-not [string]::Equals($status, 'Completed', [StringComparison]::Ordinal)) {
        throw "Expected workflow status 'Completed'; got '$status'."
    }

    $activities = Get-WorkflowSmokeActivityRows -Instance $Instance -DeferredActivities $DeferredActivities
    $hasDeferredEvidence = $null -ne $DeferredActivities
    $reportedIncidentCount = Get-WorkflowSmokeCount -Object $workflow -Name 'incidentCount' -AllowUnavailable:$hasDeferredEvidence
    if ($null -ne $reportedIncidentCount -and $reportedIncidentCount -ne 0) {
        throw "Expected reported incident count 0; got '$reportedIncidentCount'."
    }

    if ($activities.Count -ne 1) {
        throw "Expected exactly one returned activity; got $($activities.Count)."
    }

    $activity = $activities[0]
    $nodeId = Get-WorkflowSmokeRequiredProperty -Object $activity -Name 'executableNodeId'
    if ($nodeId -isnot [string] -or -not [string]::Equals($nodeId, 'write-root', [StringComparison]::Ordinal)) {
        throw "Expected activity node 'write-root'; got '$nodeId'."
    }
    $activityType = Get-WorkflowSmokeRequiredProperty -Object $activity -Name 'activityType'
    if ($activityType -isnot [string] -or $activityType -cnotmatch '(?:^|\.)WriteLine\z') {
        throw "Expected a WriteLine activity; got '$activityType'."
    }
    $activityStatus = Get-WorkflowSmokeRequiredProperty -Object $activity -Name 'status'
    if ($activityStatus -isnot [string] -or -not [string]::Equals($activityStatus, 'Completed', [StringComparison]::Ordinal)) {
        throw "Expected write-root activity status 'Completed'; got '$activityStatus'."
    }

    Assert-WorkflowSmokeActivityHasNoIncidents -Activity $activity -RequireCount:$hasDeferredEvidence

    $incidents = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'incidents'
    if ($incidents -isnot [array]) {
        throw 'Expected an incident collection; the returned incident collection is missing or invalid.'
    }
    if ($incidents.Count -ne 0) {
        throw "Expected zero returned incidents; got $($incidents.Count)."
    }

    if ($PSBoundParameters.ContainsKey('ExpectedMessage')) {
        $linePattern = '(?:\A|(?<=\n)|(?<=\r)(?!\n))' + [regex]::Escape($ExpectedMessage) + '(?=[\r\n])'
        if ($ServerOutput -cnotmatch $linePattern) {
            throw 'The exact WriteLine output was not found as a complete line in owned server stdout.'
        }
    }
    $incidentEvidence = if ($null -eq $reportedIncidentCount) { 'unavailable' } else { '0 (measured)' }
    Write-Host "[workflow verdict] incident count: $incidentEvidence"
    if ($hasDeferredEvidence) { Write-Host '[workflow verdict] activity incident count: 0 (measured)' }
}
