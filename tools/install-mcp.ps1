# Packs the se2test-mcp server and installs (or updates) it as a dotnet global tool. It registers nothing: the
# command for that is printed at the end. Re-run after changing the server, with every client of it closed.
# Uninstall: dotnet tool uninstall -g SE2.TestFramework.Mcp
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot "install-tool.ps1")

if (Install-RepoTool "SE2.TestFramework.Mcp" "se2test-mcp") {
    Write-Host "se2test-mcp installed."
}
Write-Host "To use it in Claude Code, run this in your project's folder, in a new terminal:"
Write-Host "  claude mcp add se2 -- se2test-mcp"
Write-Host "game_launch finds the agent if that folder is this repo. Elsewhere, set the variable SE2TEST_AGENT_DIR to:"
Write-Host "  $(Join-Path (Split-Path $PSScriptRoot -Parent) 'src\SE2.TestFramework.Agent')"
