#Requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$SPTPath,
    [Parameter(Mandatory)][string]$ClientAssembly
)

$ErrorActionPreference = 'Stop'
foreach ($dll in 'EscapeFromTarkov_Data\Managed\netstandard.dll', 'EscapeFromTarkov_Data\Managed\UnityEngine.dll',
    'EscapeFromTarkov_Data\Managed\UnityEngine.CoreModule.dll', 'EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll',
    'BepInEx\core\BepInEx.dll', 'BepInEx\core\0Harmony.dll') {
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $SPTPath $dll))
}
$mod = [Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $ClientAssembly).FullName)
$flags = [Reflection.BindingFlags]'Instance, Static, Public, NonPublic'
function Assert-Close([double]$actual, [double]$expected, [string]$label, [double]$tolerance = 0.0001) {
    if ([double]::IsNaN($actual) -or [Math]::Abs($expected - $actual) -gt $tolerance) {
        throw "$label expected $expected, got $actual"
    }
}

# Exercise the shipped math with the game's own vectors and MovingAverage.
$historyType = $mod.GetType('Liquidwarp.FrameSweep.TurnHistory', $true)
$ctor = $historyType.GetConstructor($flags, $null, [type[]]@([int]), $null)
$record = $historyType.GetMethod('Record', $flags)
$average = $historyType.GetProperty('Average', $flags)
$limit = $mod.GetType('Liquidwarp.FrameSweep.Patches.Turning', $true).GetMethod('RemainingAllowance', $flags)
$weight = $mod.GetType('Liquidwarp.FrameSweep.Patches.AdsEntry', $true).GetMethod('TakeWeight', $flags)
function Take-Weight([ref]$next, [double]$start, [double]$end, [bool]$render, [float]$entry, [float]$speed, [float]$referenceFps = 60) {
    $values = @([int]$next.Value, $start, $end, $render, $entry, [float]1, $speed, $referenceFps)
    $result = $weight.Invoke($null, $values)
    $next.Value = $values[0]
    return $result
}
$accepted = $mod.GetType('Liquidwarp.FrameSweep.Patches.SprintInertia', $true).GetMethod('AcceptedYaw', $flags)
Assert-Close ($accepted.Invoke($null, @([double]-358, [float]361, $true))) 2 'Positive yaw wrap'
Assert-Close ($accepted.Invoke($null, @([double]358, [float]-361, $true))) -2 'Negative yaw wrap'
Assert-Close ($accepted.Invoke($null, @([double]220, [float]250, $true))) 220 'Unwrapped wide turn'
Assert-Close ($accepted.Invoke($null, @([double]1, [float]190, $true))) 1 'Accepted movement after a yaw limit'
foreach ($sign in 1, -1) {
    $previous = 359 * $sign
    foreach ($step in @(@(361, 2), @(362, 1), @(362, 0))) {
        $requested = [float]($sign * $step[0])
        $current = [UnityUtils]::ClampAngle360Sensitive($requested, -360, 360)
        Assert-Close ($accepted.Invoke($null, @([double]($current - $previous), $requested, $false))) ($sign * $step[1]) 'Absolute yaw across the seam'
        $previous = $current
    }
}
$limited = $mod.GetType('Liquidwarp.FrameSweep.Patches.SprintInertia', $true).GetMethod('LimitedYaw', $flags)
function Test-LimitedYaw($previous, $requested, $min, $max, $expected) {
    $actual = [UnityUtils]::ClampAngle360Sensitive($requested, $min, $max)
    $yaw = $limited.Invoke($null, @([double]($actual - $previous), [float]$previous, [UnityEngine.Vector2]::new($min, $max)))
    Assert-Close $yaw $expected "Yaw from $previous toward $requested within [$min, $max]"
}
Test-LimitedYaw 340 361 340 355 0
Test-LimitedYaw 355 361 340 355 -15
Test-LimitedYaw 354 359 -30 -5 1
Test-LimitedYaw -354 -359 5 30 -1
Test-LimitedYaw -130 130 -140 140 260
$next = 0
Assert-Close (Take-Weight ([ref]$next) 9.97 9.99 $false 10 2) 0 'Before ADS re-entry'
foreach ($phase in 0.001, 0.009, 0.019) {
    $entry = [float](10 + $phase)
    $total = 0.0
    $next = 0
    for ($i = 0; $i -lt 30; $i++) {
        $tick = 10 + $i / 50
        $total += Take-Weight ([ref]$next) ($tick - 0.02) $tick $false $entry 100
    }
    Assert-Close $total 1 "Ten-millisecond ADS fade at phase $phase"
}
Write-Output 'PASS  constrained yaw wrap and ADS entries between simulation ticks'

