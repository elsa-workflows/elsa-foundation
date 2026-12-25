<#
.SYNOPSIS
    Terminate from within: the Finish intrinsic ends the workflow early; downstream steps do not run.
.DESCRIPTION
    Sequence[ WriteLine, Finish(outcome), WriteLine ]: the run completes, and the step after Finish never runs.
    Requires the server running from source (see ../README.md).
#>
[CmdletBinding()]
param(
    [string] $BaseUrl  = "http://localhost:5095",
    [string] $Username = "admin",
    [string] $Password = "Password123!",
    [string] $Outcome  = "early-exit"
)
. "$PSScriptRoot/../_ElsaCommon.ps1"

Write-Host "== Terminate from within (Finish intrinsic) ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password
$seq = Invoke-Step "resolve Sequence"  { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.Sequence' }
$wl  = Invoke-Step "resolve WriteLine" { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.WriteLine' }

$before = New-ActivityNode -NodeId "before" -VersionId $wl -Inputs @( (New-LiteralInput -ReferenceKey "text" -Value "before finish") )
$finish = @{
    nodeId            = "finish"
    activityVersionId = "elsa.intrinsic.finish@1"
    outputs           = @()
    intrinsic         = @{ kind = "finish" }
    inputs            = @( (New-LiteralInput -ReferenceKey "outcome" -Value $Outcome) )
}
$after  = New-ActivityNode -NodeId "after" -VersionId $wl -Inputs @( (New-LiteralInput -ReferenceKey "text" -Value "after finish (should NOT run)") )
$root = New-ActivityNode -NodeId "root" -VersionId $seq -Structure (New-SequenceStructure -Activities @($before, $finish, $after))

$def = Invoke-Step "submit"  { Submit-Workflow -Ctx $ctx -Name "Finish-$(Get-Random -Max 9999)" -Description "Finish terminate" -RootActivity $root }
$pub = Invoke-Step "publish" { Publish-WorkflowVersion -Ctx $ctx -VersionId $def.version.id }
$run = Invoke-Step "execute" { Invoke-Artifact -Ctx $ctx -ArtifactId $pub.artifactId -SourceReferenceId $pub.sourceReferenceId }
$inst = Wait-WorkflowInstance -Ctx $ctx -ExecutionId $run.workflowExecutionId
Show-WorkflowInstance -Instance $inst
Assert-That 'the workflow completed' ($inst.instance.status -eq 'Completed') "status = $($inst.instance.status)"
Assert-That 'the step before Finish ran' ((Get-NodeRunCount -Instance $inst -NodeId 'before') -eq 1)
Assert-That 'the step after Finish did not run' ((Get-NodeRunCount -Instance $inst -NodeId 'after') -eq 0)
