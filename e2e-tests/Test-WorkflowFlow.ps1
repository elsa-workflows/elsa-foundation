<#
.SYNOPSIS
    Single-activity workflow: login -> submit (definition + version) -> publish -> execute -> observe.
.DESCRIPTION
    Simplest end-to-end backend flow. Builds a one-node WriteLine workflow, runs it, and prints
    the resulting instance (status + activity executions). Pass ServerOutputPath to verify the exact
    WriteLine output from an owned host. Requires the server running from source:
        dotnet run --project server/apps/Elsa.Workbench.Host/Elsa.Workbench.Host.csproj --launch-profile http
.EXAMPLE
    pwsh ./e2e-tests/Test-WorkflowFlow.ps1
    pwsh ./e2e-tests/Test-WorkflowFlow.ps1 -Message "Hi there"
#>
[CmdletBinding()]
param(
    [string] $BaseUrl  = "http://localhost:5095",
    [string] $Username = "admin",
    [string] $Password = "Password123!",
    [string] $Message  = "Hello World from the single-activity flow!",
    [string] $ServerOutputPath
)
. "$PSScriptRoot/_ElsaCommon.ps1"

Write-Host "== Single Elsa.WriteLine workflow ==  -> $BaseUrl" -ForegroundColor Cyan
$ctx = Connect-Elsa -BaseUrl $BaseUrl -Username $Username -Password $Password

$version = Invoke-Step "resolve Elsa.WriteLine" { Get-ActivityVersionId -Ctx $ctx -TypeKey 'Elsa.WriteLine' }
$root = New-ActivityNode -NodeId 'write-root' -VersionId $version -Inputs @(
    (New-LiteralInput -ReferenceKey text -Value $Message)
)

$def = Invoke-Step "submit"  { Submit-Workflow -Ctx $ctx -Name "Elsa.WriteLine-$(Get-Date -Format HHmmss)-$(Get-Random -Max 9999)" -Description "single Elsa.WriteLine" -RootActivity $root }
Write-Host ("[submit]  definition={0} version={1}" -f $def.definition.id, $def.version.id)

$pub = Invoke-Step "publish" { Publish-WorkflowVersion -Ctx $ctx -VersionId $def.version.id }
Write-Host ("[publish] artifact={0}" -f $pub.artifactId)

$printedBefore = if ($ServerOutputPath) { @(Get-Content -LiteralPath $ServerOutputPath).Count } else { 0 }

$run = Invoke-Step "execute" { Invoke-Artifact -Ctx $ctx -ArtifactId $pub.artifactId -SourceReferenceId $pub.sourceReferenceId }
Write-Host ("[execute] execution={0} dispatch={1}" -f $run.workflowExecutionId, $run.commandDispatchStatus)

Write-Host "[observe] instance detail:"
$inst = Wait-WorkflowInstance -Ctx $ctx -ExecutionId $run.workflowExecutionId
Show-WorkflowInstance -Instance $inst
Assert-RunCompleted -Instance $inst -Nodes 'write-root'

if ($ServerOutputPath) {
    Assert-ServerPrinted -Path $ServerOutputPath -AfterLine $printedBefore -Expected $Message
} else {
    Write-Host "Verify this line in the server console:"
    Write-Host "  $Message"
}
