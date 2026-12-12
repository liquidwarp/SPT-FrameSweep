param(
    [string]$SPTPath = 'D:\SPT\5.0 BE 48982-c8ab681-20261211',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$InstallMod,

    [switch]$Test,

    [switch]$PackageRelease
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath "$SPTPath\BepInEx\interop\Assembly-CSharp.dll" -PathType Leaf)) {
    throw "Missing BepInEx/interop/Assembly-CSharp.dll in '$SPTPath'."
}

$SPTPath = (Resolve-Path -LiteralPath $SPTPath).Path
$buildArgs = @(
    "$PSScriptRoot\FrameSweep.slnx"
    "-c", $Configuration
    "-p:SPTPath=$SPTPath"
    "-p:InstallMod=$($InstallMod.IsPresent)"
    "-p:PackageRelease=$($PackageRelease.IsPresent)"
    "-m:1"
    "-p:NuGetAudit=false"
    "-tl:off"
)
dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

if ($Test) {
    $clientAssembly = Join-Path $PSScriptRoot "bin\$Configuration\net10.0\Liquidwarp-FrameSweep.dll"
    pwsh -NoProfile -NonInteractive -File "$PSScriptRoot\Tests\Test-Native.ps1" -SPTPath $SPTPath -ClientAssembly $clientAssembly
    if ($LASTEXITCODE -ne 0) { throw "Test-Native.ps1 failed ($LASTEXITCODE)" }
}
