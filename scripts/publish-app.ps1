<#
.SYNOPSIS
    Builds the folder that is NeonSift for Windows: the app, with the native engine in its
    own "engine" folder beside it.

.DESCRIPTION
    Publishes the app (self-contained: it carries .NET and the Windows App SDK, so nothing has
    to be installed first) and the engine (Native AOT), puts the engine under engine\ in the
    app's folder, and says how large the result is. Run NeonSift.exe in that folder; copying
    the folder to another machine of the same architecture is the whole installation in v0.1
    (design 11).

    The embedding model is not part of the folder (it is too large and has its own license).
    The engine looks for it in %LOCALAPPDATA%\NeonSift\models; without it NeonSift still
    catalogs and browses, and the Engine screen says the model is missing.

.PARAMETER Rid
    win-arm64 or win-x64. The machine's own by default. Native AOT cannot cross-compile, so
    build each on a machine of that architecture (CI does).

.PARAMETER Output
    Where the folder goes. Default: artifacts\app\<rid>, or artifacts\app-native\<rid> with -Native.

.PARAMETER Native
    Publishes the native app that is being built (src\NeonSift.Windows, design 11.14) in place
    of the one that is installed today. Not for people yet: it has no screens for the photos.

.EXAMPLE
    ./scripts/publish-app.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('win-arm64', 'win-x64')]
    [string] $Rid = "win-$([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())",
    [string] $Output,
    [switch] $Native
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Output) { $Output = Join-Path $root "artifacts\$($Native ? 'app-native' : 'app')\$Rid" }
$Output = [System.IO.Path]::GetFullPath($Output)

# Only ever clear a folder this script made: one that is empty, or has NeonSift.exe in it.
if ((Test-Path $Output) -and (Get-ChildItem $Output -Force | Select-Object -First 1) -and -not (Test-Path (Join-Path $Output 'NeonSift.exe'))) {
    throw "$Output is not empty and is not a NeonSift folder. Choose another -Output."
}
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }

$engineOut = Join-Path $Output 'engine'

if ($Native) {
    dotnet publish (Join-Path $root 'src\NeonSift.Windows') -c Release -r $Rid -o $Output
}
else {
    dotnet publish (Join-Path $root 'src\NeonSift.Maui') -c Release -f net11.0-windows10.0.19041.0 -r $Rid --self-contained -o $Output
}
if ($LASTEXITCODE -ne 0) { throw 'Publishing the app failed.' }

dotnet publish (Join-Path $root 'src\NeonSift.Engine') -c Release -r $Rid -o $engineOut
if ($LASTEXITCODE -ne 0) { throw 'Publishing the engine failed.' }

# Debug symbols are for developers; they stay under artifacts\publish, not in the folder people run.
Get-ChildItem $Output -Recurse -Filter *.pdb | Remove-Item -Force

# The licenses travel with the app.
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $Output 'LICENSE.txt')
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $Output

# Windows ML (the runtime the engine carries) is Microsoft's, under its own terms; its
# license and its notices go where its files go.
$packages = ((dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', '').Trim()
$version = (Select-Xml -Path (Join-Path $root 'Directory.Packages.props') -XPath "//PackageVersion[@Include='Microsoft.Windows.AI.MachineLearning']").Node.Version
$windowsMl = Join-Path $packages "microsoft.windows.ai.machinelearning\$version"
foreach ($file in @{ 'license.txt' = 'WindowsML_LICENSE.txt'; 'ThirdPartyNotices.txt' = 'WindowsML_ThirdPartyNotices.txt' }.GetEnumerator()) {
    $from = Join-Path $windowsMl $file.Key
    if (-not (Test-Path $from)) { throw "Windows ML's $($file.Key) was not found at $from; the folder must not ship its runtime without it." }
    Copy-Item $from (Join-Path $Output $file.Value)
}

# NeonSift does not ship Qualcomm's NPU libraries (design decision 11.3): Windows installs
# them, and only after the person has accepted Qualcomm's license on the Engine screen.
$qualcomm = Get-ChildItem $Output -Recurse -File | Where-Object { $_.Name -like 'Qnn*' -or $_.Name -like '*qnn*.dll' -or $_.Name -eq 'Qualcomm_LICENSE.pdf' }
if ($qualcomm) { throw "Qualcomm's files must not be in the app folder: $($qualcomm.Name -join ', ')" }

if (-not (Test-Path (Join-Path $Output 'NeonSift.exe'))) { throw 'NeonSift.exe is missing from the published folder.' }
if (-not (Test-Path (Join-Path $engineOut 'NeonSift.Engine.exe'))) { throw 'The engine is missing from the published folder.' }

function Get-FolderSize([string] $path) {
    (Get-ChildItem $path -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
}

$engineSize = Get-FolderSize $engineOut
$total = Get-FolderSize $Output
'NeonSift for {0}: {1}' -f $Rid, $Output
'  app     {0,7:N1} MB' -f ($total - $engineSize)
'  engine  {0,7:N1} MB' -f $engineSize
'  total   {0,7:N1} MB in {1:N0} files' -f $total, (Get-ChildItem $Output -Recurse -File).Count
