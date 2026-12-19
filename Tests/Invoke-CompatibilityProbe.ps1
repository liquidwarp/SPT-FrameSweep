#Requires -Version 7.2
param([string]$SPTPath)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
if (-not $PSBoundParameters.ContainsKey('SPTPath')) {
    $SPTPath = dotnet msbuild "$project\Directory.Build.props" -getProperty:SPTPath
    if ($LASTEXITCODE -ne 0) { throw "Could not read SPTPath from MSBuild. $SPTPath" }
}
if (-not $SPTPath) { throw 'Pass -SPTPath or define SPTPath in SPT.4.1.local.props above the repository.' }

$source = (Resolve-Path -LiteralPath $SPTPath).Path
& "$project\build.ps1" -SPTPath $source -Test -PackageRelease

$obj = (Resolve-Path -LiteralPath "$project\obj").Path
$name = 'compat-' + [guid]::NewGuid().ToString('N')
$copy = (New-Item -ItemType Directory -Path (Join-Path $obj $name)).FullName
$data = Join-Path $copy 'EscapeFromTarkov_Data'
$runtime = Join-Path $copy 'SPT_Runtime'
$client = $null
$server = $null
try {
    $null = New-Item -ItemType Directory -Path $data,$runtime,"$copy\BepInEx\plugins"
    foreach ($file in 'EscapeFromTarkov.exe','UnityPlayer.dll','winhttp.dll','doorstop_config.ini','MonoBleedingEdge') {
        Copy-Item -LiteralPath "$source\$file" -Destination $copy -Recurse
    }
    foreach ($file in 'Managed','Resources','Plugins','app.info','boot.config','globalgamemanagers','globalgamemanagers.assets',
        'level0','level0.resS','sharedassets0.assets','resources.assets','resources.assets.resS','resources.resource',
        'ScriptingAssemblies.json','RuntimeInitializeOnLoads.json') {
        Copy-Item -LiteralPath "$source\EscapeFromTarkov_Data\$file" -Destination $data -Recurse
    }
    Copy-Item -LiteralPath "$source\BepInEx\core" -Destination "$copy\BepInEx" -Recurse
    Copy-Item -LiteralPath "$source\BepInEx\plugins\spt" -Destination "$copy\BepInEx\plugins" -Recurse
    Get-ChildItem -LiteralPath "$source\SPT_Runtime" -File -Exclude '*.Linux*' | Copy-Item -Destination $runtime
    Copy-Item -LiteralPath "$source\SPT_Runtime\SPT_Data" -Destination $runtime -Recurse

    $version = ([xml](Get-Content -Raw "$project\Directory.Build.props")).Project.PropertyGroup.Version | Where-Object { $_ }
    $archive = [IO.Compression.ZipFile]::OpenRead("$project\releases\Liquidwarp-FrameSweep-$version.zip")
    $dll = "$copy\BepInEx\plugins\Liquidwarp-FrameSweep.dll"
    try {
        if ($archive.Entries.Count -ne 1 -or $archive.Entries[0].FullName.Replace('\','/') -ne 'BepInEx/plugins/Liquidwarp-FrameSweep.dll') {
            throw 'Unexpected release archive layout'
        }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.Entries[0], $dll)
    } finally { $archive.Dispose() }

    $sdk = (dotnet --list-sdks | Select-Object -Last 1) -replace '^([^ ]+) \[([^\]]+)\]$', '$2\$1'
    $references = @(Get-ChildItem -LiteralPath "$data\Managed" -File -Filter '*.dll' | ForEach-Object { "/reference:$($_.FullName)" })
    dotnet "$sdk\Roslyn\bincore\csc.dll" /nologo /nostdlib+ /target:library "/out:$copy\BepInEx\plugins\CompatibilityProbe.dll" @references `
        "/reference:$copy\BepInEx\core\BepInEx.dll" "/reference:$copy\BepInEx\core\0Harmony.dll" "/reference:$dll" "$PSScriptRoot\CompatibilityProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Compatibility probe compilation failed' }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
    $configFile = "$runtime\SPT_Data\configs\http.json"
    $config = Get-Content -Raw -LiteralPath $configFile | ConvertFrom-Json
    $config.ip = $config.backendIp = '127.0.0.1'
    $config.port = $config.backendPort = $port
    $config | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $configFile
    $server = Start-Process "$runtime\SPT.Server.exe" -WorkingDirectory $runtime -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput "$copy\server.log" -RedirectStandardError "$copy\server-error.log"
    $deadline = [datetime]::UtcNow.AddMinutes(1)
    while (!(Select-String -LiteralPath "$copy\server.log" -SimpleMatch "Started webserver at https://127.0.0.1:$port" -Quiet)) {
        if ($server.HasExited -or [datetime]::UtcNow -gt $deadline) {
            Get-Content "$copy\server.log","$copy\server-error.log" -Tail 15
            throw 'Disposable SPT server failed to start'
        }
        Start-Sleep -Milliseconds 500
    }
    $arguments = @('-batchmode','-nographics','-framesweep-compat-test','-logFile','unity.log',
        '-token=000000000000000000000001',"-config={'BackendUrl':'https://127.0.0.1:$port','Version':'live'}")
    $client = Start-Process "$copy\EscapeFromTarkov.exe" -WorkingDirectory $copy -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $report = "$copy\framesweep-test.txt"
    $deadline = [datetime]::UtcNow.AddMinutes(1)
    while (!(Test-Path -LiteralPath $report)) {
        if ($client.HasExited -or [datetime]::UtcNow -gt $deadline) {
            Get-Content "$copy\BepInEx\LogOutput.log","$copy\unity.log" -Tail 15 -ErrorAction SilentlyContinue
            throw 'No compatibility probe report'
        }
        Start-Sleep -Milliseconds 500
    }
    $results = Get-Content -LiteralPath $report
    $results
    if ($results -notcontains 'PASS  live F12 reference FPS changes across ADS entries') { throw 'Unity gameplay probe failed' }
} finally {
    foreach ($process in $client,$server) {
        if ($process -and !$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    }
    $target = (Resolve-Path -LiteralPath $copy).Path
    if ($target -cne (Join-Path $obj $name) -or (Get-Item -LiteralPath $target).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $target -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
        throw "Unexpected disposable test path '$target'"
    }
    Remove-Item -LiteralPath $target -Recurse -Force
}
