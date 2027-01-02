#requires -Version 7
<#
.SYNOPSIS
    Writes, or checks, the inventory of everything NeonSift is built from and its licenses.

.DESCRIPTION
    Reads the packages the projects actually resolve (direct and transitive) from each
    project's project.assets.json, and each package's own .nuspec and license files from the
    NuGet package folder that file names. Nothing is fetched: it works offline once the
    solution and the Android app, which is not in the solution, have been restored
    (dotnet restore, then dotnet restore src/NeonSift.Maui).

    It writes two files from the same data:
      src/NeonSift.Presentation/Licenses/inventory.json   embedded in the app; the About page reads it
      THIRD-PARTY-NOTICES.md                    the part between the inventory markers

    What cannot be read from a package is said by hand in eng/licenses/config.json: which
    projects ship, which packages are only build tools, the names of licenses that come as a
    file, and what is carried inside a package (the .NET runtime, ONNX Runtime).

    A shipped package whose license cannot be identified, or whose text cannot be found,
    stops the script. So does a license identifier nobody has allowed yet.

.PARAMETER Check
    Write nothing; fail when the two files are not what would be written. CI runs this.

.EXAMPLE
    ./scripts/license-inventory.ps1
    ./scripts/license-inventory.ps1 -Check
#>
[CmdletBinding()]
param([switch]$Check)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path $PSScriptRoot -Parent
$licenses = Join-Path $root 'eng/licenses'
$config = Get-Content (Join-Path $licenses 'config.json') -Raw | ConvertFrom-Json
$inventoryPath = Join-Path $root 'src/NeonSift.Presentation/Licenses/inventory.json'
$noticesPath = Join-Path $root 'THIRD-PARTY-NOTICES.md'
$startMarker = '<!-- inventory:start (written by scripts/license-inventory.ps1; do not edit by hand) -->'
$endMarker = '<!-- inventory:end -->'

$problems = [System.Collections.Generic.List[string]]::new()

function Format-Text([string]$text) {
    # One form whatever the package used: no byte-order mark, LF, no trailing blanks.
    $lines = ($text -replace "^\uFEFF", '' -replace "`r`n?", "`n").Split("`n") | ForEach-Object { $_.TrimEnd() }
    return ($lines -join "`n").Trim("`n")
}

$texts = [ordered]@{}
function Add-Text([string]$text) {
    $clean = Format-Text $text
    $hash = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($clean))
    $key = [System.Convert]::ToHexStringLower($hash).Substring(0, 12)
    $script:texts[$key] = $clean
    return $key
}

function Get-StandardText([string]$id, [string]$copyright) {
    $path = Join-Path $licenses "$id.txt"
    if (-not (Test-Path $path)) { return $null }
    $text = Get-Content $path -Raw
    return $text.Replace('{copyright}', $copyright)
}

function Find-File([string]$folder, [string]$pattern) {
    Get-ChildItem $folder -File | Where-Object { $_.Name -match $pattern } | Sort-Object Name | Select-Object -First 1
}

function Get-NodeText($node, [string]$name) {
    $child = $node.ChildNodes | Where-Object { $_.LocalName -eq $name } | Select-Object -First 1
    if ($null -eq $child) { return $null }
    return $child.InnerText.Trim()
}

# ---- What each project resolves -------------------------------------------------------

$packages = @{}      # "Id/Version" -> record
foreach ($project in @($config.shipped) + @($config.buildOnly)) {
    $assetsPath = Join-Path $root "artifacts/obj/$project/project.assets.json"
    if (-not (Test-Path $assetsPath)) {
        throw "$project has not been restored ($assetsPath is missing). Run 'dotnet restore' first, and 'dotnet restore src/NeonSift.Maui' for the Android app."
    }

    $assets = Get-Content $assetsPath -Raw | ConvertFrom-Json -AsHashtable
    $folder = @($assets.packageFolders.Keys)[0]
    $ships = $config.shipped -contains $project

    if ($project -eq 'NeonSift.Maui' -and -not ($assets.targets.Keys | Where-Object { $_ -match '-android' })) {
        throw "The Android app's restore names no Android target, so its packages are unknown. Run 'dotnet restore src/NeonSift.Maui' first."
    }

    foreach ($key in $assets.libraries.Keys) {
        $library = $assets.libraries[$key]
        if ($library.type -ne 'package') { continue }
        if (-not $packages.ContainsKey($key)) {
            $packages[$key] = @{ Key = $key; Folder = (Join-Path $folder $library.path); Ships = $false; Windows = $false; Android = $false }
        }

        if ($ships) { $packages[$key].Ships = $true }
    }

    if ($ships) {
        foreach ($target in $assets.targets.Keys) {
            $android = ($target -split '/')[0] -match '-android'
            foreach ($key in $assets.targets[$target].Keys) {
                if ($packages.ContainsKey($key)) {
                    if ($android) { $packages[$key].Android = $true } else { $packages[$key].Windows = $true }
                }
            }
        }
    }
}

