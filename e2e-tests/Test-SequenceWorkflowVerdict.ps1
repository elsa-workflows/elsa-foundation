[CmdletBinding()]
param([switch] $SkipMutationProof)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/_SequenceWorkflowVerdict.ps1"
. "$PSScriptRoot/_WorkflowSmokeActivityEvidence.ps1"

function New-ValidSequenceResult {
    param([int] $LineCount = 1)
    $activities = @(@{
        executableNodeId = 'sequence-root'
        workflowExecutionId = 'fixture-execution'
        activityType = 'Elsa.Sequence'
        status = 'Completed'
    })
    for ($line = 0; $line -lt $LineCount; $line++) {
        $activities += @{
            executableNodeId = "line-$line"
            workflowExecutionId = 'fixture-execution'
            activityType = 'Elsa.WriteLine'
            status = 'Completed'
        }
    }
    @{
        instance = @{
            status = 'Completed'
            activityCount = $LineCount + 1
            incidentCount = 0
            workflowExecutionId = 'fixture-execution'
            artifactId = 'fixture-artifact'
            sourceReferenceId = 'fixture-source'
        }
        activities = $activities
        incidents = @()
    }
}

function Assert-SequenceRejected {
    param([Parameter(Mandatory)][string] $Name, [Parameter(Mandatory)][scriptblock] $Mutate)
    $result = New-ValidSequenceResult
    & $Mutate $result
    try {
        Assert-SequenceWorkflowResult -Instance $result -ExpectedLineCount 1
    } catch {
        Write-Host "  REJECT $Name"
        return
    }
    throw "The Sequence verdict accepted invalid result: $Name"
}

function Invoke-TestPowerShell {
    param([Parameter(Mandatory)][string] $ScriptPath, [Parameter(Mandatory)][string] $LogPath, [string[]] $ScriptArguments = @())
    $childPowerShell = if ($env:OS -eq 'Windows_NT') { 'powershell.exe' } else { 'pwsh' }
    $child = Get-Command $childPowerShell -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $child) { throw "Required test shell '$childPowerShell' is unavailable." }
    $arguments = @('-NoProfile')
    if ($env:OS -eq 'Windows_NT') { $arguments += @('-ExecutionPolicy', 'Bypass') }
    $arguments += @('-File', $ScriptPath) + $ScriptArguments
    $savedErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & $child.Source @arguments *> $LogPath
        return [int]$LASTEXITCODE
    } finally {
        $ErrorActionPreference = $savedErrorActionPreference
    }
}

Write-Host '== Sequence workflow result verdict =='
Assert-SequenceWorkflowResult -Instance (New-ValidSequenceResult -LineCount 1) -ExpectedLineCount 1
Write-Host '  ACCEPT one completed Sequence root and one completed WriteLine child'
Assert-SequenceWorkflowResult -Instance (New-ValidSequenceResult -LineCount 3) -ExpectedLineCount 3
Write-Host '  ACCEPT default three-line Sequence result'

$jsonResult = (New-ValidSequenceResult -LineCount 1 | ConvertTo-Json -Depth 8) | ConvertFrom-Json
Assert-SequenceWorkflowResult -Instance $jsonResult -ExpectedLineCount 1
Write-Host '  ACCEPT JSON-deserialized REST-shaped result'

