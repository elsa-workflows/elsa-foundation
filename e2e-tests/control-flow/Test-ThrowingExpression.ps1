<#
.SYNOPSIS
    An input expression that throws faults the run and records a blocking incident.
.DESCRIPTION
    Binds a WriteLine's `text` to a JavaScript expression that throws.
    Requires the server running from source (see ../README.md).
#>
[CmdletBinding()]
param(
    [string] $BaseUrl  = "http://localhost:5095",
    [string] $Username = "admin",
    [string] $Password = "Password123!"
)
. "$PSScriptRoot/../_ElsaCommon.ps1"

Write-Host "== Throwing input expression ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password
$seq = Invoke-Step "resolve Sequence"  { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.Sequence' }
$wl  = Invoke-Step "resolve WriteLine" { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.WriteLine' }

# WriteLine.text bound to a JS expression that throws at evaluation.
$boom = New-ActivityNode -NodeId "boom" -VersionId $wl -Inputs @(
    @{ referenceKey = "text"; value = @{ value = "(function(){ throw new Error('thrown-by-test'); })()"; expressionType = "JavaScript" }; autoEvaluate = $null; evaluatorType = $null; storageDriverType = $null; isSensitive = $null }
)
$root = New-ActivityNode -NodeId "root" -VersionId $seq -Structure (New-SequenceStructure -Activities @($boom))

$def = Invoke-Step "submit"  { Submit-Workflow -Ctx $ctx -Name "Throwing-$(Get-Random -Max 9999)" -RootActivity $root }
$pub = Invoke-Step "publish" { Publish-WorkflowVersion -Ctx $ctx -VersionId $def.version.id }
$run = Invoke-Step "execute" { Invoke-Artifact -Ctx $ctx -ArtifactId $pub.artifactId -SourceReferenceId $pub.sourceReferenceId }
$inst = Wait-WorkflowInstance -Ctx $ctx -ExecutionId $run.workflowExecutionId
Show-WorkflowInstance -Instance $inst
Assert-That 'the workflow faulted' ($inst.instance.status -eq 'Faulted') "status = $($inst.instance.status)"
Assert-That 'a blocking incident names the failure' (@($inst.incidents | Where-Object { $_.isBlocking -and $_.message -match 'thrown-by-test' }).Count -ge 1) "incidents = $($inst.incidents | ConvertTo-Json -Compress)"
