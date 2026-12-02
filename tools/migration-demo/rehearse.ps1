param(
    [Parameter(Position = 0)]
    [ValidateSet('Before', 'After', 'Show', 'Edit', 'Stop')]
    [string] $Action = 'Before',
    [string] $InputFolder,
    [string] $SettingsPath = (Join-Path $PSScriptRoot 'demo-settings.Local.json'),
    [switch] $NoOpen
)

$ErrorActionPreference = 'Stop'
$settings = [pscustomobject]@{}
if (Test-Path -LiteralPath $SettingsPath) {
    $settings = Get-Content -LiteralPath $SettingsPath -Raw | ConvertFrom-Json
}
if ($settings.RepoRoot) {
    $demoRepo = [IO.Path]::GetFullPath($settings.RepoRoot)
}
else {
    $demoRepo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
}
$demoRoot = if ($settings.DataRoot) { [IO.Path]::GetFullPath($settings.DataRoot) } else { Join-Path $demoRepo '.agent-prefs/migration-demo' }
if (!$InputFolder) { $InputFolder = Join-Path $demoRoot 'working/export' }
$InputFolder = [IO.Path]::GetFullPath($InputFolder)
$sourceTimeZone = if ($settings.SourceTimeZone) { $settings.SourceTimeZone } else { 'Europe/Amsterdam' }
$statePath = Join-Path $demoRoot 'demo-state.json'
$runId = "$(Get-Date -Format 'yyyyMMdd-HHmmss')-$([guid]::NewGuid().ToString('N').Substring(0, 6))"
$logFolder = Join-Path $demoRoot 'logs'
$engineFolder = Join-Path $demoRepo 'apps/Elsa.Migration.Host'
$studioFolder = Join-Path $demoRepo 'Studio/src/apps/Elsa.Studio.Essentials.Host'
$engineExe = Join-Path $engineFolder 'bin/Debug/net10.0/Elsa.Migration.Host.exe'
$studioExe = Join-Path $studioFolder 'bin/Debug/net10.0/Elsa.Studio.Essentials.Host.exe'
New-Item -ItemType Directory -Force -Path $logFolder | Out-Null

function Read-State {
    if (Test-Path -LiteralPath $statePath) {
        return Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    }
    return [pscustomobject]@{ Before = $null; After = $null }
}

function Save-State($State) {
    $State | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding utf8
}

function Stop-DemoProcess([string] $Executable) {
    $resolvedExe = [IO.Path]::GetFullPath($Executable)
    Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($resolvedExe)) -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and [IO.Path]::GetFullPath($_.Path) -eq $resolvedExe } |
        ForEach-Object {
            Stop-Process -Id $_.Id -ErrorAction Stop
            Wait-Process -Id $_.Id -Timeout 15 -ErrorAction SilentlyContinue
        }
}