# ---- What each package says of itself --------------------------------------------------

$shipped = [System.Collections.Generic.List[object]]::new()
$buildOnly = [System.Collections.Generic.List[object]]::new()

foreach ($package in $packages.Values | Sort-Object { $_.Key.ToLowerInvariant() }) {
    $nuspecFile = Get-ChildItem $package.Folder -Filter *.nuspec -File | Select-Object -First 1
    if ($null -eq $nuspecFile) { throw "$($package.Key) has no .nuspec in $($package.Folder)." }
    $metadata = ([xml](Get-Content $nuspecFile.FullName -Raw)).package.ChildNodes | Where-Object { $_.LocalName -eq 'metadata' }

    $id = Get-NodeText $metadata 'id'
    $version = ($package.Key -split '/')[1]
    $authors = Get-NodeText $metadata 'authors'
    $copyright = Get-NodeText $metadata 'copyright'
    if (-not $copyright) { $copyright = "Copyright (c) $authors" }
    $licenseNode = $metadata.ChildNodes | Where-Object { $_.LocalName -eq 'license' } | Select-Object -First 1
    $licenseUrl = Get-NodeText $metadata 'licenseUrl'

    $kind = if ($licenseNode) { $licenseNode.GetAttribute('type') } elseif ($licenseUrl) { 'url' } else { 'none' }
    $stated = if ($licenseNode) { $licenseNode.InnerText.Trim() } else { $licenseUrl }

    if (-not $package.Ships -or $config.buildToolPackages -contains $id) {
        # Not part of what is installed: its name is enough.
        $name = switch ($kind) {
            'expression' { $stated }
            'file' { 'License file in the package' }
            'url' { $stated }
            default { 'Not stated by the package' }
        }
        $buildOnly.Add([ordered]@{ id = $id; version = $version; license = $name })
        continue
    }

    $override = $config.overrides | Where-Object { $_.id -eq $id } | Select-Object -First 1
    $license = $null
    $text = $null

    if ($override) {
        $license = $override.license
        $text = Get-Content (Join-Path $licenses $override.text) -Raw
    }
    elseif ($kind -eq 'expression') {
        $license = $stated
        $ids = $stated -split '\s+(?:AND|OR|WITH)\s+' | ForEach-Object { $_.Trim('(', ')', ' ') }
        foreach ($spdx in $ids) {
            if ($config.standardTexts -notcontains $spdx) {
                $problems.Add("$id $version is under '$spdx', which eng/licenses/config.json does not list in standardTexts. Read the license, add its text as eng/licenses/$spdx.txt and allow it there.")
            }
        }

        # The package's own copy has the real copyright line; the standard text is the fallback.
        $own = Find-File $package.Folder '^licen[sc]e(\.txt|\.md)?$'
        if ($own) {
            $text = Get-Content $own.FullName -Raw
        }
        else {
            $text = ($ids | ForEach-Object { Get-StandardText $_ $copyright } | Where-Object { $_ }) -join "`n`n----------------------------------------`n`n"
        }
    }
    elseif ($kind -eq 'file') {
        $named = $config.fileLicenseNames | Where-Object { $id -like $_.id } | Select-Object -First 1
        if (-not $named) {
            $problems.Add("$id $version brings its license as a file ($stated) and eng/licenses/config.json has no name for it under fileLicenseNames. Read the file and add one.")
        }
        else {
            $license = $named.license
        }

        $file = Join-Path $package.Folder $stated
        if (Test-Path $file) { $text = Get-Content $file -Raw }
    }
    else {
        $problems.Add("$id $version names its license only as '$stated'. Find what it is and add an entry under overrides in eng/licenses/config.json, with the text in eng/licenses.")
    }

    if (-not $text -and $license) {
        $problems.Add("$id ${version}: no license text was found in the package or in eng/licenses.")
    }

    $entry = [ordered]@{
        id         = $id
        version    = $version
        publisher  = $authors
        license    = $license
        projectUrl = Get-NodeText $metadata 'projectUrl'
        windows    = $package.Windows
        android    = $package.Android
        text       = if ($text) { Add-Text $text } else { $null }
        notices    = $null
    }

    # What the package itself is built from, where it says.
    $notices = Find-File $package.Folder '^(third-?party-?notices|notice)(\.txt|\.md)?$'
    if ($notices) { $entry.notices = Add-Text (Get-Content $notices.FullName -Raw) }

    $shipped.Add($entry)
}

