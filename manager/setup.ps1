# dot hack No Sight: points Reloaded-II at this game so the mod loads when the game starts from Steam.
# Run by Accessibility Mod Manager after the files are copied (and on updates).
#
# The ASI loader (dinput8.dll) starts Reloaded.Mod.Loader.Bootstrapper.asi, which reads
# %APPDATA%\Reloaded-Mod-Loader-II\ReloadedII.json to find the Reloaded-II loader, mods and game settings.
#  - No working Reloaded-II on this computer: that file is written to use the copy in the game folder
#    (any old file is kept as ReloadedII.json.nosight-backup).
#  - A working Reloaded-II already set up for other games: it is left as it is. The mod and the hooks
#    library are copied into its Mods folder and switched on for .hack//G.U. there.
param([string]$gameFolder, [string]$modFolder)
$ErrorActionPreference = 'Stop'

$local   = Join-Path $gameFolder 'Reloaded-II'
$cfgDir  = Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$cfg     = Join-Path $cfgDir 'ReloadedII.json'
$exe     = Join-Path $gameFolder 'hackGU.exe'
$modIds  = @('reloaded.sharedlib.hooks', 'HackGU.Accessibility')

function Inside([string]$path, [string]$root) {
    if (-not $path) { return $false }
    try { return [IO.Path]::GetFullPath($path).StartsWith([IO.Path]::GetFullPath($root), [StringComparison]::OrdinalIgnoreCase) } catch { return $false }
}

$useLocal = $true
$existing = $null
if (Test-Path $cfg) {
    try { $existing = Get-Content $cfg -Raw | ConvertFrom-Json } catch { $existing = $null }
    if ($existing -and $existing.LoaderPath64 -and (Test-Path $existing.LoaderPath64) -and
        $existing.ModConfigDirectory -and (Test-Path $existing.ModConfigDirectory) -and
        $existing.ApplicationConfigDirectory -and -not (Inside $existing.LoaderPath64 $local)) {
        $useLocal = $false
    }
}

if ($useLocal) {
    New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
    if ((Test-Path $cfg) -and -not (Inside $existing.LoaderPath64 $local)) { Copy-Item $cfg "$cfg.nosight-backup" -Force }
    $j = [ordered]@{
        LoaderPath32               = ''
        LoaderPath64               = (Join-Path $local 'Loader\X64\Reloaded.Mod.Loader.dll')
        LauncherPath               = ''
        Bootstrapper32Path         = ''
        Bootstrapper64Path         = (Join-Path $local 'Loader\X64\Bootstrapper\Reloaded.Mod.Loader.Bootstrapper.dll')
        ApplicationConfigDirectory = (Join-Path $local 'Apps')
        ModConfigDirectory         = (Join-Path $local 'Mods')
        PluginConfigDirectory      = (Join-Path $local 'Plugins')
        MiscConfigDirectory        = (Join-Path $local 'Misc')
        EnabledPlugins             = @()
        ShowConsole                = $false
    }
    [IO.File]::WriteAllText($cfg, ($j | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))
    $appsDir = Join-Path $local 'Apps'
    Write-Output "Reloaded-II set to the copy in the game folder."
} else {
    $mods = $existing.ModConfigDirectory
    foreach ($id in $modIds) {
        $src = Join-Path $local "Mods\$id"
        $dst = Join-Path $mods $id
        if ($id -eq 'reloaded.sharedlib.hooks' -and (Test-Path $dst)) { continue }   # keep theirs
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        Copy-Item -Path (Join-Path $src '*') -Destination $dst -Recurse -Force
    }
    $appsDir = $existing.ApplicationConfigDirectory
    Write-Output "Existing Reloaded-II kept; the mod was added to $mods."
}

$appDir = Join-Path $appsDir 'hackgu.exe'
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
$appCfg = Join-Path $appDir 'AppConfig.json'
$enabled = New-Object System.Collections.ArrayList
$app = $null
if (Test-Path $appCfg) { try { $app = Get-Content $appCfg -Raw | ConvertFrom-Json } catch { $app = $null } }
if ($app -and $app.EnabledMods) { foreach ($m in $app.EnabledMods) { [void]$enabled.Add([string]$m) } }
foreach ($id in $modIds) { if (-not $enabled.Contains($id)) { [void]$enabled.Add($id) } }
$out = [ordered]@{
    AppId            = 'hackgu.exe'
    AppName          = '.hack//G.U. Last Recode'
    AppLocation      = $exe
    AppArguments     = ''
    AppIcon          = ''
    AutoInject       = $false
    EnabledMods      = @($enabled)
    WorkingDirectory = $gameFolder
    PluginData       = @{}
}
[IO.File]::WriteAllText($appCfg, ($out | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))
Write-Output "dot hack No Sight is switched on for .hack//G.U. Last Recode."
exit 0
