#Requires -Version 7.6
param([Parameter(Mandatory)][string]$SPTPath, [Parameter(Mandatory)][string]$ClientAssembly)

$ErrorActionPreference = 'Stop'
$core = Join-Path $SPTPath 'BepInEx/core'
foreach ($name in 'MonoMod.Utils','MonoMod.Core','Iced') {
    $null = [Reflection.Assembly]::LoadFrom("$core/$name.dll")
}
$mod = [Reflection.Assembly]::LoadFrom($ClientAssembly)
$native = $mod.GetType('Liquidwarp.FrameSweep.Native48982', $true)
$flags = [Reflection.BindingFlags]'Public, NonPublic, Instance, Static'
$dll = Join-Path $SPTPath 'GameAssembly.dll'
$validate = $native.GetMethod('Validate', $flags)
$file = [IO.File]::OpenRead($dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($file)
try {
    $sites = $native.GetField('Sites', $flags).GetValue($null)
    if ($sites.Count -ne 17) { throw 'Unexpected number of native replacement sites' }
    $validate.Invoke($null, @($pe))
    foreach ($site in $sites) {
        # Simulate a one-byte mismatch at each site without modifying the game file.
        $expected = $site.GetType().GetField('Expected', $flags).GetValue($site)
        $expected[-1] = $expected[-1] -bxor 1
        try {
            $validate.Invoke($null, @($pe))
            throw ('Accepted changed instructions at RVA {0:X}' -f $site.Rva)
        } catch {
            $failure = $_.Exception.GetBaseException()
            if ($failure -isnot [NotSupportedException] -or
                !$failure.Message.Contains(('site at RVA {0:X} ' -f $site.Rva))) { throw }
        } finally {
            $expected[-1] = $expected[-1] -bxor 1
        }
        if ($expected[0] -in 0xE8,0xE9) {
            $stock = switch ($site.Rva) {
                0x885162 { 0x1DB2550 }
                { $_ -in 0x8AA1CB,0x8ACE4B } { 0x8AA2B0 }
                { $_ -in 0x8AA2A3,0x8ACEBB,0x8AC18C,0xECD869 } { 0x884F70 }
                { $_ -in 0x1E96C3C,0x1E9B7A6,0x1E99A05 } { 0x1E8CA50 }
            }
            if ($site.Rva + 5 + [BitConverter]::ToInt32($expected,1) -ne $stock -or
                $site.Call -ne ($expected[0] -eq 0xE8)) { throw 'Unexpected stock target or calling convention' }
        } elseif ($site.Resume) {
            # The replacement rejoins the stock branch that loads the two input components.
            if (!$site.Call -or $expected.Length -lt 10 -or $expected[3] -ne 0x75 -or
                $site.Resume -ne $site.Rva + 5 + $expected[4]) { throw 'Unexpected collidable Rotate continuation' }
        }
    }
    'PASS  native replacement sites, individual mismatch rejection and original call targets'
} finally { $pe.Dispose(); $file.Dispose() }

$timing = Get-Content -Raw -LiteralPath "$PSScriptRoot/NativeTiming.cs"
Add-Type -TypeDefinition $timing -CompilerOptions '/unsafe'
[NativeTiming]::Check((Join-Path (Split-Path $ClientAssembly) 'FrameSweep.Native.dll'))
