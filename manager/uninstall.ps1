# dot hack No Sight: undoes setup.ps1 when the mod is uninstalled through Accessibility Mod Manager.
#  - If Reloaded-II was set to the copy in the game folder, the settings file from before (if there was
#    one) is put back; otherwise the settings file is removed, since it points at files being removed.
#  - If the mod was added to an existing Reloaded-II, it is removed from that Mods folder and switched
#    off for .hack//G.U. there. The hooks library is left, as other mods may use it.
param([string]$gameFolder, [string]$modFolder)
$ErrorActionPreference = 'Continue'

$local  = Join-Path $gameFolder 'Reloaded-II'
$cfgDir = Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$cfg    = Join-Path $cfgDir 'ReloadedII.json'

function Inside([string]$path, [string]$root) {
    if (-not $path) { return $false }
    try { return [IO.Path]::GetFullPath($path).StartsWith([IO.Path]::GetFullPath($root), [StringComparison]::OrdinalIgnoreCase) } catch { return $false }
}

$existing = $null
if (Test-Path $cfg) { try { $existing = Get-Content $cfg -Raw | ConvertFrom-Json } catch { $existing = $null } }

if ($existing -and (Inside $existing.LoaderPath64 $local)) {
    if (Test-Path "$cfg.nosight-backup") { Move-Item "$cfg.nosight-backup" $cfg -Force; Write-Output "Earlier Reloaded-II settings put back." }
    else { Remove-Item $cfg -Force; Write-Output "Reloaded-II settings for the game folder removed." }
} elseif ($existing -and $existing.ModConfigDirectory) {
    $dst = Join-Path $existing.ModConfigDirectory 'HackGU.Accessibility'
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
    $appCfg = Join-Path $existing.ApplicationConfigDirectory 'hackgu.exe\AppConfig.json'
    if (Test-Path $appCfg) {
        try {
            $app = Get-Content $appCfg -Raw | ConvertFrom-Json
            $app.EnabledMods = @($app.EnabledMods | Where-Object { $_ -ne 'HackGU.Accessibility' })
            [IO.File]::WriteAllText($appCfg, ($app | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))
        } catch { }
    }
    Write-Output "dot hack No Sight removed from the existing Reloaded-II."
}
exit 0
