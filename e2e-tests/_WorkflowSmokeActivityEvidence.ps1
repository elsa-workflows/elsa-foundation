function Get-WorkflowSmokeOutputAfterSnapshot {
    param([string] $Path, [AllowEmptyString()][string] $Snapshot)

    $stdout = Get-Content -LiteralPath $Path -Raw
    if ($null -eq $stdout) { $stdout = '' }
    if (-not $stdout.StartsWith($Snapshot, [StringComparison]::Ordinal)) {
        throw 'Owned server stdout changed before the captured workflow output.'
    }
    $newOutput = $stdout.Substring($Snapshot.Length)
    if ($Snapshot.Length -gt 0) {
        $lastCharacter = $Snapshot[$Snapshot.Length - 1]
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
    return $newOutput
}

function Test-WorkflowSmokeObject {
    param($Object)

    return $Object -is [System.Collections.IDictionary] -or $Object -is [pscustomobject]
}

function Test-WorkflowSmokeProperty {
    param($Object, [string] $Name)

    if ($Object -is [System.Collections.IDictionary]) { return $Object.Contains($Name) }
    return ($Object -is [pscustomobject]) -and $null -ne $Object.PSObject.Properties[$Name]
}

function Get-WorkflowSmokeRequiredProperty {
    param([AllowNull()] $Object, [string] $Name)

    if (-not (Test-WorkflowSmokeProperty -Object $Object -Name $Name)) {
        throw "Workflow result is missing property '$Name'."
    }
    if ($Object -is [System.Collections.IDictionary]) { return ,$Object[$Name] }
    return ,$Object.PSObject.Properties[$Name].Value
}

function Get-WorkflowSmokeCount {
    param($Object, [string] $Name, [switch] $AllowUnavailable)

    $value = Get-WorkflowSmokeRequiredProperty -Object $Object -Name $Name
    if ($null -eq $value) {
        if ($AllowUnavailable) { return }
        throw "Expected a numeric '$Name'; got null."
    }
    $type = [Type]::GetTypeCode($value.GetType())
    if ($type -notin @(
            [TypeCode]::SByte, [TypeCode]::Byte, [TypeCode]::Int16, [TypeCode]::UInt16,
            [TypeCode]::Int32, [TypeCode]::UInt32, [TypeCode]::Int64, [TypeCode]::UInt64,
            [TypeCode]::Single, [TypeCode]::Double, [TypeCode]::Decimal)) {
        throw "Expected a numeric '$Name'; got '$value'."
    }
    return $value
}

function Get-WorkflowSmokeInlineActivities {
    param($Instance)

    $activities = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'activities'
    if ($activities -isnot [array]) {
        throw 'Expected a returned activity collection; the collection is missing or invalid.'
    }
    if ((Test-WorkflowSmokeProperty -Object $Instance -Name 'activitiesDeferred') -and
        $Instance.activitiesDeferred -isnot [bool]) {
        throw 'Expected a boolean activitiesDeferred marker.'
    }
    if ($Instance.activitiesDeferred -eq $true -and $activities.Count -ne 0) {
        throw 'The deferred instance returned unexpected inline activity rows.'
    }
    if ($null -ne $Instance.activityNextContinuationToken) {
        throw 'The instance returned partial inline activity evidence.'
    }
    foreach ($row in $activities) {
        if (-not (Test-WorkflowSmokeObject -Object $row)) {
            throw 'The inline activity evidence requires one object per row.'
        }
    }
    return ,$activities
}

function Get-WorkflowSmokeActivityRows {
    param($Instance, [AllowNull()] $DeferredActivities)

    $inline = Get-WorkflowSmokeInlineActivities -Instance $Instance
    if ($Instance.activitiesDeferred -eq $true) {
        if ($DeferredActivities -isnot [array]) {
            throw 'A deferred instance requires complete separate activity evidence.'
        }
        return ,$DeferredActivities
    }
    if ($null -ne $DeferredActivities) {
        throw 'Separate activity evidence requires a deferred instance response.'
    }
    return ,$inline
}

function Assert-WorkflowSmokeActivityHasNoIncidents {
    param($Activity, [switch] $RequireCount)

    if (-not $RequireCount -and -not (Test-WorkflowSmokeProperty -Object $Activity -Name 'incidentCount')) {
        return
    }
    $count = Get-WorkflowSmokeCount -Object $Activity -Name 'incidentCount'
    if ($count -ne 0) {
        throw "Expected activity incident count 0; got '$count'."
    }
}

function Get-DeferredWorkflowSmokeActivities {
    param(
        [Parameter(Mandatory)] $Ctx,
        [Parameter(Mandatory)] $Instance,
        [Parameter(Mandatory)][string] $ExecutionId,
        [Parameter(Mandatory)] $Publication,
        [Parameter(Mandatory)][int] $ExpectedCount
    )

    $run = Get-WorkflowSmokeRequiredProperty -Object $Instance -Name 'instance'
    if ($run.workflowExecutionId -isnot [string] -or -not [string]::Equals($run.workflowExecutionId, $ExecutionId, [StringComparison]::Ordinal) -or
        $Publication.artifactId -isnot [string] -or [string]::IsNullOrWhiteSpace($Publication.artifactId) -or
        $run.artifactId -isnot [string] -or -not [string]::Equals($run.artifactId, $Publication.artifactId, [StringComparison]::Ordinal) -or
        $Publication.sourceReferenceId -isnot [string] -or [string]::IsNullOrWhiteSpace($Publication.sourceReferenceId) -or
        $run.sourceReferenceId -isnot [string] -or -not [string]::Equals($run.sourceReferenceId, $Publication.sourceReferenceId, [StringComparison]::Ordinal)) {
        throw 'The instance response belongs to a different workflow execution or publication.'
    }

    $inline = Get-WorkflowSmokeInlineActivities -Instance $Instance
    if ($Instance.activitiesDeferred -ne $true) {
        foreach ($row in $inline) {
            if ((Test-WorkflowSmokeProperty -Object $row -Name 'workflowExecutionId') -and
                ($row.workflowExecutionId -isnot [string] -or -not [string]::Equals($row.workflowExecutionId, $ExecutionId, [StringComparison]::Ordinal))) {
                throw 'Inline activity results contain a foreign workflow execution.'
            }
        }
        return
    }

    $id = [Uri]::EscapeDataString($ExecutionId)
    $path = "$($Ctx.BaseUrl)/runtime/workflows/instances/$id/activity-executions?limit=50"
    $activities = [object[]]::new($ExpectedCount)
    $ids = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $cursors = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $cursor = $null
    do {
        $uri = if ($null -eq $cursor) { $path } else { "$path&cursor=$([Uri]::EscapeDataString($cursor))" }
        $page = Invoke-RestMethod $uri -WebSession $Ctx.Session
        $validCount = ($page.totalCount -is [int] -or $page.totalCount -is [long]) -and $page.totalCount -eq $ExpectedCount
        if (-not $validCount -or $page.items -isnot [array] -or $page.items.Count -eq 0) {
            throw "Expected a deferred activity page for $ExpectedCount executions; got total '$($page.totalCount)'."
        }
        $countBeforePage = $ids.Count
        $pagePositions = [System.Collections.Generic.HashSet[int]]::new()
        foreach ($entry in $page.items) {
            $row = $entry.execution
            $position = $entry.position
            if (-not (Test-WorkflowSmokeObject -Object $entry) -or -not (Test-WorkflowSmokeObject -Object $row) -or
                ($position -isnot [int] -and $position -isnot [long]) -or $position -lt 1 -or $position -gt $ExpectedCount -or
                $row.workflowExecutionId -isnot [string] -or -not [string]::Equals($row.workflowExecutionId, $ExecutionId, [StringComparison]::Ordinal) -or
                $row.activityExecutionId -isnot [string] -or
                [string]::IsNullOrWhiteSpace($row.activityExecutionId)) {
                throw 'Deferred activity results contain a missing, duplicated or foreign execution.'
            }
            if (-not $pagePositions.Add([int]$position)) {
                throw 'A deferred activity page repeats a position.'
            }
            $index = $position - 1
            if ($null -ne $activities[$index]) {
                $previous = $activities[$index]
                if (-not [string]::Equals($previous.activityExecutionId, $row.activityExecutionId, [StringComparison]::Ordinal) -or
                    -not [object]::Equals($previous.executableNodeId, $row.executableNodeId) -or
                    -not [object]::Equals($previous.activityType, $row.activityType) -or
                    -not [object]::Equals($previous.status, $row.status) -or
                    -not [object]::Equals($previous.incidentCount, $row.incidentCount)) {
                    throw 'Deferred activity pages disagree on the execution at one position.'
                }
                continue
            }
            if (-not $ids.Add($row.activityExecutionId)) {
                throw 'Deferred activity pages repeat one execution at different positions.'
            }
            $activities[$index] = $row
        }
        # The browse API opens at the tail. Its clamped first page can overlap the next page in execution order.
        $cursor = $page.previousCursor
        if ($null -ne $cursor -and ($cursor -isnot [string] -or [string]::IsNullOrWhiteSpace($cursor) -or
                -not $cursors.Add($cursor) -or $ids.Count -eq $countBeforePage -or $ids.Count -ge $ExpectedCount)) {
            throw 'The deferred activity page returned an invalid continuation.'
        }
    } while ($null -ne $cursor)

    if ($ids.Count -ne $ExpectedCount) {
        throw "Expected exactly $ExpectedCount deferred activity executions; got $($ids.Count)."
    }
    return ,$activities
}
