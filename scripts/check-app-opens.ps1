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
      7. every filter is in the toolbar without anything being opened, in a window of 1024 by
         768, and in a narrow window with a filter in use is there or under "More"; the arrow keys move between
         the filters and Tab leaves them in one press; a folder chosen in the tree is a
         filter in use there, a search with no model installed says
         that search is not ready, and "Show all photos" brings every photo back;
      8. the search model is offered over the photos, "Get it" goes to its card under
         Settings, Engine, where nothing has been downloaded, and Folders, Devices and About
         each show what they are for. Nothing is downloaded and no access is turned on;
      9. a photo kept twice is listed under "Identical files" with both of its places, each
         with "Show in Explorer", and the screen says that NeonSift deletes nothing.
     10. with more groups of identical files than one page holds, "Show more groups" brings
         the rest, each group once, and the keyboard is on the first of them.
     11. photos are selected with the keyboard: one, a stretch, all and none, with the count
         on screen and "selected" in each photo's name.
     12. Albums: with none it says so; an album is made, is refused a name that is taken, is
         given an open photo with "Add to album", opens with that photo, and is deleted in two
         steps that say the photo stays, which it does.
     13. a RAW and its JPEG are one photo that says so, and its details list both files.
     14. Map: it asks before anything is fetched, and says what is sent and to whom; after "Not
         now" the map is there without pictures, and says that these photos have no position. It
         is never turned on for OpenStreetMap's server, so nothing is asked of it.
     15. Photos on the map, without its pictures: one opens, three are a web around their place,
         and so are 23, with a stack for those without room that opens all of them in a strip
         under the map, where the first choice points a photo out and the second opens it. A photo that is closed goes back to what it was opened from.
     16. Around the map: a group is shown as the photo grid and back, an open photo leads to the
         map around it, also when the map was not opened before, and is still open in Photos
         afterwards, and the strip follows the map.
     17. The map's pictures, from a slow server of this check's own on this computer: none is asked
         for behind the grid, another screen or an open photo, and those still to come are asked
         for when the map is seen again.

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
# A name in $copies is copied, byte for byte, into a folder "Copies" beside it: an identical file.
# A name in $pairs is saved as a JPEG with a file of the same name ending .CR2 beside it, as a
# camera set to RAW+JPEG leaves them. The .CR2 holds no picture: a pair is of names.
# A name in $places is saved as a JPEG taken there: whole degrees north and east.
function Add-Photos([string] $data, [string] $photos, [string[]] $names, [string[]] $copies = @(), [string[]] $pairs = @(), [hashtable] $places = @{}) {
    Add-Type -AssemblyName System.Drawing
    New-Item -ItemType Directory $photos | Out-Null
    $shade = 40
    $wider = 0
    foreach ($name in $names) {
        # Each a little wider than the last, so that no two are the same file however many there are.
        $picture = [System.Drawing.Bitmap]::new(64 + $wider++, 48)
        $paint = [System.Drawing.Graphics]::FromImage($picture)
        $paint.Clear([System.Drawing.Color]::FromArgb($shade % 256, 255 - ($shade % 256), 128))
        $paint.Dispose()
        $picture.Save((Join-Path $photos $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $picture.Dispose()
        $shade += 60
    }

    foreach ($name in $pairs) {
        $picture = [System.Drawing.Bitmap]::new(64 + $wider++, 48)
        $picture.Save((Join-Path $photos "$name.jpg"), [System.Drawing.Imaging.ImageFormat]::Jpeg)
        $picture.Dispose()
        [System.IO.File]::WriteAllBytes((Join-Path $photos "$name.CR2"), [byte[]] (1..2048 | ForEach-Object { $_ % 251 }))
    }

    foreach ($name in $places.Keys) {
        $picture = [System.Drawing.Bitmap]::new(64 + $wider++, 48)
        # Latitude and longitude as EXIF has them: degrees, minutes and seconds, each over 1. An item of one's own is only to be had unmade.
        foreach ($part in @(1, 2, [byte[]] (78, 0)), @(2, 5, $places[$name][0]), @(3, 2, [byte[]] (69, 0)), @(4, 5, $places[$name][1])) {
            $item = [System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject([System.Drawing.Imaging.PropertyItem])
            $item.Id = $part[0]
            $item.Type = $part[1]
            $item.Value = if ($part[2] -is [byte[]]) { $part[2] } else { [byte[]] ($part[2], 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0) }
            $item.Len = $item.Value.Length
            $picture.SetPropertyItem($item)
        }

        $picture.Save((Join-Path $photos $name), [System.Drawing.Imaging.ImageFormat]::Jpeg)
        $picture.Dispose()
    }

    if ($copies) { New-Item -ItemType Directory (Join-Path $photos 'Copies') | Out-Null }
    foreach ($name in $copies) { Copy-Item (Join-Path $photos $name) (Join-Path $photos "Copies\$name") }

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
        if ($watch.Elapsed.TotalSeconds -gt 60) { throw "The engine cataloged $cataloged of $($names.Count + $copies.Count + $pairs.Count + $places.Count) photos in 60 s." }
    } until ($cataloged -eq $names.Count + $copies.Count + $pairs.Count + $places.Count)      # a pair is one photo

    # Cataloged is not yet hashed, and identical files are found by their hashes.
    if ($copies) {
        $watch.Restart()
        do {
            Start-Sleep -Milliseconds 300
            $groups = (Invoke-RestMethod "$address/api/v1/duplicates" -Headers $headers).totalGroups
            if ($watch.Elapsed.TotalSeconds -gt 60) { throw "The engine found $groups of $($copies.Count) groups of identical files in 60 s." }
        } until ($groups -eq $copies.Count)
    }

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

# A control of one kind by its name. A photo on the map has a tooltip that says the same, and that cannot be pressed.
function Find-Control([System.Diagnostics.Process] $app, [System.Windows.Automation.ControlType] $type, [string] $like) {
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    $typed = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $found = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $typed) | Where-Object { $_.Current.Name -like $like } | Select-Object -First 1
        if ($found) { return $found }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt 10)
    throw "The window has no $($type.ProgrammaticName) named like '$like'."
}

function Invoke-Button([System.Diagnostics.Process] $app, [string] $name) {
    (Find-Control $app ([System.Windows.Automation.ControlType]::Button) $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# The last place of a web on the map, when the group has more photos than there is room for.
function Open-Stack([System.Diagnostics.Process] $app, [int] $photos) {
    Invoke-Button $app "* more photos. Open all $photos photos."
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

# Chooses an entry of a menu or a list, which is selected and not pressed. While another screen is coming up
# the window can be read with the menu not in it, so it is looked for until it is there.
function Select-Named([System.Diagnostics.Process] $app, [string] $name) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        $app.Refresh()
        try {
            $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
            $all = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
            $found = $all | Where-Object { $_.Current.Name -eq $name -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::ListItem } | Select-Object -First 1
        }
        catch [System.Windows.Automation.ElementNotAvailableException] { $found = $null }     # it changed while being read
        if ($found) {
            $found.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            return
        }
        Start-Sleep -Milliseconds 150
    } while ($watch.Elapsed.TotalSeconds -lt 10)
    throw "The window has no entry named '$name'."
}

# Waits for something whose name only begins in a known way: a folder with its drive's name.
function Wait-Like([System.Diagnostics.Process] $app, [string] $like, [int] $seconds = 20) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not ((Get-Words $app) -like $like)) {
        if ($watch.Elapsed.TotalSeconds -gt $seconds) { throw "The window showed nothing like '$like' within $seconds s. It says: $((Get-Words $app) -join ' | ')" }
        Start-Sleep -Milliseconds 150
    }
}

