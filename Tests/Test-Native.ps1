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

# Match the native static assertions before passing the test bindings to the DLL.
$bindings = $mod.GetType('Liquidwarp.FrameSweep.NativeApi+Bindings', $true)
$inputs = $mod.GetType('Liquidwarp.FrameSweep.Native48982+Inputs', $true)
if ([Runtime.InteropServices.Marshal]::SizeOf([type]$bindings) -ne 168 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($bindings, 'CameraIsAiming') -ne 80 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($bindings, 'Inputs') -ne 152 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($bindings, 'BindHistory') -ne 160) {
    throw 'Unexpected FrameSweep_Initialize_v5 binding layout'
}
if ([Runtime.InteropServices.Marshal]::SizeOf([type]$inputs) -ne 40 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($inputs, 'CorrectedAverage') -ne 24 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($inputs, 'EnabledFixes') -ne 32 -or
    [Runtime.InteropServices.Marshal]::OffsetOf($inputs, 'Fps') -ne 36) {
    throw 'Unexpected shared input layout'
}
'PASS  managed bindings and shared input layouts'

$dll = Join-Path $SPTPath 'GameAssembly.dll'
$validate = $native.GetMethod('Validate', $flags)
$createSites = $native.GetMethod('CreateSites', $flags)
# The offline host has no IL2CPP runtime. Supply the method starts from the
# 48982 snapshot here and exercise live metadata lookup in the Unity probe.
$layout = @{
    SprintAcceleration=0x886C20; SetRotation=0x884F70; TranslateAxes=0xB894B0
    Rotate=0x8AA180; Prone=0x8ABF80; Mounted=0xECD380; Roll=0x8ACE00
    FirstPerson=0x1E96900; Mounting=0x1E9B510; Stationary=0x1E997B0
    SetAiming=0xEE5C50; LerpCamera=0xEFA840; MountedCamera=0xEF7300
    Clamp=0x8AA2B0; Gain=0x25B1030; ProcessSpring=0x1E8CA50; CameraIsAiming=0xEE5BF0; AddValue=0x1DB2550
}
$type = $mod.GetType('Liquidwarp.FrameSweep.NativeMethods', $true)
$methods = [Activator]::CreateInstance($type)
foreach ($name in $layout.Keys) { $type.GetField($name, $flags).SetValue($methods, $layout[$name]) }
$file = [IO.File]::OpenRead($dll)
$pe = [System.Reflection.PortableExecutable.PEReader]::new($file)
try {
    $sites = $createSites.Invoke($null, @($methods))
    if ($sites.Count -ne 17) { throw 'Unexpected number of native replacement sites' }
    $validate.Invoke($null, @($pe,$pe,$methods,$sites))
    foreach ($site in $sites) {
        # Simulate a one-byte mismatch at each site without modifying the game file.
        $expected = $site.GetType().GetField('Expected', $flags).GetValue($site)
        $expected[-1] = $expected[-1] -bxor 1
        try {
            $validate.Invoke($null, @($pe,$pe,$methods,$sites))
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
        } elseif ($site.ResumeDelta) {
            # The replacement rejoins the stock branch that loads the two input components.
            if (!$site.Call -or $expected.Length -lt 10 -or $expected[3] -ne 0x75 -or
                $site.ResumeDelta -ne 5 + $expected[4]) { throw 'Unexpected collidable Rotate continuation' }
        }
    }
    'PASS  native replacement sites, individual mismatch rejection and original call targets'

    # Use a private PE copy to vary the simulated live image and disk independently.
    $bytes = [IO.File]::ReadAllBytes($dll)
    foreach ($case in @(
        # RVA of guarded sequence, changed byte offset, XOR mask
        @(0x8ABFD8, 0, 1), @(0x8ABFD8, 1, 1), @(0xECD55B, 0, 1), @(0xECD55B, 1, 1),
        @(0x8ABF80, 7, 16), @(0x8ABF8F, 0x14, 4), @(0x8ABFDD, 0x25, 4),
        @(0xECD380, 0xC, 16), @(0xECD397, 10, 4), @(0xECD560, 0x27, 4),
        @(0x884F70, 5, 16), @(0x885136, 4, 16), @(0x885147, 0x11, 16)
    )) {
        $rva, $delta, $mask = $case
        $headers = $pe.PEHeaders
        $section = $headers.SectionHeaders[$headers.GetContainingSectionIndex($rva)]
        $offset = $section.PointerToRawData + $rva - $section.VirtualAddress + $delta
        $bytes[$offset] = $bytes[$offset] -bxor $mask
        $changed = [System.Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes))
        $prologue = $rva -in $layout.Prone,$layout.Mounted,$layout.SetRotation
        try {
            if ($prologue) {
                # A live entry hook is allowed, a different original stack layout is not.
                $validate.Invoke($null, @($pe,$changed,$methods,$sites))
            } else {
                $validate.Invoke($null, @($changed,$pe,$methods,$sites))
            }
            throw ('Accepted changed instruction at RVA {0:X}' -f ($rva + $delta))
        } catch {
            $failure = $_.Exception.GetBaseException()
            if ($failure -isnot [NotSupportedException] -or
                !$failure.Message.Contains(('RVA {0:X}' -f $rva))) { throw }
            if ($prologue) { $validate.Invoke($null, @($changed,$pe,$methods,$sites)) }
        } finally {
            $changed.Dispose()
            $bytes[$offset] = $bytes[$offset] -bxor $mask
        }
    }
    $bytes = $null
    'PASS  skipped clamp opcodes and targets, stack frames, input slots and yaw operands'

    # Relocate each body by a different distance, including methods that are
    # both a patched caller and the destination of other sites.
    $moved = [Activator]::CreateInstance($type)
    $remap = @{}
    foreach ($name in $layout.Keys) {
        $start = $layout[$name]
        $remap[$start] = 0x10000 + $remap.Count * 0x2000
        $type.GetField($name, $flags).SetValue($moved, $remap[$start])
    }
    $relocated = $createSites.Invoke($null, @($moved))
    for ($i = 0; $i -lt $sites.Length; $i++) {
        $original = $sites[$i]
        $next = $relocated[$i]
        if ($next.Rva -ne $remap[$original.Method] + $original.Offset -or
            $next.ResumeDelta -ne $original.ResumeDelta) { throw 'Site did not move with its caller' }
        $field = $original.GetType().GetField('Expected', $flags)
        $before = $field.GetValue($original)
        $after = $field.GetValue($next)
        if ($before[0] -in 0xE8,0xE9) {
            $target = $original.Rva + 5 + [BitConverter]::ToInt32($before,1)
            if ($after[0] -ne $before[0] -or $next.Rva + 5 + [BitConverter]::ToInt32($after,1) -ne $remap[$target]) {
                throw 'Relative branch did not follow its destination'
            }
        } elseif ([Convert]::ToHexString($before) -cne [Convert]::ToHexString($after)) {
            throw 'Relocation changed a fixed instruction'
        }
    }
    'PASS  independently relocated callers and destinations'
} finally { $pe.Dispose(); $file.Dispose() }