function Assert-DeferredSequenceEvidence {
    $result = New-ValidSequenceResult
    $rows = $result.activities
    $result.activities = @()
    $result.instance.activityCount = $null
    $result.instance.incidentCount = $null
    $result.instance.workflowExecutionId = 'fixture/run'
    $result.instance.artifactId = 'fixture-artifact'
    $result.instance.sourceReferenceId = 'fixture-source'
    $result.activitiesDeferred = $true
    $rows[0].workflowExecutionId = 'fixture/run'
    $rows[0].activityExecutionId = 'root'
    $rows[0].incidentCount = 0
    $rows[1].workflowExecutionId = 'fixture/run'
    $rows[1].activityExecutionId = 'child'
    $rows[1].incidentCount = 0

    function Invoke-RestMethod {
        param($Uri, $WebSession)
        $first = 'http://fixture/runtime/workflows/instances/fixture%2Frun/activity-executions?limit=50'
        if ($Uri -ceq $first) {
            return @{ totalCount = 2; items = @(@{ execution = $rows[1]; position = 2 }); previousCursor = 'previous+page' }
        }
        if ($Uri -ceq "$first&cursor=previous%2Bpage") {
            if ($evidenceCase -eq 'partial') { return @{ totalCount = 2; items = @(@{ execution = $rows[1]; position = 2 }) } }
            $overlap = $rows[1].Clone()
            if ($evidenceCase -eq 'disagreement') { $overlap.status = 'Faulted' }
            if ($evidenceCase -eq 'incident-disagreement') { $overlap.incidentCount = 1 }
            $items = @(@{ execution = $rows[0]; position = 1 }, @{ execution = $overlap; position = 2 })
            if ($evidenceCase -eq 'duplicate') { $items += @{ execution = $overlap; position = 2 } }
            return @{ totalCount = 2; items = $items }
        }
        throw "Unexpected evidence request '$Uri'."
    }

    $ctx = @{ BaseUrl = 'http://fixture' }
    $publication = @{ artifactId = 'fixture-artifact'; sourceReferenceId = 'fixture-source' }
    $evidenceCase = 'complete'
    $activities = Get-DeferredWorkflowSmokeActivities -Ctx $ctx -Instance $result -ExecutionId 'fixture/run' -Publication $publication -ExpectedCount 2
    Assert-SequenceWorkflowResult -Instance $result -ExpectedLineCount 1 -DeferredActivities $activities
    if ($null -ne $result.instance.activityCount -or $null -ne $result.instance.incidentCount -or $result.activities.Count -ne 0) {
        throw 'Reading deferred evidence altered the instance response.'
    }

    $result.instance.activityCount = 2
    $result.instance.incidentCount = 0
    Assert-SequenceWorkflowResult -Instance $result -ExpectedLineCount 1 -DeferredActivities $activities
    $result.instance.activityCount = 0
    $aggregateRejected = $false
    try {
        Assert-SequenceWorkflowResult -Instance $result -ExpectedLineCount 1 -DeferredActivities $activities
    } catch {
        if ($_.Exception.Message -notlike '*Expected reported activity count 2*') { throw }
        $aggregateRejected = $true
    }
    if (-not $aggregateRejected) { throw 'Deferred rows accepted a disagreeing measured activity count.' }

    $result.instance.activityCount = 2
    $activities[1].incidentCount = 1
    $activityIncidentsRejected = $false
    try {
        Assert-SequenceWorkflowResult -Instance $result -ExpectedLineCount 1 -DeferredActivities $activities
    } catch {
        if ($_.Exception.Message -notlike '*Expected activity incident count 0*') { throw }
        $activityIncidentsRejected = $true
    } finally {
        $activities[1].incidentCount = 0
    }
    if (-not $activityIncidentsRejected) { throw 'Deferred rows accepted incidents on a completed WriteLine.' }
    Write-Host '  REJECT measured incidents on a completed deferred activity'

    foreach ($case in @('partial', 'disagreement', 'incident-disagreement', 'duplicate', 'foreign')) {
        $evidenceCase = $case
        if ($case -eq 'foreign') { $rows[0].workflowExecutionId = 'foreign-run' }
        $expectedFailure = switch ($case) {
            'partial' { 'Expected exactly 2 deferred activity executions' }
            'disagreement' { 'Deferred activity pages disagree' }
            'incident-disagreement' { 'Deferred activity pages disagree' }
            'duplicate' { 'A deferred activity page repeats a position' }
            'foreign' { 'foreign execution' }
        }
        try {
            Get-DeferredWorkflowSmokeActivities -Ctx $ctx -Instance $result -ExecutionId 'fixture/run' -Publication $publication -ExpectedCount 2 | Out-Null
        } catch {
            if ($_.Exception.Message -notlike "*$expectedFailure*") { throw }
            Write-Host "  REJECT $case deferred activity evidence"
            continue
        }
        throw "Deferred activity evidence accepted $case."
    }
}

Assert-DeferredSequenceEvidence
Write-Host '  ACCEPT complete deferred pages with unavailable or consistent measured counts; REJECT an inconsistent aggregate'

$resultWithOutput = New-ValidSequenceResult -LineCount 3
$expected = @('first', 'second', 'first')
Assert-SequenceWorkflowResult -Instance $resultWithOutput -ExpectedLineCount 3 -ExpectedOutputLines $expected -ServerOutput "first`r`nlog: other`r`nsecond`r`nfirst`r`n"
Write-Host '  ACCEPT complete ordered stdout including intentional duplicate text'

$outputCases = @(
    @{ Name = 'missing ordered output'; Stdout = "first`nsecond`n" },
    @{ Name = 'unordered output'; Stdout = "second`nfirst`nfirst`n" },
    @{ Name = 'unexpected duplicate output'; Stdout = "first`nsecond`nfirst`nfirst`n" },
    @{ Name = 'unfinished output line'; Stdout = "first`nsecond`nfirst" },
    @{ Name = 'embedded text instead of the exact output'; Stdout = "first`nlog: second`nfirst`n" }
)
foreach ($case in $outputCases) {
    $rejected = $false
    try {
        Assert-SequenceWorkflowResult -Instance $resultWithOutput -ExpectedLineCount 3 -ExpectedOutputLines $expected -ServerOutput $case.Stdout
    } catch {
        if ($_.Exception.Message -notlike '*WriteLine line*') { throw }
        $rejected = $true
    }
    if (-not $rejected) { throw "The Sequence verdict accepted $($case.Name)." }
    Write-Host "  REJECT $($case.Name)"
}