$history = $ctor.Invoke(@(4))
$record.Invoke($history, @(1, [float](1 / 60), [double]4, 60))
$record.Invoke($history, @(2, [float]0, [double]900, 60))
$record.Invoke($history, @(500, [float](1 / 60), [double]0, 60))
Assert-Close $average.GetValue($history) 1 'Pause and frames without rotation writes'
$record.Invoke($history, @(501, [float]1, [double]90, 60))
Assert-Close $average.GetValue($history) 1.5 'One frame longer than the entire history'

# With a two-tick window and 2.5 ticks elapsed, half of the first tick's net yaw has expired.
$history = $ctor.Invoke(@(2))
$record.Invoke($history, @(1, [float](1 / 120), [double]4, 60))
$record.Invoke($history, @(2, [float](1 / 120), [double]-2, 60))
$record.Invoke($history, @(3, [float](1 / 60), [double]6, 60))
$record.Invoke($history, @(4, [float](1 / 120), [double]-1, 60))
Assert-Close $average.GetValue($history) 3 'Fractional expiry across a reversal'
$record.Invoke($history, @(4, [float](1 / 120), [double]4, 60))
Assert-Close $average.GetValue($history) 5 'Second write in the same half tick'

foreach ($schedule in '30', '60', '120', 'alternating') {
    $history = $ctor.Invoke(@(60))
    $stock = [MovingAverage]::new(60)
    $angle = 0.0
    $fixedTicks = 0
    $next = 0
    $impulse = 0.0
    $peak = 0.0
    $spring = [BetterSpring]::new()
    $spring._angularFrequency = 15
    $spring.Cache()
    $frame = 0
    # Integer time base of 120 Hz. Direction reverses at 1 s and stops at 2 s.
    for ($time = 0; $time -lt 360;) {
        $ticks = if ($schedule -eq 'alternating') { @(1, 3)[$frame % 2] } else { 120 / [int]$schedule }
        $dt = [float]($ticks / 120)
        $rate = if ($time -lt 120) { 90 } elseif ($time -lt 240) { -90 } else { 0 }
        $yaw = $rate * [double]$dt
        $stock.AddValue($yaw)
        # Two writes over one interval must have the same effect as one combined write.
        foreach ($fraction in 0.25, 0.75) { $record.Invoke($history, @($frame, $dt, ($fraction * $yaw), 60)) }
        $time += $ticks
        $t = $time / 120
        $expected = if ($t -le 1) { 1.5 * $t } elseif ($t -le 2) { 1.5 - 3 * ($t - 1) } else { -1.5 * (3 - $t) }
        Assert-Close $average.GetValue($history) $expected "Sprint inertia at $t s ($schedule)"
        if ($schedule -eq '60') { Assert-Close $average.GetValue($history) $stock.Average 'Stock 60 Hz inertia' }

        $budget = [float](60 * $dt)
        # A small sub-cap movement and a fast swipe share one diagonal allowance.
        foreach ($speed in 50, 1000) {
            $inputVector = [UnityEngine.Vector2]::new([float](0.6 * $speed * $dt), [float](0.8 * $speed * $dt))
            # EFT supplies the vector clamp. FrameSweep accounts for the result returned by EFT.
            $result = [UnityEngine.Vector2]::ClampMagnitude($inputVector, [float](10 * $budget))
            $budget = $limit.Invoke($null, @($budget, $result.magnitude, [float]10))
            Assert-Close ($result.x * 4) ($result.y * 3) 'Turn direction'
            if ($speed -eq 50) { Assert-Close $result.magnitude $inputVector.magnitude 'Sub-cap gain' }
            $angle += $result.magnitude
        }

        # A 50 Hz spring can run zero, one, or multiple times per rendered frame.
        $endTick = [int][Math]::Floor($time * 50 / 120)
        while ($fixedTicks -lt $endTick) {
            $fixedTicks++
            $step = Take-Weight ([ref]$next) (($fixedTicks - 1) / 50) ($fixedTicks / 50) $false 0.1 2
            $impulse += $step
            $spring.ApplyVelocity([UnityEngine.Vector3]::new($step, 0, 0))
            $spring.Process(0.02)
            $peak = [Math]::Max($peak, $spring.Value.x)
        }
        if ($t -ge 0.1 -and $t -lt 0.6) {
            $step = Take-Weight ([ref]$next) ($fixedTicks / 50) $t $true 0.1 2
            $impulse += $step
            $spring.ApplyVelocity([UnityEngine.Vector3]::new($step, 0, 0))
        }
        $frame++
    }
    Assert-Close $angle 1800 "Three seconds at sprint turn cap ($schedule)" 0.001
    Assert-Close $impulse 15.5 "ADS entry velocity ($schedule)"
    if ($schedule -eq '30') { $referencePeak = $peak }
    if ($referencePeak -le 0) { throw 'ADS spring did not move' }
    Assert-Close $peak $referencePeak "ADS peak displacement ($schedule)"
    Assert-Close $spring.Value.x 0 "ADS final displacement ($schedule)"
    Write-Output "PASS  $schedule FPS turn cap, signed sprint history and fixed-tick ADS entry"
}

