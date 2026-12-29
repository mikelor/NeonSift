<#
.SYNOPSIS
    Makes the labeled set of photos that search quality is measured on (design 11.1).

.DESCRIPTION
    Downloads the COCO 2017 validation photos and their descriptions (1.07 GB, once; the files
    are checked against their SHA-256), and takes out the photos whose own license allows any
    use: Creative Commons Attribution and Attribution-ShareAlike, no known copyright
    restrictions, and works of the United States government. That is 1,279 of the 5,000.

    The folder gets the photos; two files for "measure-recall" in NeonSift.Benchmarks,
    labels.tsv (sentences, each written for one photo) and objects.tsv (the things to be seen
    in each photo, one of 80 words or short names; use it with --shared); and credits.tsv, which says where each photo came from and under which license. It is for
    measuring on this machine; nothing from it goes in the repository or in a release.

.PARAMETER Output
    Where the set goes. Default: artifacts\recall-set, which Git ignores.

.EXAMPLE
    ./scripts/fetch-recall-set.ps1
    $env:NEONSIFT_MODELS = "$PWD\models"
    dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-recall artifacts\recall-set --backend cpu
    dotnet run -c Release --project tests/NeonSift.Benchmarks -- measure-recall artifacts\recall-set --labels objects.tsv --shared
#>
[CmdletBinding()]
param([string] $Output)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $Output) { $Output = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\recall-set' }
$Output = [System.IO.Path]::GetFullPath($Output)
$download = Join-Path $Output 'download'
New-Item -ItemType Directory -Force $download | Out-Null

# The same files as http://images.cocodataset.org, over HTTPS.
$source = 'https://s3.amazonaws.com/images.cocodataset.org'
$files = @(
    @{ Path = 'zips/val2017.zip'; Sha256 = '4f7e2ccb2866ec5041993c9cf2a952bbed69647b115d0f74da7ce8f4bef82f05' }
    @{ Path = 'annotations/annotations_trainval2017.zip'; Sha256 = '113a836d90195ee1f884e704da6304dfaaecff1f023f49b6ca93c4aaae470268' }
)
foreach ($file in $files) {
    $file.Local = Join-Path $download (Split-Path $file.Path -Leaf)
    if (-not (Test-Path $file.Local)) {
        Write-Host "Downloading $($file.Path)"
        Invoke-WebRequest "$source/$($file.Path)" -OutFile "$($file.Local).part"
        Move-Item "$($file.Local).part" $file.Local
    }
    if ((Get-FileHash $file.Local -Algorithm SHA256).Hash -ne $file.Sha256) {
        throw "$($file.Local) is not the file this script was written for. Delete it and run this again."
    }
}

# COCO's license numbers: 4 is CC BY 2.0, 5 is CC BY-SA 2.0, 7 no known restrictions, 8 US government.
$allowed = 4, 5, 7, 8

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($files[1].Local)
try {
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('annotations/captions_val2017.json').Open())
    try { $coco = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('annotations/instances_val2017.json').Open())
    try { $instances = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
}
finally { $zip.Dispose() }

$licenses = @{}
foreach ($license in $coco.licenses) { $licenses[[int]$license.id] = $license.url }
$names = @{}
$credits = [System.Collections.Generic.List[string]]::new()
foreach ($image in $coco.images | Where-Object { $_.license -in $allowed } | Sort-Object id) {
    $names[[long]$image.id] = $image.file_name
    $credits.Add("$($image.file_name)`t$($licenses[[int]$image.license])`t$($image.flickr_url)")
}
$labels = foreach ($caption in $coco.annotations | Sort-Object image_id, id) {
    $name = $names[[long]$caption.image_id]
    if ($name) { "$name`t$(($caption.caption -replace '\s+', ' ').Trim())" }
}

$things = @{}
foreach ($category in $instances.categories) { $things[[int]$category.id] = $category.name }
$objects = foreach ($object in $instances.annotations) {
    $name = $names[[long]$object.image_id]
    if ($name) { "$name`t$($things[[int]$object.category_id])" }
}
$objects = $objects | Sort-Object -Unique

$zip = [System.IO.Compression.ZipFile]::OpenRead($files[0].Local)
try {
    foreach ($name in $names.Values) {
        $target = Join-Path $Output $name
        if (-not (Test-Path $target)) {
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("val2017/$name"), $target)
        }
    }
}
finally { $zip.Dispose() }

[System.IO.File]::WriteAllLines((Join-Path $Output 'labels.tsv'), [string[]]$labels)
[System.IO.File]::WriteAllLines((Join-Path $Output 'objects.tsv'), [string[]]$objects)
[System.IO.File]::WriteAllLines((Join-Path $Output 'credits.tsv'), $credits)
Write-Host "$($names.Count) photos and $(@($labels).Count) descriptions in $Output"
