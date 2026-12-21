# Shared by install-cli.ps1 and install-mcp.ps1: packs a project and installs (or updates) it as a dotnet
# global tool. Returns whether the tools folder is on the PATH.
function Install-RepoTool([string]$PackageId, [string]$Command) {
    $repo = Split-Path $PSScriptRoot -Parent
    $artifacts = Join-Path $repo "artifacts"
    $project = Join-Path $repo "src\$PackageId\$PackageId.csproj"

    dotnet pack $project -c Release -o $artifacts --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed." }

    # Uninstall + install rather than update: an update with an unchanged version number keeps the old bits.
    if (dotnet tool list -g | Select-String -Pattern "^$([regex]::Escape($PackageId))\s" -Quiet) {
        dotnet tool uninstall -g $PackageId | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not remove the old $Command. Is it running? Close what uses it and try again." }
    }
    # NuGet caches packages by version: drop the cached copy so this build is the one installed.
    $cached = Join-Path $env:USERPROFILE ".nuget\packages\$($PackageId.ToLowerInvariant())"
    if (Test-Path $cached) { Remove-Item $cached -Recurse -Force }
    dotnet tool install -g $PackageId --add-source $artifacts --ignore-failed-sources | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool install failed." }

    $toolsDir = Join-Path $env:USERPROFILE ".dotnet\tools"
    $onPath = ([Environment]::GetEnvironmentVariable("PATH", "User") + ";" + [Environment]::GetEnvironmentVariable("PATH", "Machine")).Split(';') |
        Where-Object { $_ -and ($_.TrimEnd('\') -ieq $toolsDir) }
    if (-not $onPath) {
        Write-Host "$Command installed to $toolsDir, but that folder is not on your PATH."
        Write-Host "Add it (Settings > System > About > Advanced system settings > Environment Variables), then open a new terminal."
    }
    return [bool]$onPath
}
