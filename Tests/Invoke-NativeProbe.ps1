#Requires -Version 7.6
param(
    [string]$SPTPath,
    [switch]$PrepareOnly,
    [switch]$LiveOnly,
    [string]$GameplayBaselineDirectory,
    [string]$VersionMismatchDirectory
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot

if (-not $PSBoundParameters.ContainsKey('SPTPath')) {
    $SPTPath = dotnet msbuild "$project\Directory.Build.props" -getProperty:SPTPath
    if ($LASTEXITCODE -ne 0) { throw "Could not read SPTPath from MSBuild. $SPTPath" }
}
if (-not $SPTPath) { throw 'Pass -SPTPath or define SPTPath in SPT.5.0.local.props above the repository.' }

$source = (Resolve-Path -LiteralPath $SPTPath).Path
$buildDir = "$project\bin\Release\net10.0"
$archivePath = "$project\obj\probe-package.zip"

# Fingerprint the selected path and every input, including filenames so removals and
# renames select a fresh client. Profiles, game logs and unrelated plugins are excluded.
$inputs = @(
    'EscapeFromTarkov.exe','UnityPlayer.dll','GameAssembly.dll','baselib.dll','winhttp.dll','version.dll',
    'dstorage.dll','dstoragecore.dll','D3D12','doorstop_config.ini','dotnet'
    foreach ($name in 'il2cpp_data','Resources','Plugins','boot.config','app.info','globalgamemanagers',
        'globalgamemanagers.assets','level0','sharedassets0.assets','ScriptingAssemblies.json','RuntimeInitializeOnLoads.json') {
        "EscapeFromTarkov_Data\$name"
    }
    'BepInEx\core','BepInEx\interop','BepInEx\patchers','BepInEx\plugins\sptushonka','BepInEx\config\BepInEx.cfg'
)
. "$PSScriptRoot\ProbeInputs.ps1"

$sourceId = Get-ProbeFingerprint $source $source $inputs
$copy = "$project\obj\probe-48982-$sourceId"
$plugins = "$copy\BepInEx\plugins"
$dll = "$plugins\Liquidwarp-FrameSweep.dll"
$null = New-Item -ItemType Directory -Path $copy -Force
Write-Host "Disposable client: $copy"
function Invoke-Probe {
    # A relocated client can only supply its method addresses inside Unity.
    if ($LiveOnly) {
        & "$project\build.ps1" -SPTPath $source -PackageRelease
        $archivePath = (dotnet msbuild "$project\Directory.Build.props" -getProperty:ReleaseDir) + '.zip'
    } else {
        & "$project\build.ps1" -SPTPath $source -Test
    }
    Copy-ProbeInputs $source $copy $inputs $sourceId
    Expand-ProbePackage $archivePath $buildDir $plugins
    Write-Host 'PASS  release ZIP contains exactly the two freshly built plugin DLLs'

    $sdk = (dotnet --list-sdks | Select-Object -Last 1) -replace '^([^ ]+) \[([^\]]+)\]$', '$2\$1'
    $ref = (Get-Item "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem -LiteralPath $ref -Filter '*.dll' | ForEach-Object { "/reference:$($_.FullName)" })
    foreach ($name in 'BepInEx.Core','BepInEx.Unity.IL2CPP','0Harmony','Il2CppInterop.Runtime') { $refs += "/reference:$copy\BepInEx\core\$name.dll" }
    $refs += "/reference:$plugins\sptushonka\SPTushonka.Reflection.dll"
    foreach ($name in 'UnityEngine.CoreModule','UnityEngine','Il2Cppmscorlib','Assembly-CSharp','Assembly-CSharp-firstpass','Comfort','BSG.GameSettings') { $refs += "/reference:$copy\BepInEx\interop\$name.dll" }
    dotnet "$sdk\Roslyn\bincore\csc.dll" /nologo /nowarn:1701 /nullable:enable /nostdlib+ /target:library "/out:$plugins\NativeProbe.dll" @refs "/reference:$dll" "$PSScriptRoot\NativeProbe.cs" "$PSScriptRoot\FrameReplay.cs"
    if ($LASTEXITCODE) { throw 'Could not compile the native client probe' }
    if ($PrepareOnly) { return }

    if ($VersionMismatchDirectory) {
        foreach ($name in 'Liquidwarp-FrameSweep.Native.dll','Liquidwarp-FrameSweep.dll') {
            Copy-Item -LiteralPath (Join-Path $VersionMismatchDirectory $name) -Destination $plugins -Force
            try {
                Invoke-ProbeClient -ExpectVersionMismatch
                Write-Host "PASS  detected ABI version mismatch with $name"
            } finally {
                Expand-ProbePackage $archivePath $buildDir $plugins
            }
        }
    }
    if ($GameplayBaselineDirectory) {
        $names = 'Liquidwarp-FrameSweep.Native.dll','Liquidwarp-FrameSweep.dll'
        try {
            foreach ($name in $names) {
                Copy-Item -LiteralPath (Join-Path $GameplayBaselineDirectory $name) -Destination $plugins -Force
            }
            Invoke-ProbeClient -Baseline
            Copy-Item -LiteralPath "$copy/probe.txt" -Destination "$copy/probe-baseline.txt" -Force
        } finally {
            Expand-ProbePackage $archivePath $buildDir $plugins
        }
    }
    Write-Host 'FrameSweep installed before Harmony turn hooks'
    Invoke-ProbeClient
    Write-Host 'FrameSweep installed with Harmony turn hooks already active'
    Invoke-ProbeClient -HarmonyFirst
}

function Invoke-ProbeClient([switch]$ExpectVersionMismatch, [switch]$Baseline, [switch]$HarmonyFirst) {
    $report = "$copy\probe.txt"
    $startupLog = "$copy\tushonka.log"
    $loaderLog = "$copy\BepInEx\LogOutput.log"
    [IO.File]::WriteAllText($startupLog, '')
    [IO.File]::WriteAllText($loaderLog, '')
    [IO.File]::WriteAllText($report, '')
    [IO.File]::WriteAllText("$copy\unity.log", '')
    $arguments = @('-batchmode','-nographics','-framesweep-probe','-logFile','unity.log')
    if ($Baseline) { $arguments += '-framesweep-baseline' }
    if ($HarmonyFirst) { $arguments += '-framesweep-harmony-first' }
    if ($ExpectVersionMismatch) { $arguments += '-framesweep-expect-version-mismatch' }
    $client = Start-Process "$copy\EscapeFromTarkov.exe" -WorkingDirectory $copy -WindowStyle Hidden -PassThru -ArgumentList $arguments
    try {
        $deadline = [datetime]::UtcNow.AddMinutes(1)
        do {
            Start-Sleep -Milliseconds 300
            $result = [IO.File]::ReadAllText($report)
            if ($result -match 'COMPLETE|FAIL' -or $client.HasExited) { break }
        } while ([datetime]::UtcNow -lt $deadline)
        $result
        $failureMarkers = 'Native crash', 'Unhandled exception, the process is ending', 'During invoking native->managed trampoline'
        $runtimeErrors = Select-String -LiteralPath $loaderLog -Pattern $failureMarkers -SimpleMatch -Raw
        $unityLog = Get-Content -Raw -LiteralPath "$copy\unity.log"
        $playerError = $unityLog -match '(?m)^\s*(?:at\s+)?EFT\.Player\.\.ctor\s*\('
        if ($runtimeErrors -or $result -notmatch 'COMPLETE' -or $result -match 'FAIL') {
            Get-Content -LiteralPath $startupLog,$loaderLog,"$copy\unity.log" -Tail 18 -ErrorAction SilentlyContinue
            if ($runtimeErrors) {
                throw "BepInEx reported a runtime failure in $loaderLog`n$($runtimeErrors -join [Environment]::NewLine)"
            }
            throw "The native client probe did not complete (client exit code $($client.ExitCode))."
        }
        if ($playerError) { throw 'Unity reported a player fixture constructor exception. See unity.log.' }
        if ($ExpectVersionMismatch -and !(Select-String -LiteralPath $loaderLog -Pattern 'FrameSweep DLL version mismatch|EntryPointNotFoundException: Unable to find an entry point named ''Initialize'' in DLL' -Quiet)) {
            throw 'Missing FrameSweep DLL version mismatch diagnostic'
        }
    } finally {
        if (!$client.HasExited) { $client.Kill(); $client.WaitForExit() }
        $client.Dispose()
    }
}
# One run owns the mutable probe DLLs, config and logs in this cache.
$lock = [IO.File]::Open("$copy\probe.lock", 'OpenOrCreate', 'ReadWrite', 'None')
try { Invoke-Probe } finally { $lock.Dispose() }
