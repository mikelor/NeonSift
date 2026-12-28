<#
.SYNOPSIS
    Builds the Windows installer (an MSI) for one architecture.

.DESCRIPTION
    Runs scripts/publish-app.ps1 unless the app folder is already there and -SkipPublish is
    given, then packs that folder with WiX (installer/NeonSift.Installer.wixproj; the WiX
    build tools come from NuGet as the project is restored). The result is
    artifacts\installer\NeonSift-<version>-<arm64|x64>.msi.

    The MSI installs for the person who runs it, with no administrator: files under
    %LOCALAPPDATA%\Programs\NeonSift and a Start menu shortcut. It is not signed, so Windows
    SmartScreen warns before it runs (design 6.4).

.PARAMETER Rid
    win-arm64 or win-x64. The machine's own by default.

.PARAMETER SkipPublish
    Use the folder already in artifacts\app\<rid>.

.EXAMPLE
    ./scripts/build-installer.ps1
#>
[CmdletBinding()]
param(
    [ValidateSet('win-arm64', 'win-x64')]
    [string] $Rid = "win-$([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())",
    [switch] $SkipPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root "artifacts\app\$Rid"
$out = Join-Path $root 'artifacts\installer'
$platform = $Rid.Substring(4)

if (-not $SkipPublish) {
    & (Join-Path $PSScriptRoot 'publish-app.ps1') -Rid $Rid
}
if (-not (Test-Path (Join-Path $app 'NeonSift.exe'))) { throw "$app has no NeonSift.exe. Run scripts/publish-app.ps1 first." }

# Start from nothing: a build over the intermediate files of an earlier one failed once,
# right after the set of files in the app folder had changed.
$obj = Join-Path $root 'installer\obj'
if (Test-Path $obj) { Remove-Item $obj -Recurse -Force }

dotnet build (Join-Path $root 'installer\NeonSift.Installer.wixproj') -c Release "-p:InstallerPlatform=$platform" "-p:AppFolder=$app" "-p:OutputPath=$out/"
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

$msi = Get-ChildItem $out -Filter "NeonSift-*-$platform.msi" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $msi) { throw 'No MSI was produced.' }
'{0}  {1:N1} MB' -f $msi.FullName, ($msi.Length / 1MB)
'SHA-256 {0}' -f (Get-FileHash $msi.FullName -Algorithm SHA256).Hash
