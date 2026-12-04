param([Parameter(Mandatory = $true)][string] $GameRoot)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $GameRoot 'Libs/Mono.Cecil.dll')
$files = @(
    'Plugins/LeaderboardCore.dll', 'Plugins/BSML.dll', 'Plugins/SiraUtil.dll',
    'Beat Saber_Data/Managed/IPA.Loader.dll', 'Beat Saber_Data/Managed/Newtonsoft.Json.dll',
    'Beat Saber_Data/Managed/UnityEngine.CoreModule.dll', 'Beat Saber_Data/Managed/Zenject.dll',
    'Beat Saber_Data/Managed/DataModels.dll', 'Beat Saber_Data/Managed/PlatformUserModel.dll'
)
foreach ($relativePath in $files) {
    $path = Join-Path $GameRoot $relativePath
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($path)
    try {
        $manifest = $null
        foreach ($resource in $assembly.MainModule.Resources) {
            if ($resource -is [Mono.Cecil.EmbeddedResource] -and $resource.Name -match 'manifest.*json$') {
                $manifest = [Text.Encoding]::UTF8.GetString($resource.GetResourceData()).TrimStart([char]0xFEFF) | ConvertFrom-Json
            }
        }
        [pscustomobject]@{
            File = $relativePath
            AssemblyVersion = $assembly.Name.Version.ToString()
            ManifestVersion = $manifest.version
            GameVersion = $manifest.gameVersion
            SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
            Contracts = @($assembly.MainModule.Types | Where-Object {
                $_.FullName -in @('LeaderboardCore.Models.CustomLeaderboard', 'LeaderboardCore.Managers.CustomLeaderboardManager',
                    'LeaderboardCore.Interfaces.INotifyLeaderboardSet', 'BeatmapKey', 'IPlatformUserModel', 'UserInfo')
            } | ForEach-Object { $_.Methods | ForEach-Object { $_.ToString() } })
        }
    }
    finally { $assembly.Dispose() }
}
