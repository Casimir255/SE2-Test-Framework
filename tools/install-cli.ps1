# Packs the se2test CLI and installs (or updates) it as a dotnet global tool, so `se2test` works in
# any cmd/PowerShell window. Re-run after changing the CLI. Uninstall: dotnet tool uninstall -g SE2.TestFramework.Cli
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "install-tool.ps1")

if (Install-RepoTool "SE2.TestFramework.Cli" "se2test") {
    Write-Host "se2test installed. Open a new terminal and run: se2test ping"
}

# The loader plugin too (see "One-time setup" in the README). It prints the line for Steam. Not a reason to fail: without
# the loader, se2test starts the game as before. While the game runs its DLL is locked, and the old one stays.
$agentDir = Join-Path (Split-Path $PSScriptRoot -Parent) "src\SE2.TestFramework.Agent"
& (Join-Path $env:USERPROFILE ".dotnet\tools\se2test.exe") setup --agent-dir $agentDir
if ($LASTEXITCODE -ne 0) { Write-Warning "The loader was not installed or updated. Run 'se2test setup' again later." }
exit 0
