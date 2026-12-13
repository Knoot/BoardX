[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('1.40.8', '1.44.1')]
    [string] $GameVersion,

    [string] $GameRoot = $env:BOARDX_GAME_ROOT
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/BoardX'
dotnet build $project -c Release "-p:GameVersion=$GameVersion" "-p:GameRoot=$GameRoot"
if ($LASTEXITCODE -ne 0) { throw "BoardX build failed for Beat Saber $GameVersion." }

$build = Join-Path $project "bin/$GameVersion/Release/netstandard2.1"
$manifestPath = Join-Path $project "obj/$GameVersion/Release/netstandard2.1/manifest.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($manifest.gameVersion -ne $GameVersion) { throw "Incorrect target in $manifestPath." }

$files = [ordered]@{
    'Plugins/BoardX.dll' = Join-Path $build 'BoardX.dll'
    'Libs/BoardX.Core.dll' = Join-Path $build 'BoardX.Core.dll'
}
foreach ($source in $files.Values) {
    if ([Reflection.AssemblyName]::GetAssemblyName($source).Version.ToString(3) -ne $manifest.version) {
        throw "Unexpected BoardX version in $source."
    }
}
$files['THIRD_PARTY_NOTICES.md'] = Join-Path $repo 'THIRD_PARTY_NOTICES.md'
$files['licenses/SkiaSharp.txt'] = Join-Path $repo 'licenses/SkiaSharp.txt'
$files['licenses/Skia.txt'] = Join-Path $repo 'licenses/Skia.txt'

Add-Type -AssemblyName System.IO.Compression.FileSystem
$folder = New-Item -ItemType Directory -Path (Join-Path $repo '.local/packages') -Force
$zip = Join-Path $folder.FullName "BoardX-$($manifest.version)-$GameVersion.zip"
$stream = [IO.File]::Open($zip, [IO.FileMode]::Create)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files.GetEnumerator()) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.Value, $file.Key) | Out-Null
        }
    }
    finally { $archive.Dispose() }
}
finally { $stream.Dispose() }
Get-Item -LiteralPath $zip
