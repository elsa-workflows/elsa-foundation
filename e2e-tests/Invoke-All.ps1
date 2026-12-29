<#
.SYNOPSIS
    Runs every end-to-end script against a Workbench of its own and reports the ones that fail.
.DESCRIPTION
    Starts the built Workbench on a free port with empty SQLite databases, and stops it at the end. Scripts that start a
    server themselves run without an address. Needs PowerShell 7 and Python 3.
.EXAMPLE
    pwsh ./e2e-tests/Invoke-All.ps1
    pwsh ./e2e-tests/Invoke-All.ps1 -Filter 'variables/*'
#>
#requires -Version 7.0
[CmdletBinding()]
param([string] $Filter = '*')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/_ServerLifecycle.ps1"

$testDrive = 'test_designer_test_drive.py'
$scripts = @(Get-ChildItem -Path $PSScriptRoot -Recurse -Include 'Test-*.ps1', $testDrive | Sort-Object FullName |
    Where-Object { [IO.Path]::GetRelativePath($PSScriptRoot, $_.FullName).Replace('\', '/') -like $Filter })
if ($scripts.Count -eq 0) { throw "No script matches '$Filter'." }

$contentRoot = New-ElsaContentRoot -Prefix 'elsa-e2e-all'
$baseUrl = Resolve-ElsaServerBaseUrl
$failed = @()
try {
    Start-OwnedElsaServer -BaseUrl $baseUrl -ContentRoot $contentRoot
    foreach ($script in $scripts) {
        $name = [IO.Path]::GetRelativePath($PSScriptRoot, $script.FullName).Replace('\', '/')
        $startsServer = Select-String -LiteralPath $script.FullName -Pattern '_ServerLifecycle', '_FileDeploymentCommon' -SimpleMatch -Quiet
        $address = if ($startsServer -or $name -eq 'Test-SourceEditTrxVerdict.ps1') { @() } else { @('-BaseUrl', $baseUrl) }
        $elapsed = [Diagnostics.Stopwatch]::StartNew()
        $output = if ($script.Name -ceq $testDrive) {
            & python3 $script.FullName --base-url $baseUrl --output-dir (Join-Path $contentRoot 'test-drive') *>&1
        } else {
            & pwsh -NoProfile -File $script.FullName @address *>&1
        }
        $passed = $LASTEXITCODE -eq 0
        Write-Host ("{0} {1,5:n1} s  {2}" -f $(if ($passed) { 'PASS' } else { 'FAIL' }), $elapsed.Elapsed.TotalSeconds, $name)
        if (-not $passed) { $failed += $name; $output | ForEach-Object { Write-Host "    $_" } }
    }
} finally {
    Remove-OwnedElsaServer -ContentRoot $contentRoot -KeepContentRoot:($failed.Count -gt 0)
}
Write-Host "$($scripts.Count - $failed.Count) of $($scripts.Count) scripts passed."
if ($failed.Count -gt 0) { throw "Failed: $($failed -join ', ')" }
