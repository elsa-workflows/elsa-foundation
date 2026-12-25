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

$printedBefore = if ($ServerOutputPath) { @(Get-Content -LiteralPath $ServerOutputPath).Count } else { 0 }

$run = Invoke-Step "execute" { Invoke-Artifact -Ctx $ctx -ArtifactId $pub.artifactId -SourceReferenceId $pub.sourceReferenceId }
Write-Host ("[execute] execution={0} dispatch={1}" -f $run.workflowExecutionId, $run.commandDispatchStatus)

Write-Host "[observe] instance detail:"
$inst = Wait-WorkflowInstance -Ctx $ctx -ExecutionId $run.workflowExecutionId
Show-WorkflowInstance -Instance $inst
Assert-RunCompleted -Instance $inst -Nodes (@('sequence-root') + @($children | ForEach-Object { $_.nodeId }))

$printed = @($Lines | ForEach-Object { "$ExpectedOutputPrefix$_" })
if ($ServerOutputPath) {
    Assert-ServerPrinted -Path $ServerOutputPath -AfterLine $printedBefore -Expected $printed
} else {
    Write-Host "Verify these lines, in this order, in the server console:"
    $printed | ForEach-Object { Write-Host "  $_" }
}
