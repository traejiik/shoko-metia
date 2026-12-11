<#
.SYNOPSIS
    Builds the Metia plugin DLL and optionally runs tests or installs into a local Shoko Server plugins folder.
#>
[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",

    [switch]$Clean,

    [switch]$Test,

    [string]$InstallPath
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$pluginProject = Join-Path $repoRoot "src\Metia\Metia.csproj"
$testProject = Join-Path $repoRoot "tests\Metia.Tests\Metia.Tests.csproj"
$abstractionsProject = Join-Path $repoRoot "external\ShokoServer\Shoko.Abstractions\Shoko.Abstractions.csproj"

if (-not (Test-Path $abstractionsProject)) {
    throw "Missing Shoko.Abstractions submodule at '$abstractionsProject'. Run 'git submodule update --init --recursive' first."
}

if ($Clean) {
    foreach ($relativeDir in @("src\Metia\bin", "src\Metia\obj")) {
        $targetDir = Join-Path $repoRoot $relativeDir
        if (Test-Path $targetDir) {
            Remove-Item -Recurse -Force $targetDir
        }
    }
}

& dotnet build $pluginProject -c $Configuration
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$outputDir = Join-Path $repoRoot "src\Metia\bin\$Configuration\net10.0"
$dllPath = Join-Path $outputDir "Metia.dll"
if (-not (Test-Path $dllPath)) {
    throw "Expected plugin DLL was not produced at '$dllPath'."
}

$excludedAbstractions = Join-Path $outputDir "Shoko.Abstractions.dll"
if (Test-Path $excludedAbstractions) {
    throw "Unexpected 'Shoko.Abstractions.dll' found in plugin output '$outputDir'."
}

if ($Test) {
    & dotnet test $testProject -c $Configuration
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

Write-Output "Built plugin DLL: $dllPath"

if (-not [string]::IsNullOrWhiteSpace($InstallPath)) {
    if (-not (Test-Path $InstallPath)) {
        New-Item -ItemType Directory -Force -Path $InstallPath | Out-Null
    }

    $destinationPath = Join-Path $InstallPath "Metia.dll"
    Copy-Item -Path $dllPath -Destination $destinationPath -Force
    Write-Output "Installed plugin DLL to: $destinationPath"
}
