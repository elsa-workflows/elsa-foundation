<#
    Strict result assertion for the documented Sequence workflow smoke.
    The expected child count is supplied by the caller so the default three-line
    sample and other multi-line callers keep their existing behavior.
#>

function Assert-SequenceWorkflowResult {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][AllowNull()] $Instance,
        [Parameter(Mandatory)][int] $ExpectedLineCount,
        [AllowNull()] $DeferredActivities,
        [AllowEmptyCollection()][AllowEmptyString()][string[]] $ExpectedOutputLines,
        [AllowEmptyString()][string] $ServerOutput
    )
    if ($ExpectedLineCount -lt 0) { throw 'Expected Sequence child count cannot be negative.' }

    $workflow = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'instance'
    $status = Get-WorkflowSmokeRequiredProperty -Object $workflow -Name 'status'
    if ($status -isnot [string] -or -not [string]::Equals($status, 'Completed', [StringComparison]::Ordinal)) {
        throw "Expected Sequence workflow status 'Completed'; got '$status'."
    }

    $expectedActivityCount = $ExpectedLineCount + 1
    $activities = Get-WorkflowSmokeActivityRows -Instance $Instance -DeferredActivities $DeferredActivities
    $hasDeferredEvidence = $null -ne $DeferredActivities

    $reportedActivityCount = Get-WorkflowSmokeCount -Object $workflow -Name 'activityCount' -AllowUnavailable:$hasDeferredEvidence
    if ($null -ne $reportedActivityCount -and $reportedActivityCount -ne $expectedActivityCount) {
        throw "Expected reported activity count $expectedActivityCount; got '$reportedActivityCount'."
    }

    $reportedIncidentCount = Get-WorkflowSmokeCount -Object $workflow -Name 'incidentCount' -AllowUnavailable:$hasDeferredEvidence
    if ($null -ne $reportedIncidentCount -and $reportedIncidentCount -ne 0) {
        throw "Expected reported incident count 0; got '$reportedIncidentCount'."
    }

    if ($activities.Count -ne $expectedActivityCount) {
        throw "Expected exactly $expectedActivityCount returned activities; got $($activities.Count)."
    }

    $activityRows = @()
    foreach ($activity in $activities) {
        $nodeId = Get-WorkflowSmokeRequiredProperty -Object $activity -Name 'executableNodeId'
        if ($nodeId -isnot [string] -or [string]::IsNullOrWhiteSpace($nodeId)) {
            throw "Expected a non-empty activity node identity; got '$nodeId'."
        }
        Assert-WorkflowSmokeActivityHasNoIncidents -Activity $activity -RequireCount:$hasDeferredEvidence
        $duplicate = @($activityRows | Where-Object { [string]::Equals($_.NodeId, $nodeId, [StringComparison]::Ordinal) })
        if ($duplicate.Count -gt 0) { throw "Duplicate returned activity node '$nodeId'." }
        $activityRows += [pscustomobject]@{ NodeId = $nodeId; Activity = $activity }
    }

    $rootRows = @($activityRows | Where-Object { [string]::Equals($_.NodeId, 'sequence-root', [StringComparison]::Ordinal) })
    if ($rootRows.Count -ne 1) { throw "Expected exactly one Sequence root node 'sequence-root'." }
    $root = $rootRows[0].Activity
    $rootType = Get-WorkflowSmokeRequiredProperty -Object $root -Name 'activityType'
    if ($rootType -isnot [string] -or $rootType -cnotmatch '(?:^|\.)Sequence\z') {
        throw "Expected sequence-root activity type Sequence; got '$rootType'."
    }
    $rootStatus = Get-WorkflowSmokeRequiredProperty -Object $root -Name 'status'
    if ($rootStatus -isnot [string] -or -not [string]::Equals($rootStatus, 'Completed', [StringComparison]::Ordinal)) {
        throw "Expected sequence-root activity status 'Completed'; got '$rootStatus'."
    }

    for ($line = 0; $line -lt $ExpectedLineCount; $line++) {
        $nodeId = "line-$line"
        $childRows = @($activityRows | Where-Object { [string]::Equals($_.NodeId, $nodeId, [StringComparison]::Ordinal) })
        if ($childRows.Count -ne 1) { throw "Expected exactly one WriteLine child node '$nodeId'." }
        $child = $childRows[0].Activity
        $childType = Get-WorkflowSmokeRequiredProperty -Object $child -Name 'activityType'
        if ($childType -isnot [string] -or $childType -cnotmatch '(?:^|\.)WriteLine\z') {
            throw "Expected $nodeId activity type WriteLine; got '$childType'."
        }
        $childStatus = Get-WorkflowSmokeRequiredProperty -Object $child -Name 'status'
        if ($childStatus -isnot [string] -or -not [string]::Equals($childStatus, 'Completed', [StringComparison]::Ordinal)) {
            throw "Expected $nodeId activity status 'Completed'; got '$childStatus'."
        }
    }

    $incidentsValue = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'incidents'
    if ($incidentsValue -isnot [array]) {
        throw 'Expected a returned incident collection; the collection is missing or invalid.'
    }
    $incidents = @($incidentsValue)
    if ($incidents.Count -ne 0) {
        throw "Expected zero returned incidents; got $($incidents.Count)."
    }

    if ($PSBoundParameters.ContainsKey('ExpectedOutputLines')) {
        if ($ExpectedOutputLines.Count -ne $ExpectedLineCount) {
            throw "Expected exactly $ExpectedLineCount authored output lines."
        }
        $expectedText = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($line in $ExpectedOutputLines) { [void]$expectedText.Add($line) }
        $stdoutLines = [regex]::Split($ServerOutput, '\r\n|\n|\r')
        $next = 0
        # The final split entry has no terminator. It is an incomplete line or the fragment after the last terminator.
        for ($index = 0; $index -lt $stdoutLines.Count - 1; $index++) {
            $line = $stdoutLines[$index]
            if (-not $expectedText.Contains($line)) { continue }
            if ($next -ge $ExpectedOutputLines.Count -or
                -not [string]::Equals($line, $ExpectedOutputLines[$next], [StringComparison]::Ordinal)) {
                throw 'Sequence stdout contained a duplicate or out-of-order expected WriteLine line.'
            }
            $next++
        }
        if ($next -ne $ExpectedOutputLines.Count) {
            throw "Expected $($ExpectedOutputLines.Count) complete ordered WriteLine lines in owned stdout; found $next."
        }
    }
}