Add-Type -Namespace NeonSiftCheck -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
public struct Rect { public int Left, Top, Right, Bottom; }
'@

# Asks for a size and says the one the window took: it has a smallest size of its own. Sizes
# are as the app counts them, before the screen's scaling: on a screen at 200% a window of
# 1024 by 768 is 2048 by 1536 of the screen's own dots.
function Set-Size([System.Diagnostics.Process] $app, [int] $width, [int] $height) {
    $app.Refresh()
    $scale = [NeonSiftCheck.Win]::GetDpiForWindow($app.MainWindowHandle) / 96.0
    [void] [NeonSiftCheck.Win]::MoveWindow($app.MainWindowHandle, 0, 0, [int] ($width * $scale), [int] ($height * $scale), $true)
    Start-Sleep -Milliseconds 800
    $rect = Get-Place $app
    "$([int] (($rect.Right - $rect.Left) / $scale)) by $([int] (($rect.Bottom - $rect.Top) / $scale))"
}

function Get-Place([System.Diagnostics.Process] $app) {
    $app.Refresh()
    $rect = [NeonSiftCheck.Win+Rect]::new()
    [void] [NeonSiftCheck.Win]::GetWindowRect($app.MainWindowHandle, [ref] $rect)
    $rect
}

function Get-Names([System.Diagnostics.Process] $app) {
    $app.Refresh()
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
    @($window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
}

# Every filter can be reached: in the toolbar, or under its "More" when the window is narrow.
# Says how many were under "More".
function Assert-Filters([System.Diagnostics.Process] $app, [string] $size) {
    # Each by its whole name, or its name and what it is set to: "Folders", the tree, is not "Folder".
    $filters = 'Taken', 'Drive', 'Folder', 'Camera', 'File type', 'Tag'
    $have = Get-Names $app
    $under = @($filters | Where-Object { $filter = $_; -not ($have | Where-Object { $_ -eq $filter -or $_ -like "${filter}: *" }) })
    if ($under) {
        $more = Find-Named $app 'More options*'
        $more.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 800
        $names = Get-Names $app
        $lost = @($under | Where-Object { $filter = $_; -not ($names | Where-Object { $_ -eq $filter -or $_ -like "${filter}: *" }) })
        if ($lost) { throw "At $size the filters '$($lost -join "', '")' are neither in the toolbar nor under More. The window has: $($names -join ' | ')" }
        (Find-Named $app 'Less*').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 500
    }
    $under.Count
}

function Get-Focused() {
    try { [System.Windows.Automation.AutomationElement]::FocusedElement.Current.Name } catch { '' }
}

# The arrow keys move between the filters and Tab leaves them in one press. Keys go to the
# window in front, so this says so, and tries nothing, when the window cannot be brought there.
function Test-FilterKeys([System.Diagnostics.Process] $app) {
    $app.Refresh()
    [void] [NeonSiftCheck.Win]::SetForegroundWindow($app.MainWindowHandle)
    Start-Sleep -Milliseconds 300
    if ([NeonSiftCheck.Win]::GetForegroundWindow() -ne $app.MainWindowHandle) { return 'the keys were not tried, as the window could not be brought to the front' }
    Add-Type -AssemblyName System.Windows.Forms
    (Find-Named $app 'Taken').SetFocus()
    Start-Sleep -Milliseconds 300
    foreach ($step in @('{RIGHT}', 'Drive'), @('{RIGHT}', 'Folder'), @('{LEFT}', 'Drive')) {
        [System.Windows.Forms.SendKeys]::SendWait($step[0])
        Start-Sleep -Milliseconds 300
        if ((Get-Focused) -ne $step[1]) { throw "After $($step[0]) among the filters the keyboard is on '$(Get-Focused)', not on '$($step[1])'." }
    }
    [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
    Start-Sleep -Milliseconds 300
    if ('Taken', 'Drive', 'Folder', 'Camera', 'File type', 'Tag' -contains (Get-Focused)) { throw "Tab among the filters went to another filter, '$(Get-Focused)': the toolbar is not one stop." }
    'the arrow keys move between them and Tab leaves them in one press'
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
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names))
    $was = Get-Place $app
    $wide = Set-Size $app 1024 768       # the size of CI's screen, where a button was once out of view
    [void] (Wait-Words $app 'Taken', 'Drive', 'Folder', 'Camera', 'File type')      # whole names: "Folders", the tree, is not "Folder"
    $keys = Test-FilterKeys $app
    [void] [NeonSiftCheck.Win]::MoveWindow($app.MainWindowHandle, $was.Left, $was.Top, $was.Right - $was.Left, $was.Bottom - $was.Top, $true)      # as it was, for what follows
    Start-Sleep -Milliseconds 800
    Wait-Like $app 'Seen (*'
    (Find-Named $app 'Seen (*').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Wait-Like $app 'Remove filter: *'
    # Narrow, with a filter in use, so that not every filter fits in the toolbar.
    $small = Set-Size $app 480 700
    $under = Assert-Filters $app $small
    if ($under -eq 0) { throw "At $small every filter was still in the toolbar, so what goes under More was not tried." }
    if (-not ((Get-Words $app) -like 'Remove filter: *')) { throw "At $small the filter in use was not in the toolbar." }
    [void] [NeonSiftCheck.Win]::MoveWindow($app.MainWindowHandle, $was.Left, $was.Top, $was.Right - $was.Left, $was.Bottom - $was.Top, $true)
    Start-Sleep -Milliseconds 800
    [void] (Wait-Words $app (@('Seen', '3 photos', 'Show all photos') + $names) -seconds 20)
    (Find-Named $app 'Search photos by describing them').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('a red door')
    [void] (Wait-Words $app 'Search is not ready' -seconds 20)
    Invoke-Named $app 'Show all photos'
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names) -seconds 20)
    if ((Get-Words $app) -like 'Remove filter: *') { throw '"Show all photos" left a filter in use.' }
    Close-App $app
    Assert-NoErrors $data
    "7. Every filter is in the toolbar at $wide, and at $small with a folder chosen, where $under went under More and were found there; $keys; a folder is one in use, search without a model says so, and all photos come back"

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

    # Identical files: one photo kept twice. The screen lists both places, says that nothing is
    # deleted, and goes back to the photos. "Show in Explorer" is found and not pressed: the
    # check opens no other program's window.
    $data = Join-Path $work 'data4'
    Add-Photos $data (Join-Path $work 'Twice') $names -copies 'second.png'
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', '4 photos', 'Identical files') + $names))
    Invoke-Named $app 'Identical files'
    Wait-Like $app '1 group of identical files. The 1 extra copy takes *'
    [void] (Wait-Words $app 'Back to the photos' -seconds 20)
    Wait-Like $app '2 identical files, * each'
    Wait-Like $app 'NeonSift never deletes or moves a file.*does not compare them byte by byte.'
    $shown = @(Get-Names $app | Where-Object { $_ -like 'Show second.png in Explorer, *' })
    if ($shown.Count -ne 2) { throw "The identical files' screen offers to show $($shown.Count) files of 2 in Explorer: $($shown -join ' | ')" }
    if (-not ($shown -like '*\Twice\Copies on *')) { throw "The copy's folder is not said: $($shown -join ' | ')" }
    if ((Get-Words $app) -contains 'first.png') { throw 'The photos behind the identical files can still be reached.' }
    # At the size of CI's screen as well: the screen is new, and a button out of view there has got past this check before.
    $was = Get-Place $app
    $wide = Set-Size $app 1024 768
    Wait-Like $app '2 identical files, * each'
    $shown = @(Get-Names $app | Where-Object { $_ -like 'Show second.png in Explorer, *' })
    if ($shown.Count -ne 2) { throw "At $wide the identical files' screen offers to show $($shown.Count) files of 2 in Explorer." }
    [void] (Wait-Words $app 'Back to the photos')
    [void] [NeonSiftCheck.Win]::MoveWindow($app.MainWindowHandle, $was.Left, $was.Top, $was.Right - $was.Left, $was.Bottom - $was.Top, $true)
    Start-Sleep -Milliseconds 800
    Invoke-Named $app 'Back to the photos'
    [void] (Wait-Words $app (@('All photos', '4 photos') + $names) -seconds 20)
    Close-App $app
    Assert-NoErrors $data
    "9. Identical files: both places a photo is kept are listed, each can be shown in Explorer, also at $wide; nothing is said to be deleted, and what is compared is said"

    # More groups than a page holds (50). "Show more groups" brings the rest; no group is
    # listed twice; and the keyboard, which was on a button that has gone, is on the first new
    # group, so that Escape still closes the screen.
    $data = Join-Path $work 'data5'
    $many = @(1..51 | ForEach-Object { "p$_.png" })
    Add-Photos $data (Join-Path $work 'Many') $many -copies $many
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '102 photos', 'Identical files')
    Invoke-Named $app 'Identical files'
    Wait-Like $app '51 groups of identical files. The 51 extra copies take *'
    Wait-Named $app 'Show more groups'
    $shown = @(Get-Names $app | Where-Object { $_ -like 'Show p*.png in Explorer, *' })
    if ($shown.Count -ne 100) { throw "The first page of identical files offers $($shown.Count) files, not the 100 of 50 groups." }
    $app.Refresh()
    [void] [NeonSiftCheck.Win]::SetForegroundWindow($app.MainWindowHandle)
    Start-Sleep -Milliseconds 300
    $front = [NeonSiftCheck.Win]::GetForegroundWindow() -eq $app.MainWindowHandle
    Invoke-Named $app 'Show more groups'
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 200
        try { $shown = @(Get-Names $app | Where-Object { $_ -like 'Show p*.png in Explorer, *' }) } catch { $shown = @() }      # the window changed while it was being read
        if ($watch.Elapsed.TotalSeconds -gt 20) { throw "After 'Show more groups' $($shown.Count) files of 102 are offered." }
    } until ($shown.Count -eq 102)
    Start-Sleep -Milliseconds 500
    if (@($shown | Select-Object -Unique).Count -ne 102) { throw 'A group of identical files is listed twice.' }
    if ((Get-Names $app) -contains 'Show more groups') { throw '"Show more groups" is still offered when every group is listed.' }
    # The keyboard is the window in front's, so it is tried only there, and the line says which.
    $keys = 'the keyboard was not tried, as the window could not be brought to the front'
    if ($front) {
        if ((Get-Focused) -notlike 'Show p*.png in Explorer, *') { throw "After 'Show more groups' the keyboard is on '$(Get-Focused)', not on a file of the first new group." }
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        [void] (Wait-Words $app 'All photos', '102 photos' -seconds 20)
        if ((Get-Focused) -ne 'Identical files') { throw "After Escape the keyboard is on '$(Get-Focused)', not on the button that opened the screen." }
        $keys = 'the keyboard is on the first of them, and Escape goes back to the photos'
    }
    Close-App $app
    Assert-NoErrors $data
    "10. More identical files than one page: 'Show more groups' lists all 51 groups, each once; $keys"

    # Selecting, with the keyboard: Space for one, Shift with an arrow for a stretch, Ctrl+A for
    # all, Escape for none. The count stays on screen and a selected photo says so in its name,
    # which is what a screen reader reads. Keys go to the window in front, so they are tried only there.
    $data = Join-Path $work 'data3'
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names))
    $app.Refresh()
    [void] [NeonSiftCheck.Win]::SetForegroundWindow($app.MainWindowHandle)
    Start-Sleep -Milliseconds 300
    $chose = 'selecting was not tried, as the window could not be brought to the front'
    if ([NeonSiftCheck.Win]::GetForegroundWindow() -eq $app.MainWindowHandle) {
        Add-Type -AssemblyName System.Windows.Forms
        function Send-Keys([string] $keys) { [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds 400 }
        function Get-Chosen { @(Get-Names $app | Where-Object { $_ -like '*.png, selected' }) }
        (Find-Named $app 'first.png').SetFocus()
        Start-Sleep -Milliseconds 300
        Send-Keys '{HOME}'
        Send-Keys ' '
        [void] (Wait-Words $app '1 selected', 'Select none' -seconds 10)
        if ((Get-Chosen).Count -ne 1) { throw "After Space 1 photo is selected, and $((Get-Chosen).Count) say so in their names." }
        Send-Keys '+{RIGHT}'
        [void] (Wait-Words $app '2 selected' -seconds 10)
        if ((Get-Chosen).Count -ne 2) { throw "After Shift+Right 2 photos are selected, and $((Get-Chosen).Count) say so in their names." }
        Send-Keys '^a'
        [void] (Wait-Words $app '3 selected' -seconds 10)
        if ((Get-Chosen).Count -ne 3) { throw "After Ctrl+A 3 photos are selected, and $((Get-Chosen).Count) say so in their names." }
        Send-Keys '{ESC}'
        Start-Sleep -Milliseconds 400
        if ((Get-Words $app) -like '* selected') { throw 'After Escape the window still says that photos are selected.' }
        if ((Get-Chosen).Count -ne 0) { throw 'After Escape a photo still says that it is selected.' }
        [void] (Wait-Words $app (@('All photos', '3 photos') + $names))      # and Escape did not leave the photos
        $chose = 'Space selects one, Shift+Right a second, Ctrl+A all three and Escape none, each said in the count and in each photo''s name'
    }
    Close-App $app
    Assert-NoErrors $data
    "11. Selecting: $chose"

    # Albums, by the buttons alone, so it is tried wherever the window is.
    $app = Start-App $exe $data
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names))
    Select-Named $app 'Albums'
    Wait-Named $app 'No albums yet', 'New album', 'Export albums and tags, or read them in from a file'
    Invoke-Named $app 'New album'
    Wait-Named $app 'Name', 'Make album', 'Cancel'
    (Find-Named $app 'Name').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Checked')
    Invoke-Named $app 'Make album'
    Wait-Named $app 'Checked, 0 photos', '1 album'
    Invoke-Named $app 'New album'
    Wait-Named $app 'Name', 'Make album'
    (Find-Named $app 'Name').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('checked')
    Invoke-Named $app 'Make album'
    Wait-Named $app 'There is already an album called “checked”. Choose another name.'
    Invoke-Named $app 'Cancel'
    Select-Named $app 'Photos'
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names) -seconds 20)
    Invoke-Named $app 'first.png'
    Wait-Named $app 'Close the photo', 'Add to album', 'Format: PNG'       # its details: until the photo is known the button is not offered
    Invoke-Named $app 'Add to album'
    Wait-Named $app 'Add 1 photo to an album', 'Checked, 0 photos', 'Add'
    Select-Named $app 'Checked, 0 photos'
    Invoke-Named $app 'Add'
    Wait-Named $app 'Added 1 photo to “Checked”.'
    Invoke-Named $app 'Close the photo'
    Select-Named $app 'Albums'
    Wait-Named $app 'Checked, 1 photo'
    Invoke-Named $app 'Checked, 1 photo'
    Wait-Named $app 'Back to the albums', 'This album', '1 photo', 'first.png'
    Invoke-Named $app 'Back to the albums'
    Wait-Named $app 'Checked, 1 photo', 'New album'
    Invoke-Named $app 'Checked, 1 photo'
    Wait-Named $app 'Back to the albums', 'This album'
    (Find-Named $app 'This album').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Wait-Named $app 'Rename', 'Delete album'
    Invoke-Named $app 'Delete album'
    Wait-Named $app 'Delete the album “Checked”?', 'Only the album is deleted. Its photo stays in your library, and its file stays where it is.', 'Cancel'
    Invoke-Named $app 'Delete album'
    Wait-Named $app 'No albums yet', 'The album “Checked” was deleted. Its photos are still in your library.'
    Select-Named $app 'Photos'
    [void] (Wait-Words $app (@('All photos', '3 photos') + $names) -seconds 20)
    Close-App $app
    Assert-NoErrors $data
    '12. Albums: one is made, a taken name is refused, an open photo is added and shown in it, and it is deleted in two steps with the photos still in the library'

    # A RAW and its JPEG: one photo that says so, and both files in its details, each with its own way to Explorer.
    $data = Join-Path $work 'pairs-data'
    Add-Photos $data (Join-Path $work 'pairs') @('alone.png') -pairs @('both')
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '2 photos')
    Wait-Named $app 'both.jpg, RAW and JPEG', 'alone.png'
    Invoke-Named $app 'both.jpg, RAW and JPEG'
    Wait-Named $app 'Close the photo', 'Show both.jpg in Explorer', 'Show both.CR2 in Explorer', 'Format: RAW+JPEG, 2 files'
    foreach ($file in 'both.jpg', 'both.CR2') {
        if (-not (Find-Named $app "Show $file in Explorer").Current.IsEnabled) { throw "Show in Explorer is not offered for $file, which is there." }
    }
    if ((Get-Names $app) -contains 'Show in Explorer') { throw 'A pair has a Show in Explorer that names no file, beside the two that do.' }
    Invoke-Named $app 'Close the photo'
    Invoke-Named $app 'alone.png'
    Wait-Named $app 'Close the photo', 'Show in Explorer'
    if ((Get-Names $app) -contains 'Show both.CR2 in Explorer') { throw 'A photo that is one file lists the files of the photo opened before it.' }
    Invoke-Named $app 'Close the photo'
    Close-App $app
    Assert-NoErrors $data
    '13. A RAW and its JPEG: one photo of two that says RAW and JPEG, its details list both files, each with its own Show in Explorer, and a photo that is one file has the one button'

    # The map asks first. Never answered with yes here: that would be requests to somebody else's server.
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '2 photos')
    Select-Named $app 'Map'
    Wait-Named $app 'Show your photos on a map?', 'Turn on the map', 'Not now', 'Map options', 'Zoom in', 'Zoom out'
    if (-not ((Get-Names $app) -like "The map's pictures come from OpenStreetMap's server*")) { throw 'The map asks to be turned on and does not say where its pictures come from.' }
    Invoke-Named $app 'Not now'
    Wait-Named $app "The map's pictures are off. Your photos are in their places.", 'None of these photos is on the map', '2 photos, none with a position.'
    Select-Named $app 'Photos'
    [void] (Wait-Words $app 'All photos', '2 photos' -seconds 20)
    Close-App $app
    Assert-NoErrors $data
    foreach ($left in 'map-turned-on.txt', 'map-tiles') {
        if (Test-Path (Join-Path $data $left)) { throw "The map was never turned on, and '$left' is in the data folder." }
    }
    '14. Map: it asks first and says what is sent and to whom, and after "Not now" is there without pictures, with nothing fetched'

    # Photos on the map, without its pictures: one opens, a few are a web around their place, and many one with a stack that opens the strip under the map.
    $data = Join-Path $work 'places-data'
    $places = @{ 'alone.jpg' = 20, 80 }
    1..3 | ForEach-Object { $places["few-$_.jpg"] = 45, 10 }
    1..23 | ForEach-Object { $places["many-$_.jpg"] = 10, 150 }
    Add-Photos $data (Join-Path $work 'places') @() -places $places
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '27 photos')
    [void] (Set-Size $app 1024 768)
    Select-Named $app 'Map'
    Wait-Named $app 'Not now', 'Turn on the map'
    Invoke-Named $app 'Not now'
    # What is offered over the screen takes the room a web needs, on a small screen.
    while ($offer = (Get-Names $app) -like 'Not now*' | Select-Object -First 1) {
        Invoke-Button $app $offer
        Start-Sleep -Milliseconds 500
    }

    Wait-Named $app '27 photos on the map.', '1 photo near 20.00° north, 80.00° east', '3 photos near 45.00° north, 10.00° east', '23 photos near 10.00° north, 150.00° east'
    Invoke-Button $app '1 photo near 20.00° north, 80.00° east'
    [void] (Wait-Words $app 'alone.jpg', 'Close the photo')
    Invoke-Named $app 'Close the photo'
    Wait-Named $app '3 photos near 45.00° north, 10.00° east'
    Invoke-Button $app '3 photos near 45.00° north, 10.00° east'
    Wait-Named $app 'few-1.jpg', 'few-2.jpg', 'few-3.jpg'
    Invoke-Button $app 'few-2.jpg'
    Wait-Named $app 'Close the photo'
    Invoke-Named $app 'Close the photo'
    Wait-Named $app 'few-1.jpg', 'few-2.jpg', 'few-3.jpg'
    Invoke-Button $app '23 photos near 10.00° north, 150.00° east'
    Open-Stack $app 23
    Wait-Named $app '23 photos here', 'Close the photos of this group'
    $typed = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $buttons = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle).FindAll([System.Windows.Automation.TreeScope]::Descendants, $typed)
    if ($buttons | Where-Object { $_.Current.Name -like 'few-*' }) { throw 'Another group was opened, and the web of the one before is still there.' }
    $photo = Find-Control $app ([System.Windows.Automation.ControlType]::ListItem) 'many-*.jpg'
    $photo.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    if ((Get-Names $app) -contains 'Close the photo') { throw 'The first choice of a photo in the strip opened it, and was to point it out.' }
    $photo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Named $app 'Close the photo'
    Invoke-Named $app 'Close the photo'
    Wait-Named $app '23 photos here'
    Invoke-Named $app 'Close the photos of this group'
    Start-Sleep -Milliseconds 500
    if ((Get-Names $app) -contains '23 photos here') { throw 'The strip was closed and is still there.' }
    Close-App $app
    Assert-NoErrors $data
    '15. Photos on the map: one opens, 3 are a web around their place, 23 one with a stack that opens the strip under the map, and a photo opened from either goes back to it'

    # From the map to the grid and back, from a photo to what is near it, and the strip that follows, which the next start still has.
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '27 photos')
    [void] (Set-Size $app 1024 768)
    Select-Named $app 'Map'
    Wait-Named $app 'Not now', 'Photos in view'
    Invoke-Named $app 'Not now'
    Wait-Named $app '27 photos on the map.', '3 photos near 45.00° north, 10.00° east'
    Invoke-Button $app '23 photos near 10.00° north, 150.00° east'
    Open-Stack $app 23
    Wait-Named $app '23 photos here', 'Show in a grid'
    Invoke-Button $app 'Show in a grid'
    Wait-Named $app 'Back to the map', 'Photos near 10.00° north, 150.00° east', '23 photos', 'many-1.jpg'
    if ((Get-Names $app) -contains 'alone.jpg') { throw 'The grid of a group has a photo that is not in it.' }
    Invoke-Button $app 'Back to the map'
    Wait-Named $app '23 photos here', '3 photos near 45.00° north, 10.00° east'
    (Find-Control $app ([System.Windows.Automation.ControlType]::Button) 'Photos in view').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-Button $app 'Close the photos of this group'
    Wait-Named $app '27 photos in view'
    Select-Named $app 'Photos'
    [void] (Wait-Words $app 'All photos', '27 photos')
    Invoke-Named $app 'many-1.jpg'
    Wait-Named $app 'Close the photo', 'Photos near here'
    Invoke-Button $app 'Photos near here'
    Wait-Named $app 'The ring is where many-1.jpg was taken.', '23 photos in view'
    Select-Named $app 'Photos'
    Wait-Named $app 'Close the photo', 'many-1.jpg'
    Close-App $app
    Assert-NoErrors $data
    $app = Start-App $exe $data
    [void] (Wait-Words $app 'All photos', '27 photos')
    [void] (Set-Size $app 1024 768)
    # The map has not been opened since the start: it is made on the way to the photo's place.
    Invoke-Named $app 'many-1.jpg'
    Wait-Named $app 'Close the photo', 'Photos near here'
    Invoke-Button $app 'Photos near here'
    Wait-Named $app 'The ring is where many-1.jpg was taken.', '23 photos in view', 'Close the photos in view'
    Select-Named $app 'Settings'
    Select-Named $app 'Photos'
    Wait-Named $app 'Close the photo', 'many-1.jpg'
    Close-App $app
    Assert-NoErrors $data
    '16. Around the map: a group is shown as the grid and back, an open photo leads to what is near it and is still open in Photos, and the strip follows the map, also at the next start, with the map first opened from a photo'

    # No picture of the map is asked for while something covers it. The map is turned on, for a server of this check's own on
    # this computer and no other, which takes a second for each picture: some are always still to come.
    Remove-Item (Join-Path $data 'map-strip-follows.txt')
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $server = "http://127.0.0.1:$($listener.LocalEndpoint.Port)/{z}/{x}/{y}.png"
    $asked = [hashtable]::Synchronized(@{ Count = 0 })
    $slow = Start-ThreadJob -ArgumentList $listener, $asked {
        param($listener, $asked)
        $picture = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==')
        $head = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nContent-Type: image/png`r`nContent-Length: $($picture.Length)`r`nConnection: close`r`n`r`n")
        while ($true) {
            try { $client = $listener.AcceptTcpClient() } catch { return }      # stopped
            try {
                $stream = $client.GetStream()
                $stream.ReadTimeout = 5000
                if ($stream.Read([byte[]]::new(4096), 0, 4096) -gt 0) {
                    $asked.Count++
                    Start-Sleep -Seconds 1
                    $stream.Write($head)
                    $stream.Write($picture)
                }
            }
            catch { }       # nobody waited for it any longer
            finally { $client.Dispose() }
        }
    }
    try {
        Set-Content (Join-Path $data 'map-server.txt') $server
        $app = Start-App $exe $data
        [void] (Wait-Words $app 'All photos', '27 photos')
        [void] (Set-Size $app 1024 768)
        Select-Named $app 'Map'
        Wait-Named $app 'Turn on the map', '27 photos on the map.'
        if (-not ((Get-Names $app) -like "The map's pictures come from the server you chose, 127.0.0.1:*")) { throw 'The map would be turned on for another server than this check''s own.' }
        Invoke-Named $app 'Turn on the map'
        Wait-Named $app '3 photos near 45.00° north, 10.00° east'

        function Assert-NoneAsked([string] $behind) {
            Start-Sleep -Seconds 3       # those that were on their way
            $before = $asked.Count
            Start-Sleep -Seconds 4
            if ($asked.Count -ne $before) { throw "$($asked.Count - $before) pictures of the map were asked for behind $behind." }
        }
        function Assert-Asked([string] $after) {
            $before = $asked.Count
            $clock = [System.Diagnostics.Stopwatch]::StartNew()
            while ($asked.Count -eq $before) {
                if ($clock.Elapsed.TotalSeconds -gt 15) { throw "No picture of the map was asked for $after, and some had not come." }
                Start-Sleep -Milliseconds 200
            }
        }

        Assert-Asked 'once the map was turned on'
        Invoke-Button $app '23 photos near 10.00° north, 150.00° east'
        Open-Stack $app 23
        Wait-Named $app '23 photos here', 'Show in a grid'
        Invoke-Button $app 'Zoom in'        # the whole world is four pictures, which could all have come by now
        Assert-Asked 'when the map was zoomed in'
        Invoke-Button $app 'Show in a grid'
        Wait-Named $app 'Back to the map', 'many-1.jpg'
        Assert-NoneAsked 'the grid'
        Select-Named $app 'Photos'
        Select-Named $app 'Map'
        Wait-Named $app 'Back to the map'
        Assert-NoneAsked 'the grid, which another screen was gone to from'
        Invoke-Button $app 'Back to the map'
        Assert-Asked 'when the grid was closed'
        Invoke-Button $app 'Zoom in'
        Assert-Asked 'when the map was zoomed in again'
        $photo = Find-Control $app ([System.Windows.Automation.ControlType]::ListItem) 'many-*.jpg'
        $photo.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()       # the first choice points it out
        Start-Sleep -Milliseconds 500
        $photo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Named $app 'Close the photo'
        Assert-NoneAsked 'an open photo'
        Invoke-Named $app 'Close the photo'
        Assert-Asked 'when the photo was closed'
        Close-App $app
        Assert-NoErrors $data
    }
    finally {
        $listener.Stop()
        $slow | Stop-Job -PassThru | Remove-Job -Force
    }
    '17. The map''s pictures: none is asked for behind the grid, another screen or an open photo, and those still to come are asked for when the map is seen again'
}
finally {
    foreach ($process in $started) {
        if (-not $process.HasExited) { $process.Kill($true); [void] $process.WaitForExit(5000) }
    }
    Remove-Item $work -Recurse -Force -ErrorAction Ignore
}
