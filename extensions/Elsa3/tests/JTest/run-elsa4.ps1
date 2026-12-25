#!/usr/bin/env pwsh
<#
.SYNOPSIS
Runs the acceptance suites on Elsa 4: converts the run set, starts a migration host on it with an empty store, runs the
suites with JTest and prints one line per suite. See README.md, "Elsa 4".
.EXAMPLE
./run-elsa4.ps1
.EXAMPLE
./run-elsa4.ps1 'tests/branching/*' 'tests/http/*'
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(ValueFromRemainingArguments)] [string[]] $Suites = @('tests/**/*'),
    [int] $Port = 5096,
    [string] $RunFolder = (Join-Path ([IO.Path]::GetTempPath()) 'elsa4-jtest-run')
)
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path "$PSScriptRoot/../../../..").Path
$hostProject = "$repository/server/apps/Elsa.Migration.Host"
$cliProject = "$repository/extensions/Elsa3/src/Migration/Cli"
$feature = 'CShells__Shells__default__Features__'
$excludedDefinitions = 'branching-implicit.json', 'branching-wait-all-active.json'
$excludedSuites = '!tests/performance/baseline-dispatch-tests.json', '!tests/branching/implicit-tests.json', '!tests/branching/join-wait-all-active-tests.json'

function Test-Ready {
    try { (Invoke-WebRequest "http://localhost:$Port/health/ready").StatusCode -eq 200 } catch { $false }
}

if (Test-Ready) { throw "Another host already answers on port $Port." }
# The host runs in another folder, so a relative path has to be resolved here.
$RunFolder = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($RunFolder)
Set-Location $PSScriptRoot
foreach ($folder in $RunFolder, 'artifacts') { if (Test-Path $folder) { Remove-Item -Recurse -Force $folder } }
New-Item -ItemType Directory -Force "$RunFolder/export", "$RunFolder/host" | Out-Null

Write-Host '== Convert the run set'
$setup = Get-Content import-and-publish-workflows.json -Raw
foreach ($match in [regex]::Matches($setup, '"filePath":\s*"workflow-definitions/([^"]+)"')) {
    $name = $match.Groups[1].Value
    if ($name -in $excludedDefinitions) { continue }
    Copy-Item $(if (Test-Path "adjusted/$name") { "adjusted/$name" } else { "workflow-definitions/$name" }) "$RunFolder/export"
}
dotnet build $cliProject -c Release -v quiet -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'The migration CLI does not build.' }
dotnet build $hostProject -c Release -v quiet -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'The migration host does not build.' }
# Exits with 1 when the report has findings to fix, which this run set has; a run that wrote no report has failed.
dotnet run --project $cliProject -c Release --no-build -- workflows inventory "$RunFolder/export" --out "$RunFolder/out" | Out-Null
$report = Get-Content "$RunFolder/out/report.json" -Raw | ConvertFrom-Json
foreach ($definition in $report.definitions | Where-Object { -not $_.published }) {
    $codes = ($definition.findings | Where-Object severity -eq 'error').code | Sort-Object -Unique
    Write-Host "refused: $($definition.name): $($codes -join ', ')"
}
# The suites read the inputs and outputs of steps, which a published workflow records only when asked (ADR 0100).
foreach ($file in Get-ChildItem "$RunFolder/out/migrated/workflows" -Filter *.json) {
    $versions = [Text.Json.Nodes.JsonNode]::Parse((Get-Content $file -Raw))
    foreach ($version in $versions) { $version['state']['strategyOptions']['valueRecording'] = [Text.Json.Nodes.JsonObject]::new() }
    Set-Content $file $versions.ToJsonString()
}

Write-Host '== Start the migration host'
# The host reads its settings and keeps its store in the working directory, so a run never touches the project folder.
Copy-Item "$hostProject/appsettings*.json", "$hostProject/shells.json", "$hostProject/composition-reasons.json" "$RunFolder/host"
$settings = @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    ASPNETCORE_URLS = "http://localhost:$Port"
    "${feature}JsonWorkflowReconciliation__Options__FolderPath" = "$RunFolder/out/migrated/workflows"
    "${feature}JsonActivityReconciliation__Options__FilePath" = "$RunFolder/out/migrated/activities/activities.json"
    # The big-data suite passes 6 MB of JSON to its scripts; the defaults are 1 MB and 100,000 nodes.
    "${feature}JavaScriptJintEngine__MaxInputBytes" = '16777216'
    "${feature}JavaScriptJintEngine__MaxInputNodes" = '1000000'
    "${feature}JavaScriptJintEngine__MaxResultBytes" = '16777216'
    "${feature}JavaScriptJintEngine__MaxResultNodes" = '1000000'
}
$server = Start-Process dotnet "`"$hostProject/bin/Release/net10.0/Elsa.Migration.Host.dll`"" -WorkingDirectory "$RunFolder/host" `
    -Environment $settings -RedirectStandardOutput "$RunFolder/host/host.log" -RedirectStandardError "$RunFolder/host/host.err" -PassThru
try {
    $deadline = (Get-Date).AddMinutes(3)
    while (-not (Test-Ready)) {
        if ($server.HasExited -or (Get-Date) -gt $deadline) { throw "The migration host did not become ready. See $RunFolder/host/host.log." }
        Start-Sleep 1
    }
    # The converter reported these as published, so a skip here is a conversion defect.
    Select-String -Path "$RunFolder/host/host.log" -Pattern "Skipping workflow definition .*" |
        ForEach-Object { Write-Host "host refused: $($_.Matches[0].Value)" }

    Write-Host '== Run the suites'
    # The Elsa 4 execute endpoint reads 'inputs' where Elsa 3 reads 'input'.
    (Get-Content test-files/big-mock-data.json -Raw).Replace('"input": {', '"inputs": {') | Set-Content "$RunFolder/big-data.json"
    $identity = (Get-Content "$hostProject/shells.json" -Raw | ConvertFrom-Json).CShells.Shells.default.Features.FoundationIdentityAspNetCoreIdentityEntityFrameworkCore
    $env:ELSA_API_BASE_URL = "http://localhost:$Port"
    $env:ELSA_EXECUTOR_BASE_URL = "http://localhost:$Port/workflows/http"
    $env:ADMIN_USERNAME = $identity.SeedAdminUserName
    $env:ADMIN_PASSWORD = $identity.SeedAdminPassword
    $env:CORRELATION_ID = [guid]::NewGuid().ToString('N')
    $env:DATE_NOW_ISO_STRING = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    $env:BIG_DATA_FILE = "$RunFolder/big-data.json"
    $env:JTEST_CONFIG_FILE = "$PSScriptRoot/global-configuration.elsa4.json"
    jtest run @Suites @excludedSuites --env-file environments/elsa4.json > "$RunFolder/jtest.log"
    $exitCode = $LASTEXITCODE
}
finally {
    if (-not $server.HasExited) { $server.Kill($true) }
}

$trace = Get-Content artifacts/trace.json -Raw | ConvertFrom-Json
foreach ($suite in $trace.suites | Sort-Object filePath) {
    $cases = $suite.cases.datasets
    $name = $suite.filePath -replace '^.*[\\/]tests[\\/](.+)-tests\.json$', '$1'
    '{0,-8} {1} ({2} of {3} cases)' -f $suite.outcome, $name, @($cases | Where-Object outcome -eq 'passed').Count, @($cases).Count
}
"$($trace.counts.passed) of $($trace.counts.total) suites passed. Details: $PSScriptRoot/artifacts/report.html, $RunFolder"
exit $exitCode