$cases = @(
    @{ Name = 'non-completed instance status'; Mutate = { param($r) $r.instance.status = 'Finished' } },
    @{ Name = 'missing instance status'; Mutate = { param($r) [void]$r.instance.Remove('status') } },
    @{ Name = 'fractional reported activity count'; Mutate = { param($r) $r.instance.activityCount = 2.25 } },
    @{ Name = 'nonzero incident count smaller than decimal precision'; Mutate = { param($r) $r.instance.incidentCount = 1e-40 } },
    @{ Name = 'reported activity count mismatch'; Mutate = { param($r) $r.instance.activityCount = 1 } },
    @{ Name = 'null activity count without deferred evidence'; Mutate = { param($r) $r.instance.activityCount = $null } },
    @{ Name = 'explicitly deferred response without separate evidence'; Mutate = { param($r) $r.activitiesDeferred = $true } },
    @{ Name = 'missing reported activity count'; Mutate = { param($r) [void]$r.instance.Remove('activityCount') } },
    @{ Name = 'missing Sequence root'; Mutate = { param($r) $r.activities = @($r.activities | Where-Object { $_.executableNodeId -ne 'sequence-root' }) } },
    @{ Name = 'case-mismatched Sequence root identity'; Mutate = { param($r) $r.activities[0].executableNodeId = 'SEQUENCE-ROOT' } },
    @{ Name = 'wrong Sequence root type'; Mutate = { param($r) $r.activities[0].activityType = 'Elsa.WriteLine' } },
    @{ Name = 'non-completed Sequence root'; Mutate = { param($r) $r.activities[0].status = 'Faulted' } },
    @{ Name = 'missing WriteLine child'; Mutate = { param($r) $r.activities = @($r.activities | Where-Object { $_.executableNodeId -ne 'line-0' }); $r.instance.activityCount = 1 } },
    @{ Name = 'wrong WriteLine child identity'; Mutate = { param($r) $r.activities[1].executableNodeId = 'line-1' } },
    @{ Name = 'case-mismatched WriteLine child identity'; Mutate = { param($r) $r.activities[1].executableNodeId = 'LINE-0' } },
    @{ Name = 'wrong WriteLine child type'; Mutate = { param($r) $r.activities[1].activityType = 'Elsa.Sequence' } },
    @{ Name = 'non-completed WriteLine child'; Mutate = { param($r) $r.activities[1].status = 'Faulted' } },
    @{ Name = 'additional returned activity'; Mutate = { param($r) $r.activities += @{ executableNodeId = 'extra'; activityType = 'WriteLine'; status = 'Completed' }; $r.instance.activityCount = 3 } },
    @{ Name = 'duplicate activity node'; Mutate = { param($r) $r.activities += $r.activities[1]; $r.instance.activityCount = 3 } },
    @{ Name = 'reported incident count'; Mutate = { param($r) $r.instance.incidentCount = 1 } },
    @{ Name = 'non-numeric incident count'; Mutate = { param($r) $r.instance.incidentCount = '0' } },
    @{ Name = 'null incident count without deferred evidence'; Mutate = { param($r) $r.instance.incidentCount = $null } },
    @{ Name = 'malformed incident collection'; Mutate = { param($r) $r.incidents = @{} } },
    @{ Name = 'missing reported incident count'; Mutate = { param($r) [void]$r.instance.Remove('incidentCount') } },
    @{ Name = 'returned incident'; Mutate = { param($r) $r.incidents = @(@{ message = 'injected incident' }) } },
    @{ Name = 'missing incident collection'; Mutate = { param($r) [void]$r.Remove('incidents') } }
)
foreach ($case in $cases) { Assert-SequenceRejected -Name $case.Name -Mutate $case.Mutate }

$passed = 13 + $cases.Count + $outputCases.Count
if (-not $SkipMutationProof) {
    $mutationRoot = Join-Path ([IO.Path]::GetTempPath()) "elsa-sequence-verdict-$([guid]::NewGuid().ToString('N'))"
    New-Item -Path $mutationRoot -ItemType Directory -Force | Out-Null
    try {
        $smokePath = Join-Path $mutationRoot 'Test-SequenceWorkflow.ps1'
        $fixturePath = Join-Path $mutationRoot 'result.json'
        $smokeLog = Join-Path $mutationRoot 'smoke.log'
        $canonicalSmoke = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Test-SequenceWorkflow.ps1') -Raw
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '_SequenceWorkflowVerdict.ps1') -Destination (Join-Path $mutationRoot '_SequenceWorkflowVerdict.ps1')
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '_WorkflowSmokeActivityEvidence.ps1') -Destination $mutationRoot
        $canonicalSmoke | Set-Content -LiteralPath $smokePath
        @'
