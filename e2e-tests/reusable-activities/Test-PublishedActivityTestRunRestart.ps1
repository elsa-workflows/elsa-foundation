<#
.SYNOPSIS
    Qualify a published graph activity Test Run across an ordinary durable Delay and restart (spec 221).
.DESCRIPTION
    Starts and restarts its own already-built Workbench with a disposable SQLite content root. The
    normal timer pump resumes the committed execution. This witness sends requests only to its own host.
#>
[CmdletBinding()]
param(
    [string] $BaseUrl,
    [string] $AssemblyPath
)

. "$PSScriptRoot/_ReusableCommon.ps1"
. "$PSScriptRoot/../_ServerLifecycle.ps1"

# Apply finite request timeouts to the shared readiness, authoring, and login helpers as well.
$PSDefaultParameterValues = @{ 'Invoke-RestMethod:TimeoutSec' = 15 }
if ((Get-Command Invoke-RestMethod).Parameters.ContainsKey('OperationTimeoutSeconds')) {
    $PSDefaultParameterValues['Invoke-RestMethod:OperationTimeoutSeconds'] = 15
    $PSDefaultParameterValues['Invoke-WebRequest:OperationTimeoutSeconds'] = 15
}

function Wait-ActivityTestRunReceipt {
    param($Context, [string] $Path, [string] $ExpectedResultStatus)

    $timeout = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $receipt = Invoke-RestMethod "$($Context.BaseUrl)$Path" -WebSession $Context.Session -TimeoutSec 10
        if ($receipt.resultStatus -eq $ExpectedResultStatus -and $receipt.workflowExecutionId -and $receipt.outerActivityExecutionId) {
            return $receipt
        }
        if ($receipt.resultStatus -in @('Available', 'Failed', 'Expired', 'Unavailable')) { break }
        Start-Sleep -Milliseconds 250
    } while ($timeout.Elapsed.TotalSeconds -lt 75)
    throw "Expected result status $ExpectedResultStatus with committed identities. Last receipt: $($receipt | ConvertTo-Json -Compress -Depth 10)"
}