$timing = Get-Content -Raw -LiteralPath "$PSScriptRoot/NativeTiming.cs"
Add-Type -TypeDefinition $timing -CompilerOptions '/unsafe','/nullable:enable'
[NativeTiming]::Check((Join-Path (Split-Path $ClientAssembly) 'FrameSweep.Native.dll'))

. "$PSScriptRoot\ProbeInputs.ps1"
$fixture = Join-Path $PSScriptRoot '..\obj\test-probe-inputs'
$original = Join-Path $fixture 'source'
$cached = Join-Path $fixture 'copy'
$paths = 'BepInEx\interop','BepInEx\config\BepInEx.cfg'
$null = New-Item -ItemType Directory -Path "$original\BepInEx\config","$original\BepInEx\interop" -Force
Set-Content -LiteralPath "$original\BepInEx\config\BepInEx.cfg" -Value 'UpdateInteropAssemblies = true'
Set-Content -LiteralPath "$original\BepInEx\interop\wrapper.txt" -Value 'original'
$expected = Get-ProbeFingerprint $original $original $paths
Copy-ProbeInputs $original $cached $paths $expected
Set-Content -LiteralPath "$cached\BepInEx\interop\wrapper.txt" -Value 'stale'
Copy-ProbeInputs $original $cached $paths $expected
if ((Get-Content -LiteralPath "$cached\BepInEx\interop\wrapper.txt") -cne 'original' -or
    (Get-Content -LiteralPath "$cached\BepInEx\config\BepInEx.cfg") -cne 'UpdateInteropAssemblies = false' -or
    (Get-ProbeFingerprint $original $original $paths) -cne $expected) {
    throw 'Probe cache did not restore changed inputs and reapply the private configuration.'
}
'PASS  stale probe runtime refreshed with unchanged source and private configuration'
