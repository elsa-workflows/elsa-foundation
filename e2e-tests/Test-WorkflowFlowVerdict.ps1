<#
.SYNOPSIS
    Focused contract test for the single-WriteLine workflow smoke verdict; needs no server or build.
#>
[CmdletBinding()]
param(
    [string] $VerdictModulePath,
    [switch] $SkipMutationProof
)

$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 does not populate PSScriptRoot during parameter-default binding.
if (-not $PSBoundParameters.ContainsKey('VerdictModulePath')) {
    $VerdictModulePath = Join-Path $PSScriptRoot '_WorkflowFlowVerdict.ps1'
}
. "$PSScriptRoot/_WorkflowSmokeActivityEvidence.ps1"
. $VerdictModulePath

function Invoke-TestPowerShell {
    param([string] $ScriptPath, [string] $LogPath, [string[]] $ScriptArguments = @())
    $childPowerShell = if ($env:OS -eq 'Windows_NT') { 'powershell' } else { 'pwsh' }
    if (-not (Get-Command $childPowerShell -CommandType Application -ErrorAction SilentlyContinue)) {
        throw "Required child PowerShell executable '$childPowerShell' is unavailable."
    }
    $childArguments = @('-NoProfile')
    if ($env:OS -eq 'Windows_NT') { $childArguments += @('-ExecutionPolicy', 'Bypass') }
    $childArguments += @('-File', $ScriptPath) + $ScriptArguments
    $savedErrorActionPreference = $ErrorActionPreference
    try {
        # Windows PowerShell 5.1 promotes redirected native stderr under Stop.
        $ErrorActionPreference = 'Continue'
        & $childPowerShell @childArguments *> $LogPath
        return $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $savedErrorActionPreference
    }
}

function New-ValidWorkflowResult {
    @{
        instance = @{
            status = 'Completed'
            incidentCount = 0
            workflowExecutionId = 'fixture-execution'
            artifactId = 'fixture-artifact'
            sourceReferenceId = 'fixture-source'
        }
        activities = @(@{
            executableNodeId = 'write-root'
            activityType = 'Elsa.WriteLine'
            status = 'Completed'
            workflowExecutionId = 'fixture-execution'
        })
        incidents = @()
    }
}

$expectedMessage = 'Hello World from the single-activity flow!'

function Assert-Rejected {
    param(
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][scriptblock] $Mutate,
        [AllowEmptyString()][string] $ServerOutput = "$expectedMessage`n",
        [AllowEmptyString()][string] $MessageToMatch = $expectedMessage
    )
    $result = New-ValidWorkflowResult
    & $Mutate $result
    try {
        Assert-WorkflowFlowResult -Instance $result -ExpectedMessage $MessageToMatch -ServerOutput $ServerOutput
    } catch {
        Write-Host "  REJECT $Name"
        return
    }
    throw "The workflow verdict accepted invalid result: $Name"
}

Write-Host '== Single WriteLine workflow verdict =='
Assert-WorkflowFlowResult -Instance (New-ValidWorkflowResult) -ExpectedMessage $expectedMessage -ServerOutput "$expectedMessage`n"
Write-Host '  ACCEPT completed WriteLine with exact output and measured zero incidents'

$jsonResult = '{"instance":{"status":"Completed","incidentCount":null},"activitiesDeferred":true,"activities":[],"incidents":[]}' | ConvertFrom-Json
$deferred = @(@{ executableNodeId = 'write-root'; activityType = 'Elsa.WriteLine'; status = 'Completed'; incidentCount = 0 })
Assert-WorkflowFlowResult -Instance $jsonResult -DeferredActivities $deferred -ExpectedMessage $expectedMessage -ServerOutput "$expectedMessage`n"
Write-Host '  ACCEPT complete deferred WriteLine with unavailable aggregate and measured activity incidents'

