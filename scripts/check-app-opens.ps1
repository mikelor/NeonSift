<#
.SYNOPSIS
    Starts the published native app and checks that its window opens and shows its engine.

.DESCRIPTION
    A build of the app can succeed and open no window: that happened in the trial when the
    compiled XAML was left out of the published folder. So this opens the real thing, on an
    empty data folder of its own, and reads the window the way a screen reader does:

      1. the window opens, and says "No photos yet", which it can only have from its engine;
      2. a second copy ends by itself and brings the first one's window back, and not that of a
         copy on another data folder;
      3. an engine that is ended is started again, and the window says so while it is;
      4. closing the window ends the app and its engine within 20 seconds, with no error in
         the app's log;
      5. with the engine missing, the window says why and offers "Try again".

    It needs a signed-in desktop to open a window on, which GitHub's Windows runners have. It
    stops only processes it started.

.PARAMETER Folder
    The folder made by scripts/publish-app.ps1 -Native. Default: the machine's own architecture.
#>
[CmdletBinding()]
param([string] $Folder)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Folder) {
    $Folder = Join-Path $root "artifacts\app-native\win-$([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())"
}
$exe = Join-Path $Folder 'NeonSift.exe'
if (-not (Test-Path $exe)) { throw "$exe is not there. Run scripts/publish-app.ps1 -Native first." }
if (Test-Path (Join-Path $Folder 'NeonSift.dll')) { throw 'The app was not compiled ahead of time: NeonSift.dll is beside it.' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

# As the window says it (EngineNotice.Restarting).
$restarting = 'The engine stopped and is being started again. Your catalog is safe; this takes a moment.'

$work = Join-Path ([System.IO.Path]::GetTempPath()) "neonsift-opens-$([Guid]::NewGuid().ToString('N'))"
$started = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()

function Start-App([string] $path, [string] $data) {
    $start = [System.Diagnostics.ProcessStartInfo]::new($path)
    $start.UseShellExecute = $false
    $start.Environment['Engine__DataDirectory'] = $data
    [void] $start.Environment.Remove('services__engine__http__0')
    $process = [System.Diagnostics.Process]::Start($start)
    $started.Add($process)
    $process
}

function Get-Words([System.Diagnostics.Process] $app) {
    $app.Refresh()
    if ($app.HasExited) { throw "The app ended with code $($app.ExitCode)." }
    if ($app.MainWindowHandle -eq 0) { return @() }
    try {
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        $all = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        @($all | Where-Object { -not $_.Current.IsOffscreen } | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
    }
    catch [System.Windows.Automation.ElementNotAvailableException] { @() }      # it changed while being read
}

function Wait-Words([System.Diagnostics.Process] $app, [string[]] $wanted, [int] $seconds = 60) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $words = Get-Words $app
        if (-not ($wanted | Where-Object { $words -notcontains $_ })) { return $watch.Elapsed.TotalSeconds }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    throw "The window did not say '$($wanted -join "' and '")' within $seconds s. It says: $($words -join ' | ')"
}

function Get-Engines([System.Diagnostics.Process] $app) {
    @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($app.Id) AND Name = 'NeonSift.Engine.exe'" | ForEach-Object { Get-Process -Id $_.ProcessId -ErrorAction Ignore })
}

function Get-Window([System.Diagnostics.Process] $app) {
    $app.Refresh()
    if ($app.HasExited) { throw "The app ended with code $($app.ExitCode)." }
    [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
}

function Close-App([System.Diagnostics.Process] $app) {
    $app.Refresh()
    if (-not $app.CloseMainWindow()) { throw 'The window could not be asked to close.' }
    if (-not $app.WaitForExit(20000)) { throw 'The app was still running 20 s after its window was closed.' }
    if ($app.ExitCode -ne 0) { throw "The app ended with code $($app.ExitCode)." }
}

function Assert-NoErrors([string] $data) {
    $log = Join-Path $data 'logs\app.log'
    $errors = if (Test-Path $log) { Select-String -Path $log -Pattern 'Z (Error|Critical) ' }
    if ($errors) { throw "The app's log has errors: $($errors.Line -join ' | ')" }
}

try {
    New-Item -ItemType Directory $work | Out-Null

    $data = Join-Path $work 'data'
    $app = Start-App $exe $data
    '1. Open, with an answering engine, after {0:N1} s' -f (Wait-Words $app 'No photos yet')

    $second = Start-App $exe $data
    if (-not $second.WaitForExit(15000)) { throw 'A second copy on the same data folder stayed open.' }
    if ($app.HasExited) { throw 'The second copy ended the first.' }

    # With a copy on another data folder in front, the first one's window is still the one meant.
    $other = Start-App $exe (Join-Path $work 'other')
    [void] (Wait-Words $other 'No photos yet')
    (Get-Window $app).SetWindowVisualState('Minimized')
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ((Get-Window $app).Current.WindowVisualState -ne 'Minimized') {
        if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'The window could not be minimized.' }
        Start-Sleep -Milliseconds 100
    }
    $second = Start-App $exe $data
    if (-not $second.WaitForExit(15000)) { throw 'A second copy on the same data folder stayed open.' }
    $watch.Restart()
    while ((Get-Window $app).Current.WindowVisualState -eq 'Minimized') {
        if ($watch.Elapsed.TotalSeconds -gt 5) { throw "A second copy did not bring back the window that is on its own data folder." }
        Start-Sleep -Milliseconds 100
    }
    Close-App $other
    '2. A second copy ended by itself and brought back the window on its data folder'

    $before = Get-Engines $app
    if ($before.Count -ne 1) { throw "The app has $($before.Count) engines." }
    $before[0].Kill()
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    [void] (Wait-Words $app $restarting 10)
    do { Start-Sleep -Milliseconds 200; $after = Get-Engines $app } until ($after.Count -eq 1 -or $watch.Elapsed.TotalSeconds -gt 30)
    if ($after.Count -ne 1) { throw 'The engine was not started again.' }
    while ((Get-Words $app) -contains $restarting) {
        if ($watch.Elapsed.TotalSeconds -gt 30) { throw 'The window still says that the engine is being started again.' }
        Start-Sleep -Milliseconds 150
    }
    [void] (Wait-Words $app 'No photos yet')
    '3. The engine was ended and is back after {0:N1} s' -f $watch.Elapsed.TotalSeconds

    $watch.Restart()
    Close-App $app
    if (-not $after[0].WaitForExit(2000)) { throw 'The engine outlived the app.' }
    Assert-NoErrors $data
    '4. Closed, and the engine with it, after {0:N1} s' -f $watch.Elapsed.TotalSeconds

    # The same app without its engine folder, which is what a damaged installation looks like.
    $broken = Join-Path $work 'app'
    New-Item -ItemType Directory $broken | Out-Null
    Get-ChildItem $Folder | Where-Object Name -ne 'engine' | Copy-Item -Destination $broken -Recurse
    $app = Start-App (Join-Path $broken 'NeonSift.exe') (Join-Path $work 'data2')
    [void] (Wait-Words $app 'NeonSift could not start', 'Try again')
    Close-App $app
    '5. Without its engine it says so and offers to try again'
}
finally {
    foreach ($process in $started) {
        if (-not $process.HasExited) { $process.Kill($true); [void] $process.WaitForExit(5000) }
    }
    Remove-Item $work -Recurse -Force -ErrorAction Ignore
}
