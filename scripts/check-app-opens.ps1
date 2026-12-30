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
      5. with the engine missing, the window says why and offers "Try again";
      6. with photos in the catalog, the window lists them and their folder, a photo opens
         large with its details, and the app still ends when its window is closed. That last
         part failed once: with a screen reader attached and a photo opened, the app stayed
         running, unseen, after its window was gone;
      7. every filter is in the toolbar without anything being opened, a folder chosen in the
         tree is a filter in use there, a search with no model installed says
         that search is not ready, and "Show all photos" brings every photo back;
      8. the search model is offered over the photos, "Get it" goes to its card under
         Settings, Engine, where nothing has been downloaded, and Folders, Devices and About
         each show what they are for. Nothing is downloaded and no access is turned on.

    It needs a signed-in desktop to open a window on, which GitHub's Windows runners have. It
    stops only processes it started.

.PARAMETER Folder
    The folder made by scripts/publish-app.ps1. Default: the machine's own architecture.
#>
[CmdletBinding()]
param([string] $Folder)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Folder) {
    $Folder = Join-Path $root "artifacts\app\win-$([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())"
}
$exe = Join-Path $Folder 'NeonSift.exe'
if (-not (Test-Path $exe)) { throw "$exe is not there. Run scripts/publish-app.ps1 first." }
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

# Puts photos in a data folder the way a person does, by having the engine watch their folder,
# and returns when it has cataloged them. The engine is the published one, run without the app.
function Add-Photos([string] $data, [string] $photos, [string[]] $names) {
    Add-Type -AssemblyName System.Drawing
    New-Item -ItemType Directory $photos | Out-Null
    $shade = 40
    foreach ($name in $names) {
        $picture = [System.Drawing.Bitmap]::new(64, 48)
        $paint = [System.Drawing.Graphics]::FromImage($picture)
        $paint.Clear([System.Drawing.Color]::FromArgb($shade, 255 - $shade, 128))
        $paint.Dispose()
        $picture.Save((Join-Path $photos $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $picture.Dispose()
        $shade += 60
    }

    $token = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $Folder 'engine\NeonSift.Engine.exe'))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.Environment['ASPNETCORE_URLS'] = 'http://127.0.0.1:0'
    $start.Environment['Engine__Token'] = $token
    $start.Environment['Engine__DataDirectory'] = $data
    $start.Environment['Engine__StopWhenInputCloses'] = 'true'
    $engine = [System.Diagnostics.Process]::Start($start)
    $started.Add($engine)

    $address = $null
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not $address) {
        $line = $engine.StandardOutput.ReadLineAsync()
        if (-not $line.Wait([TimeSpan]::FromSeconds(60) - $watch.Elapsed) -or $null -eq $line.Result) { throw 'The engine did not say where it listens.' }
        if ($line.Result.StartsWith('NEONSIFT-LISTENING ')) { $address = $line.Result.Substring(19).Trim().TrimEnd('/') }
    }

    $headers = @{ Authorization = "Bearer $token" }
    [void] (Invoke-RestMethod "$address/api/v1/roots" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{ path = $photos } | ConvertTo-Json))
    $watch.Restart()
    do {
        Start-Sleep -Milliseconds 300
        $cataloged = @(Invoke-RestMethod "$address/api/v1/roots" -Headers $headers)[0].photos
        if ($watch.Elapsed.TotalSeconds -gt 60) { throw "The engine cataloged $cataloged of $($names.Count) photos in 60 s." }
    } until ($cataloged -eq $names.Count)

    $engine.StandardInput.Close()
    if (-not $engine.WaitForExit(20000)) { throw 'The engine that cataloged the photos did not stop.' }
}

function Invoke-Named([System.Diagnostics.Process] $app, [string] $name) {
    $app.Refresh()
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $named = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $named)
    if (-not $found) { throw "The window has nothing named '$name'." }
    $found.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Find-Named([System.Diagnostics.Process] $app, [string] $like) {
    $app.Refresh()
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $all = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $found = $all | Where-Object { $_.Current.Name -like $like } | Select-Object -First 1
    if (-not $found) { throw "The window has nothing named like '$like'." }
    $found
}

# Waits for something by its name, whether or not the window is tall enough to show it: on a
# small screen (CI's is 1024 by 768) what is lower on a long page is there and not in view.
function Wait-Named([System.Diagnostics.Process] $app, [string[]] $wanted, [int] $seconds = 20) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $app.Refresh()
        if ($app.HasExited) { throw "The app ended with code $($app.ExitCode)." }
        try {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            $have = @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
        }
        catch [System.Windows.Automation.ElementNotAvailableException] { $have = @() }     # it changed while being read
        if (-not ($wanted | Where-Object { $have -notcontains $_ })) { return }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    throw "The window has nothing named '$($wanted -join "' and '")' within $seconds s. It has: $($have -join ' | ')"
}

