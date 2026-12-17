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
$dll = "$project\bin\Release\net10.0\Liquidwarp-FrameSweep.dll"
# A relocated client can only supply its method addresses inside Unity.
& "$project\build.ps1" -SPTPath $source -Test:(-not $LiveOnly)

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
function Get-ProbeFingerprint([string]$sourcePath, [string]$root, [string[]]$relativePaths) {
    $hash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
    try {
        $hash.AppendData([Text.Encoding]::UTF8.GetBytes($sourcePath + [char]0))
        foreach ($relative in $relativePaths) {
            $item = Get-Item -LiteralPath (Join-Path $root $relative)
            $files = if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -File -Recurse -Force | Sort-Object FullName } else { $item }
            foreach ($file in $files) {
                $path = [IO.Path]::GetRelativePath($root, $file.FullName)
                $hash.AppendData([Text.Encoding]::UTF8.GetBytes($path + [char]0))
                $hash.AppendData([Convert]::FromHexString((Get-FileHash -LiteralPath $file.FullName).Hash))
            }
        }
        return [Convert]::ToHexString($hash.GetHashAndReset())
    } finally { $hash.Dispose() }
}

$sourceId = Get-ProbeFingerprint $source $source $inputs
$copy = "$project\obj\probe-48982-$sourceId"
$plugins = "$copy\BepInEx\plugins"
$null = New-Item -ItemType Directory -Path $copy -Force
Write-Host "Disposable client: $copy"
function Invoke-Probe {
    $ready = Join-Path $copy 'inputs.complete'
    if (!(Test-Path -LiteralPath $ready)) {
        foreach ($relative in $inputs) {
            $parent = Split-Path (Join-Path $copy $relative)
            $null = New-Item -ItemType Directory -Path $parent -Force
            Copy-Item -LiteralPath (Join-Path $source $relative) -Destination $parent -Recurse -Force
        }
        if ((Get-ProbeFingerprint $source $copy $inputs) -cne $sourceId) {
            throw 'Probe inputs changed during the copy. Run the probe again against the updated source.'
        }
        [IO.File]::WriteAllText($ready, $source)
    }
    (Get-Content -Raw -LiteralPath "$source\BepInEx\config\BepInEx.cfg").Replace('UpdateInteropAssemblies = true', 'UpdateInteropAssemblies = false') |
        Set-Content -LiteralPath "$copy\BepInEx\config\BepInEx.cfg"
    Copy-Item -LiteralPath $dll,(Join-Path (Split-Path $dll) 'FrameSweep.Native.dll') -Destination $plugins -Force

    $sdk = (dotnet --list-sdks | Select-Object -Last 1) -replace '^([^ ]+) \[([^\]]+)\]$', '$2\$1'
    $ref = (Get-Item "$env:ProgramFiles\dotnet\packs\Microsoft.NETCore.App.Ref\10.*\ref\net10.0" | Select-Object -Last 1).FullName
    $refs = @(Get-ChildItem -LiteralPath $ref -Filter '*.dll' | ForEach-Object { "/reference:$($_.FullName)" })
    foreach ($name in 'BepInEx.Core','BepInEx.Unity.IL2CPP','0Harmony','Il2CppInterop.Runtime') { $refs += "/reference:$copy\BepInEx\core\$name.dll" }
    foreach ($name in 'UnityEngine.CoreModule','UnityEngine','Il2Cppmscorlib','Assembly-CSharp','Assembly-CSharp-firstpass','Comfort','BSG.GameSettings') { $refs += "/reference:$copy\BepInEx\interop\$name.dll" }
    dotnet "$sdk\Roslyn\bincore\csc.dll" /nologo /nowarn:1701 /nostdlib+ /target:library "/out:$plugins\NativeProbe.dll" @refs "/reference:$dll" "$PSScriptRoot\NativeProbe.cs" "$PSScriptRoot\FrameReplay.cs"
    if ($LASTEXITCODE) { throw 'Could not compile the native client probe' }
    if ($PrepareOnly) { return }

    if ($VersionMismatchDirectory) {
        foreach ($name in 'FrameSweep.Native.dll','Liquidwarp-FrameSweep.dll') {
            Copy-Item -LiteralPath (Join-Path $VersionMismatchDirectory $name) -Destination $plugins -Force
            try {
                Invoke-ProbeClient -ExpectVersionMismatch
                Write-Host "PASS  detected ABI version mismatch with $name"
            } finally {
                Copy-Item -LiteralPath (Join-Path (Split-Path $dll) $name) -Destination $plugins -Force
            }
        }
    }
    if ($GameplayBaselineDirectory) {
        $names = 'FrameSweep.Native.dll','Liquidwarp-FrameSweep.dll'
        try {
            foreach ($name in $names) {
                Copy-Item -LiteralPath (Join-Path $GameplayBaselineDirectory $name) -Destination $plugins -Force
            }
            Invoke-ProbeClient -Baseline
            Copy-Item -LiteralPath "$copy/probe.txt" -Destination "$copy/probe-baseline.txt" -Force
        } finally {
            foreach ($name in $names) {
                Copy-Item -LiteralPath (Join-Path (Split-Path $dll) $name) -Destination $plugins -Force
            }
        }
    }
    Invoke-ProbeClient
}

function Invoke-ProbeClient([switch]$ExpectVersionMismatch, [switch]$Baseline) {
    $report = "$copy\probe.txt"
    $startupLog = "$copy\tushonka.log"
    $loaderLog = "$copy\BepInEx\LogOutput.log"
    [IO.File]::WriteAllText($startupLog, '')
    [IO.File]::WriteAllText($loaderLog, '')
    [IO.File]::WriteAllText($report, '')
    [IO.File]::WriteAllText("$copy\unity.log", '')
    $arguments = @('-batchmode','-nographics','-framesweep-probe','-logFile','unity.log')
    if ($Baseline) { $arguments += '-framesweep-baseline' }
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
