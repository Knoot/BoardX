[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('1.40.8', '1.44.1')]
    [string] $GameVersion,
    [string] $GameRoot = "X:/BSManager/BSInstances/$GameVersion",
    [string] $Resume
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$game = (Resolve-Path -LiteralPath $GameRoot).Path
python (Join-Path $PSScriptRoot 'boardx_image_validation.py') $GameVersion $game $repo $Resume
if ($LASTEXITCODE -ne 0) { throw "Image validation launcher exited with code $LASTEXITCODE." }