# ---- What is carried inside something else ---------------------------------------------

$carried = [System.Collections.Generic.List[object]]::new()
foreach ($item in $config.carried) {
    $text = $null
    $from = $item.PSObject.Properties['fromPackage']
    if ($from) {
        # Said by hand for one version of the package that carries it: a new version is read again.
        $key = "$($from.Value.id)/$($from.Value.version)"
        if (-not $packages.ContainsKey($key)) {
            $problems.Add("'$($item.name)' is described for $key, which is no longer the version in use. Check what the new version carries and update eng/licenses/config.json.")
        }
    }

    # What is in the repository as files of somebody else's is exactly what was taken from them.
    if ($item.PSObject.Properties['files']) {
        foreach ($file in $item.files.PSObject.Properties) {
            $path = Join-Path $root $file.Name
            if (-not (Test-Path $path)) {
                $problems.Add("'$($item.name)': $($file.Name) is missing.")
            }
            elseif ((Get-FileHash $path -Algorithm SHA256).Hash -ne $file.Value) {
                $problems.Add("'$($item.name)': $($file.Name) is not the file eng/licenses/config.json has the hash of. A new version needs its version, source and hashes there; the file itself is never edited.")
            }
        }
    }

    if ($item.PSObject.Properties['licenseFile']) {
        $path = Join-Path $root $item.licenseFile
        if (Test-Path $path) { $text = Get-Content $path -Raw }
    }
    else {
        $text = Get-StandardText $item.standardText $item.copyright
        if (-not $text) { $problems.Add("'$($item.name)': eng/licenses/$($item.standardText).txt is missing.") }
    }

    $carried.Add([ordered]@{
        name       = $item.name
        version    = if ($item.PSObject.Properties['version']) { $item.version } else { $null }
        publisher  = $item.publisher
        license    = $item.license
        carriedBy  = $item.carriedBy
        projectUrl = $item.projectUrl
        text       = if ($text) { Add-Text $text } else { $null }
    })
}

foreach ($extra in $config.buildOnlyExtras) {
    $buildOnly.Add([ordered]@{ id = $extra.id; version = $extra.version; license = $extra.license })
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "::error::$_" }
    throw "The license inventory cannot be written: $($problems.Count) thing(s) above need a person to look."
}

# ---- The two files ---------------------------------------------------------------------

$sortedTexts = [ordered]@{}
foreach ($key in $texts.Keys | Sort-Object) { $sortedTexts[$key] = $texts[$key] }

$inventory = [ordered]@{
    packages  = @($shipped)
    carried   = @($carried)
    buildOnly = @($buildOnly | Sort-Object { $_.id.ToLowerInvariant() })
    texts     = $sortedTexts
}
$json = ($inventory | ConvertTo-Json -Depth 6) -replace "`r`n", "`n"

function Format-Cell([string]$value) { if ($value) { $value.Replace('|', '\|') } else { '' } }

$table = [System.Text.StringBuilder]::new()
function Add-Line([string]$line = '') { [void]$table.Append($line).Append("`n") }