$BaseUrl = Resolve-ElsaServerBaseUrl -BaseUrl $BaseUrl
$contentRoot = $null
$completed = $false
try {
    $contentRoot = New-ElsaContentRoot -Prefix 'elsa-published-activity-restart'
    Start-OwnedElsaServer -BaseUrl $BaseUrl -ContentRoot $contentRoot -AssemblyPath $AssemblyPath
    $context = Connect-Elsa -BaseUrl $BaseUrl
    $workflowPath = "$BaseUrl/design/workflows/definitions"
    $definitionsBefore = Invoke-RestMethod $workflowPath -WebSession $context.Session | ConvertTo-Json -Compress -Depth 20
    $delayType = 'Elsa.Activities.Scheduling.Activities.Delay'
    $delayVersion = Get-ActivityVersionId -Ctx $context -TypeKey $delayType
    $duration = [TimeSpan]::FromSeconds(45)
    $contract = @{
        contractSchemaVersion = '1'
        inputs = @(@{ referenceKey = 'message'; name = 'Message'; type = @{ alias = 'String'; collectionKind = 'Single' };
            isRequired = $true; isNullable = $false; storageDriverKey = 'elsa.json' })
        outputs = @(@{ referenceKey = 'echo'; name = 'Echo'; type = @{ alias = 'String'; collectionKind = 'Single' };
            isRequired = $true; isNullable = $false; storageDriverKey = 'elsa.json' })
        outcomes = @(@{ referenceKey = 'resumed'; name = 'Resumed'; isEmitted = $true })
    } | ConvertTo-Json -Depth 10 -Compress
    $graph = @{
        variables = @()
        rootActivity = (New-ActivityNode -NodeId 'wait' -VersionId $delayVersion -Inputs @(
            (New-LiteralInput -ReferenceKey 'Duration' -Value $duration.ToString('c'))
        ))
        outputMappings = @(@{ outputReferenceKey = 'echo'; source = @{ syntax = 'Input'; value = @{ referenceKey = 'message' } } })
        outcomeMappings = @(@{ sourceOutcomeReferenceKey = 'Done'; boundaryOutcomeReferenceKey = 'resumed' })
    } | ConvertTo-Json -Depth 10 -Compress
    $activity = Publish-ReusableActivity -Ctx $context -DisplayName 'Published graph restart witness' `
        -PayloadJson $graph -ContractJson $contract -SchemaVersion '2'

    $inputValue = 'benign restart fixture'
    $key = [guid]::NewGuid().ToString()
    $request = @{ idempotencyKey = $key; inputs = @{ message = @{ state = 'Present'; value = $inputValue } } } |
        ConvertTo-Json -Depth 5 -Compress
    $startPath = "$BaseUrl/publishing/activity-versions/$($activity.VersionId)/test-runs"
    $elapsedSinceDispatch = [System.Diagnostics.Stopwatch]::StartNew()
    $start = Invoke-RestMethod $startPath -Method Post -WebSession $context.Session -ContentType 'application/json' -Body $request
    if ($start.sourceVersionId -cne $activity.VersionId -or -not $start.testRunId) {
        throw "The start did not select published version $($activity.VersionId)."
    }

    $receiptPath = "/publishing/activity-test-runs/$($start.testRunId)"
    $waiting = Wait-ActivityTestRunReceipt -Context $context -Path $receiptPath -ExpectedResultStatus 'Pending'
    if (-not $waiting.expiration.runStillActive -or $waiting.PSObject.Properties['outputs'] -or $waiting.PSObject.Properties['outcome']) {
        throw "The committed wait should be active with no outputs or outcome."
    }
    $actor = $waiting.workflowExecutionId
    $root = $waiting.outerActivityExecutionId
    $instancesPath = "$BaseUrl/runtime/workflows/instances"
    $activitiesPath = "$instancesPath/$actor/activity-executions"
    $childrenPath = "${activitiesPath}?parentActivityExecutionId=$root"
    # The retained activity journal projects the Delay's start and completion. The
    # receipt reports Pending while the isolated actor has work outstanding.
    do {
        $waitingChildren = Invoke-RestMethod $childrenPath -WebSession $context.Session -TimeoutSec 10
        $delay = $waitingChildren.items | ForEach-Object { $_.execution } |
            Where-Object { $_.activityType -ceq $delayType -and $_.status -eq 'Running' -and -not $_.completedAt }
        if ($delay) { break }
        Start-Sleep -Milliseconds 250
    } while ($elapsedSinceDispatch.Elapsed.TotalSeconds -lt 25)
    if ($waitingChildren.totalCount -ne 1 -or -not $delay) {
        throw "Expected exactly one started, incomplete Delay beneath the committed root: $($waitingChildren | ConvertTo-Json -Compress -Depth 10)"
    }
    $delayId = $delay.activityExecutionId
    Write-Host "Observed Pending (operation $($waiting.status)) for published version $($activity.VersionId), receipt $($start.testRunId), execution $actor, root $root, incomplete Delay $delayId."

    Stop-OwnedElsaServer
    if ($elapsedSinceDispatch.Elapsed -ge $duration) {
        throw "The first host did not stop before the Delay could have elapsed at $duration."
    }
    Start-OwnedElsaServer -BaseUrl $BaseUrl -ContentRoot $contentRoot -AssemblyPath $AssemblyPath
    $context = Connect-Elsa -BaseUrl $BaseUrl
    $finished = Wait-ActivityTestRunReceipt -Context $context -Path $receiptPath -ExpectedResultStatus 'Available'
    $byKey = Invoke-RestMethod "$startPath/idempotency/$key" -WebSession $context.Session -TimeoutSec 10
    $replay = Invoke-RestMethod $startPath -Method Post -WebSession $context.Session -ContentType 'application/json' -Body $request
    foreach ($receipt in @($finished, $byKey, $replay)) {
        if ($receipt.sourceVersionId -cne $activity.VersionId -or $receipt.testRunId -cne $start.testRunId -or
            $receipt.workflowExecutionId -cne $actor -or $receipt.outerActivityExecutionId -cne $root -or
            $receipt.status -ne 'Completed' -or $receipt.resultStatus -ne 'Available' -or
            $receipt.outcome -cne 'Resumed' -or $receipt.outputs.echo -cne $inputValue -or
            @($receipt.outputs.PSObject.Properties).Count -ne 1) {
            throw "Expected the original completed version, receipt, execution, root and declared result: $($receipt | ConvertTo-Json -Compress -Depth 10)"
        }
    }

    $rootInspection = Invoke-RestMethod "$activitiesPath/$root" -WebSession $context.Session -TimeoutSec 10
    $children = Invoke-RestMethod $childrenPath -WebSession $context.Session -TimeoutSec 10
    $completedDelay = $children.items[0].execution
    if ($rootInspection.activityExecutionId -cne $root -or $rootInspection.status -ne 'Completed' -or
        $children.totalCount -ne 1 -or $completedDelay.activityExecutionId -cne $delayId -or
        $completedDelay.status -ne 'Completed' -or $completedDelay.startedAt -ne $delay.startedAt) {
        throw 'Expected the original completed root and a single completed occurrence of the original Delay.'
    }
    if (-not $completedDelay.completedAt -or
        ([DateTimeOffset]$completedDelay.completedAt - [DateTimeOffset]$delay.startedAt) -lt $duration) {
        throw "The recorded Delay completed before its $duration duration elapsed."
    }
    $history = Invoke-RestMethod "$instancesPath/$actor/history?limit=100" -WebSession $context.Session -TimeoutSec 10
    foreach ($activityExecutionId in @($root, $delayId)) {
        $lifecycle = @($history.items | Where-Object { $_.activityExecutionId -ceq $activityExecutionId } |
            ForEach-Object { $_.name })
        if ($lifecycle.Count -ne 2 -or $lifecycle[0] -ne 'ActivityStarted' -or $lifecycle[1] -ne 'ActivityCompleted') {
            throw "Expected one start and one completion in committed history for ${activityExecutionId}: $($lifecycle -join ', ')."
        }
    }
    $definitionsAfter = Invoke-RestMethod $workflowPath -WebSession $context.Session | ConvertTo-Json -Compress -Depth 20
    if ($definitionsAfter -cne $definitionsBefore) { throw 'The authored workflow definition collection changed.' }
    Write-Host 'The normal timer resumed the same execution once after restart. The committed result and inspection match on lookup and replay, and the workflow definition collection is unchanged.'
    $completed = $true
}
finally {
    Remove-OwnedElsaServer -ContentRoot $contentRoot -KeepContentRoot:(-not $completed)
}