# Chooses an entry of a menu or a list, which is selected and not pressed.
function Select-Named([System.Diagnostics.Process] $app, [string] $name) {
    $app.Refresh()
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $all = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $found = $all | Where-Object { $_.Current.Name -eq $name -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::ListItem } | Select-Object -First 1
    if (-not $found) { throw "The window has no entry named '$name'." }
    $found.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

# Waits for something whose name only begins in a known way: a folder with its drive's name.
function Wait-Like([System.Diagnostics.Process] $app, [string] $like, [int] $seconds = 20) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not ((Get-Words $app) -like $like)) {
        if ($watch.Elapsed.TotalSeconds -gt $seconds) { throw "The window showed nothing like '$like' within $seconds s. It says: $((Get-Words $app) -join ' | ')" }
        Start-Sleep -Milliseconds 150
    }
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
    [void] (Wait-Words $app $restarting -seconds 10)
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

    $data = Join-Path $work 'data3'
    $names = 'first.png', 'second.png', 'third.png'
    Add-Photos $data (Join-Path $work 'Seen') $names
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names))
    Wait-Like $app 'Seen (*'        # with its drive's name, which differs by machine
    Invoke-Named $app 'second.png'
    [void] (Wait-Words $app 'second.png', 'Format: PNG', 'Show in Explorer', 'Close the photo' -seconds 20)
    if ((Get-Words $app) -contains 'first.png') { throw 'The photos behind the opened one can still be reached.' }
    Invoke-Named $app 'Close the photo'
    [void] (Wait-Words $app $names -seconds 20)
    Invoke-Named $app 'third.png'
    [void] (Wait-Words $app 'third.png', 'Close the photo' -seconds 20)
    Close-App $app
    Assert-NoErrors $data
    '6. With photos: lists them and their folder, opens one, and still ends when closed'

    # The check's data folder has no model, so filters must work and search must say why it cannot.
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', '3 photos', 'Taken', 'Drive', 'Folder', 'Camera', 'File type') + $names))
    Wait-Like $app 'Seen (*'
    (Find-Named $app 'Seen (*').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Wait-Like $app 'Remove filter: *'
    [void] (Wait-Words $app (@('Seen', '3 photos', 'Show all photos') + $names) -seconds 20)
    (Find-Named $app 'Search photos by describing them').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('a red door')
    [void] (Wait-Words $app 'Search is not ready' -seconds 20)
    Invoke-Named $app 'Show all photos'
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names) -seconds 20)
    if ((Get-Words $app) -like 'Remove filter: *') { throw '"Show all photos" left a filter in use.' }
    Close-App $app
    Assert-NoErrors $data
    '7. Every filter is in the toolbar, a folder is one in use, search without a model says so, and all photos come back'

    # Settings, read and not changed: the check downloads nothing and opens nothing to the network.
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', 'Search needs its model.', 'Get it') + $names))
    Invoke-Named $app 'Get it'
    Wait-Named $app 'Engine', 'Inference backend', 'Search model', 'Download the search model'
    Select-Named $app 'Folders'
    Wait-Named $app 'Scan for changes', 'Choose a folder…', '3 photos, connected'
    Select-Named $app 'Devices'
    Wait-Named $app 'Off. Nothing outside this computer can reach the library.', 'Turn on access from other devices', 'No devices are paired.'
    Select-Named $app 'About'
    Wait-Named $app 'NeonSift: Local Photo Library', "NeonSift's license", 'What NeonSift is built from', 'Find a package'
    (Find-Named $app 'Find a package').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('onnx runtime')
    Wait-Named $app '1 found.'      # the line itself may be below what the window shows
    Select-Named $app 'Photos'
    [void] (Wait-Words $app (@('All photos', '3 photos', 'Search needs its model.') + $names) -seconds 20)
    Close-App $app
    Assert-NoErrors $data
    '8. The model is offered, its card is where "Get it" goes, and Folders, Devices and About show what they are for'
}
finally {
    foreach ($process in $started) {
        if (-not $process.HasExited) { $process.Kill($true); [void] $process.WaitForExit(5000) }
    }
    Remove-Item $work -Recurse -Force -ErrorAction Ignore
}