# Stock renders once per tick at 60 Hz, including when their clocks have different phases.
$dt = [float](1 / 60)
foreach ($phase in 0, 0.005) {
    $stockSpring = [BetterSpring]::new()
    $fixedSpring = [BetterSpring]::new()
    foreach ($spring in $stockSpring, $fixedSpring) { $spring._angularFrequency = 15; $spring.Cache() }
    $next = 0
    for ($tick = 0; $tick -lt 180; $tick++) {
        $time = $tick * [double]$dt
        $step = Take-Weight ([ref]$next) ($time - $dt) $time $false $phase 2
        $fixedSpring.ApplyVelocity([UnityEngine.Vector3]::new(0, $step, 0))
        $stockSpring.Process($dt)
        $fixedSpring.Process($dt)
        $stockBlend = [Math]::Max(0.0, 1 - 2 * $time)
        $stockSpring.ApplyVelocity([UnityEngine.Vector3]::new(0, $stockBlend, 0))
        $step = Take-Weight ([ref]$next) $time ($time + $phase) $true $phase 2
        $fixedSpring.ApplyVelocity([UnityEngine.Vector3]::new(0, $step, 0))
        Assert-Close $fixedSpring.Value.y $stockSpring.Value.y "Stock ADS displacement at tick $tick, phase $phase"
        Assert-Close $fixedSpring._pVel.y $stockSpring._pVel.y "Stock ADS velocity at tick $tick, phase $phase"
    }
}
Write-Output 'PASS  aligned and offset 60 Hz ADS spring trajectories match stock'

# Keep the render interval constant while changing the reference on an existing history.
$history = $ctor.Invoke(@(60))
$frame = 0
foreach ($fps in 30, 120, 144, 60) {
    for ($i = 0; $i -lt 240; $i++) {
        $record.Invoke($history, @(++$frame, [float](1 / 120), [double]0.75, $fps))
    }
    Assert-Close $average.GetValue($history) (90 / $fps) "Steady 90 degrees/s at reference $fps"
    $next = 0
    $total = Take-Weight ([ref]$next) 0 1 $false 0 2 $fps
    Assert-Close $total (0.5 + $fps / 4) "Half-second ADS fade at reference $fps"
}
Write-Output 'PASS  configurable reference FPS for sprint history and ADS fade'

# Apply every production transpiler to the installed method's actual IL.
function Test-Transpiler([type]$type, $name, $patchType) {
    $target = $type.GetMethod($name, $flags -bor [Reflection.BindingFlags]::DeclaredOnly)
    $patch = $mod.GetType("Liquidwarp.FrameSweep.Patches.$patchType", $true).GetMethod('Transpiler', $flags)
    $read = [HarmonyLib.PatchProcessor].GetMethod('GetOriginalInstructions', [type[]]@([Reflection.MethodBase], [Reflection.Emit.ILGenerator]))
    $generator = [Reflection.Emit.DynamicMethod]::new('Probe', [void], [type[]]@()).GetILGenerator()
    $il = $read.Invoke($null, @($target, $generator))
    $arguments = @($il, $target)
    if ($patch.GetParameters().Count -eq 3) { $arguments += $generator }
    $rewritten = $patch.Invoke($null, $arguments)
    $helperCalls = @($rewritten | Where-Object { $_.operand -is [Reflection.MethodInfo] -and $_.operand.Module.Assembly -eq $mod })
    if (!$helperCalls.Count) { throw "No FrameSweep helper in $type.$name" }
    "PASS  transpiled $type.$name"
}
Test-Transpiler ([EFT.MoveInputTranslator]) TranslateAxes 'Turning+Input'
foreach ($type in [EFT.MovementState],[EFT.PronePlayerState],[EFT.ProneMovePlayerState],[EFT.RollPlayerState],[EFT.WeaponMountingStates.IdleWeaponMountingState]) {
    Test-Transpiler $type Rotate 'Turning+ClampCallers'
}
Test-Transpiler ([EFT.MovementContext]) set_Rotation 'SprintInertia+Rotation'
Test-Transpiler ([EFT.MovementContext]) SprintAcceleration 'SprintInertia+CurveInput'
foreach ($camera in 'LerpCamera','MountedWeaponCamera') {
    Test-Transpiler ([EFT.Animations.ProceduralWeaponAnimation]) $camera 'AdsEntry+Camera'
}
foreach ($strategy in [FirstPersonStrategy],[MountingStrategy],[StationaryStrategy]) {
    Test-Transpiler $strategy ProcessEffectors 'AdsEntry+Effectors'
}
