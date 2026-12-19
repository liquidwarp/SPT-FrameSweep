param(
    [string]$SPTPath,

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [switch]$InstallMod,

    [switch]$Test,

    [switch]$PackageRelease,

    [switch]$FormatCpp
)

$ErrorActionPreference = 'Stop'

if ($Test -or $FormatCpp) {
    function Find-ClangTool([string]$Name) {
        $tool = Get-Command "$Name.exe" -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($tool) { return $tool.Source }
        $tool = Get-Item "$HOME\.vscode\extensions\ms-vscode.cpptools-*\LLVM\bin\$Name.exe" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($tool) { return $tool.FullName }
        throw "Missing $Name. Add LLVM to PATH or install the VS Code C/C++ extension."
    }

    $format = Find-ClangTool clang-format
    $sources = @(Get-Item "$PSScriptRoot\Native\*.cpp", "$PSScriptRoot\Tests\*.cpp")
    $files = @($sources.FullName) + (Get-Item "$PSScriptRoot\Native\*.h").FullName
    if ($FormatCpp) {
        & $format -i @files
        if ($LASTEXITCODE) { throw 'clang-format failed.' }
        if (-not ($Test -or $InstallMod -or $PackageRelease)) { return }
    }
    if ($Test) {
        $tidy = Find-ClangTool clang-tidy
        & $format --dry-run --Werror @files
        if ($LASTEXITCODE) { throw 'C++ formatting differs. Run .\build.ps1 -FormatCpp.' }
        & $tidy --quiet $sources.FullName '--' --driver-mode=cl /std:c++17 /MT /W4
        if ($LASTEXITCODE) { throw 'clang-tidy failed.' }
        'PASS  clang-format and clang-tidy'
    }
}

if (-not $PSBoundParameters.ContainsKey('SPTPath')) {
    $SPTPath = dotnet msbuild "$PSScriptRoot\Directory.Build.props" -getProperty:SPTPath
    if ($LASTEXITCODE -ne 0) { throw "Could not read SPTPath from MSBuild. $SPTPath" }
}
if (-not $SPTPath) { throw 'Pass -SPTPath or define SPTPath in SPT.5.0.local.props above the repository.' }

if (-not (Test-Path -LiteralPath "$SPTPath\BepInEx\interop\Assembly-CSharp.dll" -PathType Leaf)) {
    throw "Missing BepInEx/interop/Assembly-CSharp.dll in '$SPTPath'."
}

$SPTPath = (Resolve-Path -LiteralPath $SPTPath).Path
$buildArgs = @(
    "$PSScriptRoot\FrameSweep.slnx"
    "-c", $Configuration
    "-p:SPTPath=$SPTPath"
    "-p:InstallMod=$($InstallMod.IsPresent)"
    "-p:PackageRelease=$($PackageRelease -or $Test)"
    "-p:TestCpp=$($Test.IsPresent)"
    "-m:1"
    "-p:NuGetAudit=false"
    "-tl:off"
)
if ($Test -and !$PackageRelease) {
    # Use the release targets without cleaning or overwriting a published build.
    $buildArgs += "-p:ReleaseDir=$PSScriptRoot\obj\probe-package"
}
dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

if ($Test) {
    . "$PSScriptRoot\Tests\ProbeInputs.ps1"
    $releaseDir = if ($PackageRelease) {
        dotnet msbuild "$PSScriptRoot\Directory.Build.props" -getProperty:ReleaseDir
    } else { "$PSScriptRoot\obj\probe-package" }
    $testDir = "$PSScriptRoot\obj\$Configuration\package-test"
    $null = New-Item -ItemType Directory -Path $testDir -Force
    Expand-ProbePackage "$releaseDir.zip" "$PSScriptRoot\bin\$Configuration\net10.0" $testDir
    Write-Host 'PASS  release ZIP contains exactly the two freshly built plugin DLLs'
    $clientAssembly = Join-Path $testDir "Liquidwarp-FrameSweep.dll"
    pwsh -NoProfile -NonInteractive -File "$PSScriptRoot\Tests\Test-Native.ps1" -SPTPath $SPTPath -ClientAssembly $clientAssembly
    if ($LASTEXITCODE -ne 0) { throw "Test-Native.ps1 failed ($LASTEXITCODE)" }
}