Add-Line $startMarker
Add-Line
Add-Line 'This part is written by `scripts/license-inventory.ps1` from the packages the build'
Add-Line 'actually resolves, and CI fails when it is out of date. The app shows the same list,'
Add-Line 'with every license text, on its About page.'
Add-Line
Add-Line '### In the Windows app, its engine and the web host'
Add-Line
Add-Line '| Package | Version | Publisher | License |'
Add-Line '|---|---|---|---|'
foreach ($p in $shipped | Where-Object { $_.windows }) {
    Add-Line "| ``$($p.id)`` | $($p.version) | $(Format-Cell $p.publisher) | $(Format-Cell $p.license) |"
}
Add-Line
Add-Line '### Carried inside those'
Add-Line
Add-Line '| Software | Version | Publisher | License | Carried by |'
Add-Line '|---|---|---|---|---|'
foreach ($c in $carried) {
    Add-Line "| $($c.name) | $($c.version) | $(Format-Cell $c.publisher) | $(Format-Cell $c.license) | $(Format-Cell $c.carriedBy) |"
}
Add-Line
Add-Line '### In the Android app only'
Add-Line
Add-Line 'The Android app is built from source and is not among the downloads. It also uses the'
Add-Line 'packages above that are not specific to Windows.'
Add-Line
Add-Line '| Package | Version | Publisher | License |'
Add-Line '|---|---|---|---|'
foreach ($p in $shipped | Where-Object { $_.android -and -not $_.windows }) {
    Add-Line "| ``$($p.id)`` | $($p.version) | $(Format-Cell $p.publisher) | $(Format-Cell $p.license) |"
}
Add-Line
Add-Line '### Used to build and test only'
Add-Line
Add-Line 'None of these is part of what is installed.'
Add-Line
Add-Line '| Package | Version | License |'
Add-Line '|---|---|---|'
foreach ($b in $inventory.buildOnly) {
    Add-Line "| ``$($b.id)`` | $($b.version) | $(Format-Cell $b.license) |"
}
Add-Line
[void]$table.Append($endMarker)

$notices = (Get-Content $noticesPath -Raw) -replace "`r`n", "`n"
$start = $notices.IndexOf($startMarker)
$end = $notices.IndexOf($endMarker)
if ($start -lt 0 -or $end -lt $start) {
    throw "THIRD-PARTY-NOTICES.md has lost its inventory markers ($startMarker ... $endMarker)."
}
$newNotices = $notices.Substring(0, $start) + $table.ToString() + $notices.Substring($end + $endMarker.Length)

if ($Check) {
    $stale = [System.Collections.Generic.List[string]]::new()

    # Compared as data, so that how a version of PowerShell escapes a character does not matter.
    $current = if (Test-Path $inventoryPath) { Get-Content $inventoryPath -Raw | ConvertFrom-Json | ConvertTo-Json -Depth 6 -Compress } else { '' }
    $wanted = $json | ConvertFrom-Json | ConvertTo-Json -Depth 6 -Compress
    if ($current -cne $wanted) { $stale.Add('src/NeonSift.Presentation/Licenses/inventory.json') }
    if ($notices -cne $newNotices) { $stale.Add('THIRD-PARTY-NOTICES.md') }

    if ($stale.Count -gt 0) {
        $stale | ForEach-Object { Write-Host "::error::$_ is not what the packages in use give. Run scripts/license-inventory.ps1 and commit the result." }
        throw 'The license inventory is out of date.'
    }

    "The license inventory is up to date: $($shipped.Count) packages shipped, $($carried.Count) carried, $($inventory.buildOnly.Count) used to build and test."
    return
}

New-Item -ItemType Directory -Force (Split-Path $inventoryPath) | Out-Null
[System.IO.File]::WriteAllText($inventoryPath, $json + "`n", [System.Text.UTF8Encoding]::new($false))
[System.IO.File]::WriteAllText($noticesPath, $newNotices, [System.Text.UTF8Encoding]::new($false))
"Wrote $($shipped.Count) packages shipped, $($carried.Count) carried, $($inventory.buildOnly.Count) used to build and test, and $($texts.Count) license texts."
