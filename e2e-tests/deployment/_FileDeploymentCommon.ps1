<#
.SYNOPSIS
    Shared helpers for the file-based workflow deployment suite (spec 147).
.DESCRIPTION
    Adds on top of _ElsaCommon.ps1: definition-file authoring (envelope array with a pinned
    definitionId and an activity version id), and the environment that composes the
    JsonWorkflowReconciliation feature on a server launch (env vars layer above shells.json,
    so no repo file is edited). The server process itself is owned through ../_ServerLifecycle.ps1:
    the suite starts its own Workbench and stops only that process.
#>

. "$PSScriptRoot/../_ElsaCommon.ps1"
. "$PSScriptRoot/../_ServerLifecycle.ps1"

# --- definition-file authoring -------------------------------------------------

# Write one definition file (a single-envelope array) into $Folder. The root activity is a WriteLine
# with a literal text input; $ActivityVersionId names an activity and its version, such as Elsa.WriteLine@4.0.0.
function Write-DefinitionFile {
    param(
        [Parameter(Mandatory)][string] $Folder,
        [Parameter(Mandatory)][string] $FileName,
        [Parameter(Mandatory)][string] $DefinitionId,
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $ActivityVersionId,
        [string] $Version = "1.0.0"
    )
    $envelope = @(
        @{
            definitionId = $DefinitionId
            name         = $Name
            description  = "e2e file-based deployment (spec 147)"
            version      = $Version
            state        = @{
                variables               = @()
                inputs                  = @()
                outputs                 = @()
                workflowActivityOptions = $null
                strategyOptions         = $null
                rootActivity            = (New-ActivityNode -NodeId "write-line" -VersionId $ActivityVersionId `
                    -Inputs @((New-LiteralInput -ReferenceKey "text" -Value "deployed from file")))
            }
        }
    )
    $path = Join-Path $Folder $FileName
    # ConvertTo-Json without -AsArray (PS 5.1) unwraps single-element arrays; wrap explicitly.
    $json = "[" + (($envelope | ForEach-Object { $_ | ConvertTo-Json -Depth 30 }) -join ",") + "]"
    Set-Content -Path $path -Value $json -Encoding utf8
    Write-Host "  [defs] wrote $path (definitionId=$DefinitionId, name=$Name)"
    return $path
}

# --- feature composition ----------------------------------------------------------

# Environment that adds JsonWorkflowReconciliation to a server launch. It sits above shells.json, and the section's
# presence enables the feature.
function Get-FileDeploymentEnvironment {
    param([Parameter(Mandatory)][string] $SourceId, [Parameter(Mandatory)][string] $FolderPath)
    $options = 'CShells__Shells__default__Features__JsonWorkflowReconciliation__Options__'
    Write-Host "  [server] composing JsonWorkflowReconciliation (SourceId=$SourceId, FolderPath=$FolderPath, PublishOnReconcile=true)"
    return @{ "${options}SourceId" = $SourceId; "${options}FolderPath" = $FolderPath; "${options}PublishOnReconcile" = 'true' }
}
