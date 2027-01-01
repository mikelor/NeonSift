<#
.SYNOPSIS
  Opens the map trial with its stand-in engine, and stops the engine when the window closes.
.PARAMETER Tiles
  osm asks OpenStreetMap, at most 300 times; fake draws its own; off is a map nobody has turned on.
.PARAMETER Pictures
  A folder of JPEGs to put at the made-up places. They are only read.
#>
param([ValidateSet('osm', 'fake', 'off')][string]$Tiles = 'osm', [string]$Pictures = "$PSScriptRoot\..\..\artifacts\recall-set")
$ErrorActionPreference = 'Stop'
$out = [IO.Path]::GetFullPath("$PSScriptRoot\..\..\artifacts\map-spike")
if (-not (Test-Path "$out\app\MapSpikeApp.exe") -or -not (Test-Path "$out\server\MapSpikeServer.exe")) {
    dotnet publish "$PSScriptRoot\Server" -c Release -o "$out\server" --use-current-runtime
    if ($LASTEXITCODE) { throw 'The server was not published.' }
    dotnet publish "$PSScriptRoot\App" -c Release -o "$out\app"
    if ($LASTEXITCODE) { throw 'The app was not published.' }
}
$arguments = @('--tiles', $Tiles, '--keep', "`"$out\osm-tiles`"")
if (Test-Path $Pictures) { $arguments += '--pictures', "`"$([IO.Path]::GetFullPath($Pictures))`"" }
$server = Start-Process "$out\server\MapSpikeServer.exe" $arguments -PassThru -WindowStyle Hidden
try { Start-Process "$out\app\MapSpikeApp.exe" -Wait } finally { Stop-Process -Id $server.Id -ErrorAction SilentlyContinue }
