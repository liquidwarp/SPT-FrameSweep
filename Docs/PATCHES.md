# Harmony patch inventory

FrameSweep patches **13 runtime targets** in the SPT 4.1 client for EFT build 40743. All hooks are Mono IL transpilers. The four fixes share the F12 **Reference FPS** setting (30–144, default 60). [Client registration and settings](../Plugin.cs)

The build tests apply each transpiler to the installed EFT method and check turn limits, sprint inertia and ADS sway at 30, 60, 120 and alternating FPS. [Timing and IL tests](../Tests/Test-FrameSweep.ps1)

## Client sprint and ADS turn limits

**Sprint turn limit** applies during sprint and its transition to idle. **ADS turn limit** applies while the local player aims a firearm. Repeated mouse callbacks in one rendered frame share one turn allowance across yaw and pitch. When a prone or mounted collision blocks yaw, only the pitch component counts toward that allowance. [Turning patches](../Patches/Turning.cs)

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `Turning.Input` | `MoveInputTranslator.TranslateAxes` | Transpiler | Marks the local player's mouse input for the duration of the call to `Player.Rotate`. |
| `Turning.ClampCallers` | `MovementState.Rotate`, `PronePlayerState.Rotate`, `ProneMovePlayerState.Rotate`, `RollPlayerState.Rotate`, `IdleWeaponMountingState.Rotate` | Transpiler | Scales the active cap for the call to EFT’s clamp and deducts the accepted angle from the frame’s allowance. Marks relative rotation writes so sprint history can distinguish a wide swipe from an absolute heading change. |

## Client sprint speed through turns

**Sprint speed through turns** supplies EFT's sprint inertia curve with signed yaw averaged over the configured number of samples at the selected reference rate. A reversal can cancel an earlier turn. [Sprint inertia patches](../Patches/SprintInertia.cs) · [Turn history](../TurnHistory.cs)

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `SprintInertia.Rotation` | `MovementContext.Rotation` setter | Transpiler | Records the local player's accepted yaw after EFT updates its own history. With unrestricted yaw, relative turns retain their direction through the ±360° wrap and absolute headings use the shortest arc. Restricted turns follow the permitted arc. |
| `SprintInertia.CurveInput` | `MovementContext.SprintAcceleration` | Transpiler | Supplies the corrected average when EFT evaluates the local player's sprint curve. EFT then applies its inertia floor and acceleration. |

## Client ADS entry sway

**ADS overswing** samples the weapon's entry sway at the reference rate selected for each local first-person ADS entry. The camera and spring share the next sample index so each impulse reaches the spring once, including when the player briefly aims between physics ticks. [ADS entry patches](../Patches/AdsEntry.cs)

| Patch | Target | Hook | Feature |
| --- | --- | --- | --- |
| `AdsEntry.Camera` | `ProceduralWeaponAnimation.LerpCamera`, `ProceduralWeaponAnimation.MountedWeaponCamera` | Transpiler | At the camera's entry-sway call, applies samples due through the render timestamp. A quick release leaves the rendered impulse in the spring. |
| `AdsEntry.Effectors` | `FirstPersonStrategy.ProcessEffectors`, `MountingStrategy.ProcessEffectors`, `StationaryStrategy.ProcessEffectors` | Transpiler | On each fixed tick, applies the samples due strictly before that tick and advances the sway spring. |

## Test-only hooks

The Unity probe loads the packaged mod in a disposable client. It checks repeated mouse input, sprint curve input, ADS entry impulses, and live changes to the four fixes and reference FPS. [Probe hooks](../Tests/CompatibilityProbe.cs) · [Probe runner](../Tests/Invoke-CompatibilityProbe.ps1)
