# Build -> copy to bin\Deploy -> launch Space Engineers 2 with the plugin.
# The game locks the DLL it loaded, so it always runs a deploy COPY and the build output stays writable.
#   run-game.ps1            build, deploy, launch
#   run-game.ps1 -NoLaunch  build + deploy only (then start the game yourself, e.g. from Steam)
#   run-game.ps1 -NoBuild   deploy + launch the last build
#   run-game.ps1 -DeployOnly  as -NoLaunch, for se2test when it starts the game through Steam and the loader
# Game folder: the retail Steam install - this machine's Game2Dir.local.props, else found through
# Steam by tools\find-game.ps1 (then remembered in Game2Dir.local.props).
# -World <save folder>: boot straight into that save (the game's own -start:<container id>).
# -Scenario <name>: boot straight into a content world, e.g. EmptyWorld (the game's -startContent:<name>).
# -Plugins "<a.dll>;<b.dll>": more plugins to load after the agent (the ones under test).
# -ModDirs "<dir>;<dir>": more folders to look for local mods in, for this run only (the game's
#   -globalProjectDirs:). The folders that hold the mod folders, without a backslash at the end.
# -CrashReports: let the game send Keen its diagnostic report on exit. Off by default: loading any
#   Harmony plugin logs a warning, and the game then uploads its recent logs every time it closes.
param([switch]$NoBuild, [switch]$NoLaunch, [string]$World, [string]$Scenario, [string]$Plugins, [string]$ModDirs, [switch]$CrashReports, [switch]$DeployOnly)
$ErrorActionPreference = "Stop"

$repo = $PSScriptRoot
$name = "SE2.TestFramework.Agent"
$deployDir = Join-Path $repo "bin\Deploy"
$deployed = Join-Path $deployDir "$name.dll"

$localProps = Join-Path $repo "Game2Dir.local.props"

function Resolve-GameDir {
    # 1. this machine's remembered path, 2. find it through Steam.
    if (Test-Path $localProps) {
        $m = [regex]::Match((Get-Content $localProps -Raw), '<Game2Dir>([^<]+)</Game2Dir>')
        if ($m.Success -and (Test-Path (Join-Path $m.Groups[1].Value "Game2.Simulation.dll"))) { return $m.Groups[1].Value }
    }
    $line = & (Join-Path $repo "tools\find-game.ps1") | Select-Object -First 1
    if ($line -notmatch '^Steam\|') { throw "$line" }
    $dir = ($line -split '\|')[1]
    $xml = "<Project><PropertyGroup><Game2Dir>$dir</Game2Dir></PropertyGroup></Project>"
    [IO.File]::WriteAllText($localProps, $xml, [Text.UTF8Encoding]::new($false))
    Write-Host "Found Space Engineers 2 at $dir (saved to Game2Dir.local.props)"
    return $dir
}

# A missing plugin makes the game show a message box and quit, so check first.
$pluginList = @($deployed)
foreach ($p in ($Plugins -split ";" | Where-Object { $_.Trim() })) {
    if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { throw "Plugin not found: $p" }
    $pluginList += (Resolve-Path -LiteralPath $p).ProviderPath
}
$pluginArg = "-plugins:" + ($pluginList -join ";")

$gameDir = Resolve-GameDir
$gameExe = Join-Path $gameDir "SpaceEngineers2.exe"

if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) {
    throw "Space Engineers 2 is running and has the deployed DLL locked. Close the game first."
}

if (-not $NoBuild) {
    dotnet build $repo -c Debug "-p:Game2Dir=$gameDir" --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Build failed." }
}

$built = Join-Path $repo "bin\Debug\$name.dll"
if (-not (Test-Path $built)) { throw "No build output at $built" }
New-Item -ItemType Directory -Force $deployDir | Out-Null
Copy-Item (Join-Path $repo "bin\Debug\*.dll") $deployDir -Force   # plugin + 0Harmony.dll
Copy-Item (Join-Path $repo "bin\Debug\*.pdb") $deployDir -Force -ErrorAction SilentlyContinue
Write-Host "Deployed: $deployed"
Write-Host "Plugin log: $env:APPDATA\SpaceEngineers2\TestAgent\"
Write-Host "Game log:   $env:APPDATA\SpaceEngineers2\Temp\Logs\"

if ($DeployOnly) { exit 0 }
if ($NoLaunch) {
    Write-Host "Not launching. Steam Launch Options alternative:  `"$pluginArg`""
    exit 0
}

Write-Host "Launching: $gameExe"
# Quote the argument: a path with spaces is otherwise split by the OS argument parser.
# Launching the exe directly is fine: the game asks Steam to relaunch it and -plugins: survives.
$argList = @("`"$pluginArg`"")
if (-not $CrashReports) { $argList += "-forceDisableCrashReporting" }
# -noAutosave (SaveCoreConfiguration ArgSwitch): no startup autosave, so a scenario is not copied into
# SaveGames on load, and nothing autosaves the world during the test. Manual saves still work.
if ($ModDirs) { $argList += "`"-globalProjectDirs:$ModDirs`"" }
if ($World) { $argList += "-noAutosave"; $argList += "`"-start:$World`"" }
elseif ($Scenario) { $argList += "-noAutosave"; $argList += "`"-startContent:$Scenario`"" }
Start-Process $gameExe -WorkingDirectory $gameDir -ArgumentList $argList