$deferredCases = @(
    @{ Name = 'mixed inline and deferred rows'; Mutate = { param($r, $row) $r.activities = @($row) }; Error = '*unexpected inline activity rows*' },
    @{ Name = 'positive activity incident count'; Mutate = { param($r, $row) $row.incidentCount = 1 }; Error = '*Expected activity incident count 0*' },
    @{ Name = 'fractional activity incident count'; Mutate = { param($r, $row) $row.incidentCount = 1e-40 }; Error = '*Expected activity incident count 0*' },
    @{ Name = 'missing activity incident measurement'; Mutate = { param($r, $row) [void]$row.Remove('incidentCount') }; Error = "*missing property 'incidentCount'*" },
    @{ Name = 'null activity incident measurement'; Mutate = { param($r, $row) $row.incidentCount = $null }; Error = "*numeric 'incidentCount'*" },
    @{ Name = 'returned incident with unavailable aggregate'; Mutate = { param($r, $row) $r.incidents = @(@{ message = 'injected incident' }) }; Error = '*Expected zero returned incidents*' }
)
foreach ($case in $deferredCases) {
    $result = '{"instance":{"status":"Completed","incidentCount":null},"activitiesDeferred":true,"activities":[],"incidents":[]}' | ConvertFrom-Json
    $row = $deferred[0].Clone()
    & $case.Mutate $result $row
    try {
        Assert-WorkflowFlowResult -Instance $result -DeferredActivities @($row)
    } catch {
        if ($_.Exception.Message -notlike $case.Error) { throw }
        Write-Host "  REJECT $($case.Name)"
        continue
    }
    throw "The workflow verdict accepted invalid deferred result: $($case.Name)"
}

$cases = @(
    @{ Name = 'non-completed instance status'; Mutate = { param($r) $r.instance.status = 'Finished' } },
    @{ Name = 'array workflow status'; Mutate = { param($r) $r.instance.status = @('Faulted') } },
    @{ Name = 'faulted instance despite matching output'; Mutate = { param($r) $r.instance.status = 'Faulted'; $r.instance.incidentCount = $null } },
    @{ Name = 'scalar returned activity'; Mutate = { param($r) $r.activities = $r.activities[0] } },
    @{ Name = 'partial inline activity evidence'; Mutate = { param($r) $r.activityNextContinuationToken = 'next' } },
    @{ Name = 'non-boolean deferred marker'; Mutate = { param($r) $r.activitiesDeferred = 'true' } },
    @{ Name = 'deferred result without separate evidence'; Mutate = { param($r) $r.activitiesDeferred = $true; $r.activities = @() } },
    @{ Name = 'unmeasured incident count on inline host'; Mutate = { param($r) $r.instance.incidentCount = $null } },
    @{ Name = 'nonzero count smaller than decimal precision'; Mutate = { param($r) $r.instance.incidentCount = 1e-40 } },
    @{ Name = 'scalar incident evidence'; Mutate = { param($r) $r.incidents = @{} } },
    @{ Name = 'missing returned activity'; Mutate = { param($r) $r.activities = @() } },
    @{ Name = 'additional returned activity'; Mutate = { param($r) $r.activities += @{ executableNodeId = 'other'; activityType = 'WriteLine'; status = 'Completed' } } },
    @{ Name = 'linguistically equal but non-exact status'; Mutate = { param($r) $r.instance.status = "Completed$([char]0x00ad)" } },
    @{ Name = 'activity type trailing newline'; Mutate = { param($r) $r.activities[0].activityType = "Elsa.WriteLine`n" } },
    @{ Name = 'wrong node identity'; Mutate = { param($r) $r.activities[0].executableNodeId = 'other' } },
    @{ Name = 'wrong activity type'; Mutate = { param($r) $r.activities[0].activityType = 'Elsa.Activities.Primitives.Activities.SetVariable' } },
    @{ Name = 'non-completed activity status'; Mutate = { param($r) $r.activities[0].status = 'Faulted' } },
    @{ Name = 'reported incident count'; Mutate = { param($r) $r.instance.incidentCount = 1 } },
    @{ Name = 'string reported incident count'; Mutate = { param($r) $r.instance.incidentCount = '0' } },
    @{ Name = 'boolean reported incident count'; Mutate = { param($r) $r.instance.incidentCount = $false } },
    @{ Name = 'missing reported incident count'; Mutate = { param($r) [void]$r.instance.Remove('incidentCount') } },
    @{ Name = 'returned incident collection'; Mutate = { param($r) $r.incidents = @(@{ message = 'injected incident' }) } },
    @{ Name = 'missing returned incident collection'; Mutate = { param($r) [void]$r.Remove('incidents') } }
)