$ErrorActionPreference = 'Stop'
function Invoke-Step { param($Step, [scriptblock] $Action) & $Action }
function Connect-Elsa { param($BaseUrl, $Username, $Password) return @{} }
function Get-ActivityVersionId { param($Ctx, $TypeKey) return 'fixture-version' }
function New-ActivityNode { param($NodeId, $VersionId, $Inputs, $Outputs, $Structure) return @{ nodeId = $NodeId } }
function New-LiteralInput { param($ReferenceKey, $Value) return @{ referenceKey = $ReferenceKey; value = $Value } }
function New-SequenceStructure { param($Activities, $Variables) return @{ activities = $Activities } }
function Submit-Workflow { param($Ctx, $Name, $Description, $RootActivity) return @{ definition = @{ id = 'fixture-definition' }; version = @{ id = 'fixture-version' } } }
function Publish-WorkflowVersion { param($Ctx, $VersionId) return @{ artifactId = 'fixture-artifact'; sourceReferenceId = 'fixture-source' } }
function Invoke-Artifact {
    param($Ctx, $ArtifactId, $SourceReferenceId)
    $log = Join-Path $PSScriptRoot 'server.out.log'
    if (Test-Path -LiteralPath $log) {
        if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'finish-only')) {
            [IO.File]::AppendAllText($log, [Environment]::NewLine)
        } else {
            Add-Content -LiteralPath $log -Value 'fixture'
        }
    }
    return @{ workflowExecutionId = 'fixture-execution'; commandDispatchStatus = 'Dispatched' }
}
function Wait-WorkflowInstance { param($Ctx, $ExecutionId) return (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'result.json') -Raw | ConvertFrom-Json) }
function Show-WorkflowInstance { param($Instance) }
'@ | Set-Content -LiteralPath (Join-Path $mutationRoot '_ElsaCommon.ps1')

        (New-ValidSequenceResult -LineCount 1 | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $fixturePath
        $stdoutPath = Join-Path $mutationRoot 'server.out.log'
        Set-Content -LiteralPath $stdoutPath -Value 'output before execution'
        $validExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments @('-Lines', 'fixture', '-ServerOutputPath', $stdoutPath)
        if ($validExitCode -ne 0) { throw "Canonical Sequence smoke rejected a valid fixture: $(Get-Content -LiteralPath $smokeLog -Raw)" }

        Set-Content -LiteralPath $stdoutPath -Value 'fixture' -NoNewline
        New-Item -Path (Join-Path $mutationRoot 'finish-only') -ItemType File | Out-Null
        $staleOutputExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments @('-Lines', 'fixture', '-ServerOutputPath', $stdoutPath)
        $staleOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($staleOutputExitCode -eq 0 -or $staleOutput -notlike '*complete ordered WriteLine lines*') {
            throw "Canonical Sequence smoke accepted output started before the execution: $staleOutput"
        }
        Write-Host '  WIRING: rejects a pre-existing unterminated expected line completed during execution'
        $passed++

        $invalidResult = New-ValidSequenceResult -LineCount 1
        $invalidResult.instance.status = 'Faulted'
        ($invalidResult | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $fixturePath
        $invalidExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments @('-Lines', 'fixture')
        $invalidOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($invalidExitCode -eq 0 -or $invalidOutput -notlike "*Expected Sequence workflow status 'Completed'*") {
            throw "Canonical Sequence smoke did not reject invalid status through its child exit: $invalidOutput"
        }
        Write-Host '  WIRING: canonical Sequence smoke exits nonzero for an invalid result'
        $passed++

        $assertionCall = 'Assert-SequenceWorkflowResult -Instance $inst -ExpectedLineCount $Lines.Count'
        if (-not $canonicalSmoke.Contains($assertionCall)) { throw 'Canonical Sequence verdict call changed; update the wiring mutation deliberately.' }
        $mutant = $canonicalSmoke.Replace($assertionCall, '# verdict call removed by mutation proof')
        $mutant | Set-Content -LiteralPath $smokePath
        $bypassExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments @('-Lines', 'fixture')
        $bypassOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($bypassExitCode -ne 0 -or $bypassOutput -notlike '*SUCCESS - sequence completed*') {
            throw "Removing the Sequence verdict call did not reproduce the false-green smoke: $bypassOutput"
        }
        Write-Host '  MUTATION REJECTED: removing the canonical verdict falsely accepts the invalid fixture'
        $passed++
    } finally {
        Remove-Item -LiteralPath $mutationRoot -Recurse -Force
    }
}

Write-Host "== Sequence verdict: $passed/$passed passed =="
