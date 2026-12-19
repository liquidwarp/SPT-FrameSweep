function Expand-ProbePackage([string]$archivePath, [string]$buildDir, [string]$plugins) {
    $names = 'Liquidwarp-FrameSweep.dll','Liquidwarp-FrameSweep.Native.dll'
    $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
    try {
        if ($archive.Entries.Count -ne $names.Count) { throw 'Unexpected FrameSweep ZIP entry count.' }
        foreach ($name in $names) {
            $entry = $archive.GetEntry("BepInEx/plugins/$name")
            if (!$entry) { throw "Missing BepInEx/plugins/$name in FrameSweep ZIP." }
            $built = Get-Item -LiteralPath (Join-Path $buildDir $name)
            if ($entry.Length -ne $built.Length) { throw "Unexpected size of packaged $name." }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
            if ($hash -cne (Get-FileHash -LiteralPath $built.FullName).Hash) { throw "Stale or damaged packaged $name." }
        }
        foreach ($name in $names) {
            $entry = $archive.GetEntry("BepInEx/plugins/$name")
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $plugins $name), $true)
        }
    } finally { $archive.Dispose() }
}

function Get-ProbeFingerprint([string]$sourcePath, [string]$root, [string[]]$relativePaths) {
    $hash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
    try {
        $hash.AppendData([Text.Encoding]::UTF8.GetBytes($sourcePath + [char]0))
        foreach ($relative in $relativePaths) {
            $inputPath = Join-Path $root $relative
            if ($root -ne $sourcePath -and !(Test-Path -LiteralPath $inputPath)) { return $null }
            $item = Get-Item -LiteralPath $inputPath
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

function Copy-ProbeInputs([string]$sourcePath, [string]$destination, [string[]]$relativePaths, [string]$expected) {
    # Restore the one deliberate edit before comparing the runtime to the source.
    $config = 'BepInEx\config\BepInEx.cfg'
    $configPath = Join-Path $destination $config
    if (Test-Path -LiteralPath $configPath -PathType Leaf) {
        Copy-Item -LiteralPath (Join-Path $sourcePath $config) -Destination $configPath -Force
    }
    if ((Get-ProbeFingerprint $sourcePath $destination $relativePaths) -cne $expected) {
        foreach ($relative in $relativePaths) {
            $parent = Split-Path (Join-Path $destination $relative)
            $null = New-Item -ItemType Directory -Path $parent -Force
            Copy-Item -LiteralPath (Join-Path $sourcePath $relative) -Destination $parent -Recurse -Force
        }
        if ((Get-ProbeFingerprint $sourcePath $destination $relativePaths) -cne $expected) {
            throw "Probe inputs still differ after copying into $destination. Check for extra files or a changed source."
        }
    }
    (Get-Content -Raw -LiteralPath $configPath).Replace('UpdateInteropAssemblies = true', 'UpdateInteropAssemblies = false') |
        Set-Content -LiteralPath $configPath
}