function Start-DemoProcess([string] $Executable, [string] $Folder, [string[]] $Arguments, [string] $Name) {
    if (!(Test-Path -LiteralPath $Executable)) { throw "Missing build: $Executable" }
    $stdout = Join-Path $logFolder "$runId-$Name.log"
    $stderr = Join-Path $logFolder "$runId-$Name.err.log"
    # Start-Process joins its argument array; quoting retains spaces in paths and connection strings.
    $quoted = @($Arguments | ForEach-Object { '"' + $_.Replace('"', '\"') + '"' })
    $process = Start-Process -FilePath $Executable -ArgumentList $quoted -WorkingDirectory $Folder `
        -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    return [pscustomobject]@{ Process = $process; Log = $stdout; ErrorLog = $stderr }
}

function Wait-DemoUrl([string] $Url, $Started, [string] $Name) {
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    while ([DateTime]::UtcNow -lt $deadline) {
        $Started.Process.Refresh()
        if ($Started.Process.HasExited) {
            Get-Content -LiteralPath $Started.ErrorLog -Tail 15 -ErrorAction SilentlyContinue | Write-Host
            throw "$Name stopped. Log: $($Started.Log)"
        }
        try {
            $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 3
            if ($response.StatusCode -eq 200) { return }
        }
        catch { }
        Start-Sleep -Milliseconds 750
    }
    throw "$Name is still starting. Log: $($Started.Log)"
}

function Open-Edits {
    $notes = if ($settings.EditNotesPath) { $settings.EditNotesPath } else { Join-Path $demoRoot 'DEMO-EDITS.md' }
    $editPaths = @()
    if (Test-Path -LiteralPath $notes) { $editPaths += $notes }
    foreach ($file in $settings.WorkflowFiles) {
        if ($file) { $editPaths += Join-Path $InputFolder $file }
    }
    Write-Host "Edit your workflow JSON under: $InputFolder"
    if (Test-Path -LiteralPath $notes) { Write-Host "Manual edits: $notes" }
    if ($NoOpen) { return }
    $editor = Get-Command code -ErrorAction SilentlyContinue
    if ($editor -and $editPaths.Count -gt 0) {
        & $editor.Source --reuse-window @editPaths | Out-Null
    }
    elseif (Test-Path -LiteralPath $notes) {
        Start-Process -FilePath notepad.exe -ArgumentList ('"' + $notes + '"')
    }
}

if ($Action -in @('Before', 'After')) {
    $state = Read-State
    $state.After = $null
    Save-State $state
    if (!(Test-Path -LiteralPath $InputFolder -PathType Container)) {
        throw "Copy your local workflow exports into $InputFolder first. See tools/migration-demo/README.md."
    }
    $cliExe = Join-Path $demoRepo 'extensions/Elsa3/src/Migration/Cli/bin/Debug/net10.0/Elsa3.Migration.Cli.exe'
    $output = Join-Path $demoRoot "reports/$($Action.ToLowerInvariant())-$runId"
    Write-Host "Assessing $InputFolder ..."
    $started = Start-DemoProcess $cliExe $demoRepo @(
        'workflows', 'assess', $InputFolder, '--out', $output, '--source-time-zone', $sourceTimeZone
    ) $Action.ToLowerInvariant()
    $started.Process.WaitForExit()
    $runExit = $started.Process.ExitCode
    if ($runExit -notin @(0, 1)) {
        Get-Content -LiteralPath $started.Log -Tail 15 -ErrorAction SilentlyContinue | Write-Host
        Get-Content -LiteralPath $started.ErrorLog -Tail 15 -ErrorAction SilentlyContinue | Write-Host
        throw "Assessment stopped with exit $runExit. Log: $($started.Log)"
    }
    $reportFile = Join-Path $output 'report.json'
    $htmlFile = Join-Path $output 'report.html'
    if (!(Test-Path -LiteralPath $reportFile) -or !(Test-Path -LiteralPath $htmlFile)) {
        throw "Assessment did not create a fresh report. Log: $($started.Log)"
    }
    $report = Get-Content -LiteralPath $reportFile -Raw | ConvertFrom-Json
    $state = Read-State
    if ($Action -eq 'Before') {
        $state.Before = $output
        $state.After = $null
    }
    else { $state.After = $output }
    Save-State $state
    Write-Host "Published/exported: $($report.summary.published) / $($report.summary.exported). Readable definitions: $($report.summary.definitions)." -ForegroundColor Green
    if ($runExit -eq 1) { Write-Host 'Other definitions still have findings; this is expected for this collection.' }
    Write-Host "Report: $htmlFile"
    if ($Action -eq 'Before') {
        Open-Edits
        Write-Host 'Make your JSON edits, save both files, then run: .\rehearse.ps1 after' -ForegroundColor Cyan
    }
    else { Write-Host 'To import and open Elsa 4, run: .\rehearse.ps1 show' -ForegroundColor Cyan }
    if (!$NoOpen) { Start-Process -FilePath $htmlFile }
}
elseif ($Action -eq 'Show') {
    $state = Read-State
    if (!$state.After) { throw 'Run .\rehearse.ps1 after first, after saving your manual edits.' }
    $workflows = Join-Path $state.After 'migrated/workflows'
    $activities = Join-Path $state.After 'migrated/activities/activities.json'
    if (!(Test-Path -LiteralPath $workflows) -or !(Test-Path -LiteralPath $activities)) {
        throw 'The latest after report has no complete converted catalogs. Inspect its report.'
    }
    Stop-DemoProcess $engineExe
    Stop-DemoProcess $studioExe
    $stores = Join-Path $demoRoot 'stores'
    New-Item -ItemType Directory -Force -Path $stores | Out-Null
    $store = Join-Path $stores "demo-$runId.db"
    Write-Host 'Starting Elsa 4 and importing the latest assessment ...'
    $engine = Start-DemoProcess $engineExe $engineFolder @(
        '--environment', 'Development', '--urls', 'http://localhost:5096',
        "--ConnectionStrings:Elsa=Data Source=$store",
        "--CShells:Shells:default:Features:JsonWorkflowReconciliation:Options:FolderPath=$workflows",
        "--CShells:Shells:default:Features:JsonActivityReconciliation:Options:FilePath=$activities"
    ) 'engine'
    Wait-DemoUrl 'http://localhost:5096/health/ready' $engine 'Elsa 4'
    Write-Host 'Starting Studio ...'
    $studio = Start-DemoProcess $studioExe $studioFolder @(
        '--environment', 'Development', '--urls', 'http://localhost:5087',
        '--Studio:BackendBaseUrl=http://localhost:5096'
    ) 'studio'
    Wait-DemoUrl 'http://localhost:5087/' $studio 'Studio'
    $url = 'http://localhost:5087/workflows/definitions?backend=default'
    $report = Get-Content -LiteralPath (Join-Path $state.After 'report.json') -Raw | ConvertFrom-Json
    $workflowCount = @(Get-ChildItem -LiteralPath $workflows -Filter '*.json' -File).Count
    Write-Host "Ready: $url" -ForegroundColor Green
    Write-Host 'Sign in: admin / Password123!'
    Write-Host "Latest assessment: $($report.summary.published) published sources; $workflowCount workflow rows."
    Write-Host 'Reusable activities are under Library > Activity definitions > All.'
    Write-Host 'The services stay running. To stop them: .\rehearse.ps1 stop'
    if (!$NoOpen) { Start-Process -FilePath $url }
}
elseif ($Action -eq 'Edit') { Open-Edits }
elseif ($Action -eq 'Stop') {
    Stop-DemoProcess $engineExe
    Stop-DemoProcess $studioExe
    Write-Host 'Stopped this demo checkout''s Elsa 4 and Studio.'
}