foreach ($case in $cases) {
    Assert-Rejected -Name $case.Name -Mutate $case.Mutate
}

Assert-Rejected -Name 'missing stdout line' -Mutate {} -ServerOutput ''
Assert-Rejected -Name 'stdout message only appears inside a line' -Mutate {} -ServerOutput "log: $expectedMessage`n"
Assert-Rejected -Name 'stdout message is an unfinished line' -Mutate {} -ServerOutput $expectedMessage
$softHyphen = [char]0x00ad
Assert-Rejected -Name 'linguistically equivalent stdout differs from the exact line' -Mutate {} -ServerOutput "$softHyphen$expectedMessage`n"
Assert-Rejected -Name 'CRLF separator is not a blank output line' -Mutate {} -ServerOutput "startup`r`n" -MessageToMatch ''
Assert-WorkflowFlowResult -Instance (New-ValidWorkflowResult) -ExpectedMessage '' -ServerOutput "startup`r`n`r`n"
Write-Host '  ACCEPT a real blank output line when explicitly expected'
$passed = $cases.Count + $deferredCases.Count + 8
if (-not $SkipMutationProof) {
    $mutationRoot = Join-Path ([IO.Path]::GetTempPath()) "elsa-workflow-verdict-mutation-$([guid]::NewGuid().ToString('N'))"
    New-Item -Path $mutationRoot -ItemType Directory -Force | Out-Null
    $mutantPath = Join-Path $mutationRoot '_WorkflowFlowVerdict.ps1'
    $mutantLog = Join-Path $mutationRoot 'mutant-test.log'
    @'
function Assert-WorkflowFlowResult {
    param([AllowNull()] $Instance, $ExpectedMessage, $ServerOutput)
}
'@ | Set-Content -LiteralPath $mutantPath

    try {
        $mutantExitCode = Invoke-TestPowerShell -ScriptPath $PSCommandPath -LogPath $mutantLog -ScriptArguments @('-VerdictModulePath', $mutantPath, '-SkipMutationProof')
        $mutantOutput = Get-Content -LiteralPath $mutantLog -Raw
        if ($mutantExitCode -eq 0 -or $mutantOutput.IndexOf('The workflow verdict accepted invalid deferred result', [StringComparison]::Ordinal) -lt 0) {
            Write-Host $mutantOutput
            throw "The negative-case tests did not kill the assertion-bypass mutant (exit $mutantExitCode)."
        }
        Write-Host '  MUTATION REJECTED: bypassing the verdict makes the negative-case test process fail'
        $passed++

        # Exercise the actual smoke script's verdict wiring with stubbed REST boundaries.
        # This proves process failure propagation, not an HTTP or running-server journey.
        $smokePath = Join-Path $mutationRoot 'Test-WorkflowFlow.ps1'
        $fixturePath = Join-Path $mutationRoot 'result.json'
        $smokeLog = Join-Path $mutationRoot 'smoke-test.log'
        $canonicalSmoke = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Test-WorkflowFlow.ps1') -Raw
        $canonicalSmoke | Set-Content -LiteralPath $smokePath
        Copy-Item -LiteralPath $VerdictModulePath -Destination $mutantPath -Force
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '_WorkflowSmokeActivityEvidence.ps1') -Destination $mutationRoot
        @'
$ErrorActionPreference = 'Stop'
function Invoke-Step { param($Step, [scriptblock] $Action) & $Action }
function Connect-Elsa { return @{} }
function Get-ActivityVersionId { return 'fixture-version' }
function New-ActivityNode { return @{} }
function New-LiteralInput { return @{} }
function Submit-Workflow { return @{ definition = @{ id = 'fixture-definition' }; version = @{ id = 'fixture-version' } } }
function Publish-WorkflowVersion { return @{ artifactId = 'fixture-artifact'; sourceReferenceId = 'fixture-source' } }
function Invoke-Artifact {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'suppress-output'))) {
        Add-Content -LiteralPath (Join-Path $PSScriptRoot 'server.out.log') -Value 'Hello World from the single-activity flow!'
    }
    return @{ workflowExecutionId = 'fixture-execution'; commandDispatchStatus = 'Dispatched' }
}
function Wait-WorkflowInstance { return (Get-Content -LiteralPath "$PSScriptRoot/result.json" -Raw | ConvertFrom-Json) }
function Show-WorkflowInstance { }
'@ | Set-Content -LiteralPath (Join-Path $mutationRoot '_ElsaCommon.ps1')

        $outputPath = Join-Path $mutationRoot 'server.out.log'
        Set-Content -LiteralPath $outputPath -Value "stdout before dispatch"
        $arguments = @('-ServerOutputPath', $outputPath)
        New-ValidWorkflowResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
        $validExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments $arguments
        if ($validExitCode -ne 0) { throw "Canonical smoke rejected a valid boundary fixture: $(Get-Content -LiteralPath $smokeLog -Raw)" }
        # The positive dispatch left an exact line in the file. The next dispatch must not reuse it.
        $suppressOutput = Join-Path $mutationRoot 'suppress-output'
        New-Item -Path $suppressOutput -ItemType File | Out-Null
        $staleExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments $arguments
        $staleOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($staleExitCode -eq 0 -or $staleOutput -notlike '*complete line in owned*') {
            throw "Canonical smoke accepted a line that predates dispatch: $staleOutput"
        }
        Remove-Item -LiteralPath $suppressOutput
        Write-Host '  WIRING: rejects a matching stdout line left by a previous dispatch'
        $passed++

        [IO.File]::WriteAllText($outputPath, '')
        New-Item -Path $suppressOutput -ItemType File | Out-Null
        $emptyExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments $arguments
        $emptyOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($emptyExitCode -eq 0 -or $emptyOutput -notlike '*complete line in owned*') {
            throw "Canonical smoke did not reject empty stdout via the exact-output verdict: $emptyOutput"
        }
        Remove-Item -LiteralPath $suppressOutput
        Write-Host '  WIRING: an empty stdout file fails the output assertion'
        $passed++

        $identityCases = @(
            @{ Error = '*belongs to a different workflow*'; Field = 'workflowExecutionId'; Value = 'foreign-execution' },
            @{ Error = '*belongs to a different workflow*'; Field = 'artifactId'; Value = 'foreign-artifact' },
            @{ Error = '*belongs to a different workflow*'; Field = 'sourceReferenceId'; Value = 'foreign-source' },
            @{ Error = '*foreign workflow execution*'; Field = 'row-owner'; Value = 'foreign-execution' },
            @{ Error = "*missing property 'workflowExecutionId'*"; Field = 'missing-row-owner' }
        )
        foreach ($case in $identityCases) {
            $foreign = New-ValidWorkflowResult
            switch ($case.Field) {
                'row-owner' { $foreign.activities[0].workflowExecutionId = $case.Value }
                'missing-row-owner' { [void]$foreign.activities[0].Remove('workflowExecutionId') }
                default { $foreign.instance[$case.Field] = $case.Value }
            }
            $foreign | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
            $foreignExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments $arguments
            $foreignOutput = Get-Content -LiteralPath $smokeLog -Raw
            if ($foreignExitCode -eq 0 -or $foreignOutput -notlike $case.Error) {
                throw "Canonical smoke accepted a foreign '$($case.Field)': $foreignOutput"
            }
            Write-Host "  WIRING: rejects foreign '$($case.Field)'"
            $passed++
        }

        $invalidResult = New-ValidWorkflowResult
        $invalidResult.instance.status = 'Faulted'
        $invalidResult.activities[0].activityType = 'Elsa.Fault'
        $invalidResult.activities[0].status = 'Faulted'
        $invalidResult.instance.artifactId = 'foreign-artifact'
        $invalidResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
        $foreignFaultExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
        $foreignFaultOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($foreignFaultExitCode -eq 0 -or $foreignFaultOutput -notlike '*belongs to a different workflow*') {
            throw "Canonical smoke treated a foreign fault as the deliberately faulted execution: $foreignFaultOutput"
        }
        Write-Host '  WIRING: the deliberate fault verdict binds the publication too'
        $passed++

        $invalidResult.instance.artifactId = 'fixture-artifact'
        $faultRow = $invalidResult.activities[0]
        $faultRow.workflowExecutionId = 'foreign-execution'
        $invalidResult.activities = ,@($faultRow)
        $invalidResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
        $nestedExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
        $nestedOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($nestedExitCode -eq 0 -or $nestedOutput -notlike '*requires one object per row*') {
            throw "Canonical smoke accepted a nested foreign fault row: $nestedOutput"
        }
        Write-Host '  WIRING: the deliberate fault verdict rejects a nested foreign activity row'
        $passed++

        $faultRow.workflowExecutionId = 'fixture-execution'
        $invalidResult.activities = @($faultRow)
        foreach ($invalidStart in @($null, 'not a date', '2026-02-31T00:00:00Z')) {
            $faultRow.startedAt = $invalidStart
            $invalidResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
            $refusedExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
            $refusedOutput = Get-Content -LiteralPath $smokeLog -Raw
            if ($refusedExitCode -eq 0 -or $refusedExitCode -eq $WorkflowSmokeFaultControlExitCode -or $refusedOutput -notlike '*record the deliberately faulted activity*') {
                throw "Canonical smoke treated a missing or invalid start as the deliberate Fault: $refusedOutput"
            }
            Write-Host "  WIRING: rejects a Faulted activity with invalid start '$invalidStart'"
            $passed++
        }

        $faultRow.startedAt = '2026-01-01T00:00:00Z'
        $invalidResult.instance.status = "Faulted'. unrelated"
        $invalidResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
        $spoofedExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
        if ($spoofedExitCode -eq 0 -or $spoofedExitCode -eq $WorkflowSmokeFaultControlExitCode) {
            throw 'Canonical smoke treated a status containing the rejection text as the deliberate Fault.'
        }
        Write-Host '  WIRING: rejects a status that imitates the deliberate Fault diagnostic'
        $passed++

        $invalidResult.instance.status = 'Faulted'
        $invalidResult | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $fixturePath
        $invalidExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
        $invalidOutput = Get-Content -LiteralPath $smokeLog -Raw
        if ($invalidExitCode -ne $WorkflowSmokeFaultControlExitCode -or $invalidOutput.IndexOf("Expected workflow status 'Completed'; got 'Faulted'.", [StringComparison]::Ordinal) -lt 0) {
            throw "Canonical smoke failed to reject invalid status through its child exit: $invalidOutput"
        }
        Write-Host '  WIRING: canonical smoke accepts valid fixture and exits nonzero for invalid status'
        $passed++

        $assertionCall = 'Assert-WorkflowFlowResult -Instance $inst'
        if (-not $canonicalSmoke.Contains($assertionCall)) { throw 'Canonical verdict call changed; update the wiring mutation deliberately.' }
        $canonicalSmoke.Replace($assertionCall, '# verdict call removed by mutation proof') | Set-Content -LiteralPath $smokePath
        $bypassExitCode = Invoke-TestPowerShell -ScriptPath $smokePath -LogPath $smokeLog -ScriptArguments ($arguments + '-FaultControl')
        if ($bypassExitCode -ne 0) { throw 'Removing the verdict call did not reproduce the false-green smoke; the wiring mutation is inconclusive.' }
        Write-Host '  MUTATION REJECTED: removing the canonical verdict call falsely succeeds for the same invalid fixture'
        $passed++

    } finally {
        Remove-Item -LiteralPath $mutationRoot -Recurse -Force
    }
}

Write-Host "== verdict: $passed/$passed passed =="
