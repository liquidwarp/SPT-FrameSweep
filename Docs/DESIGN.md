# FrameSweep design

FrameSweep corrects four frame-rate dependencies in EFT 48982. It uses stock behavior at 60 FPS as the reference. Players can set **Reference FPS** from 30 to 144 in F12.

[Original demonstration by Jbobyh](https://www.youtube.com/watch?v=RgwlELSofV4) · [Native patches](PATCHES.md) · [Performance measurements](PERFORMANCE.md)

## Findings

| Behavior | Confirmed dependency | Expected player-visible effect |
|---|---|---|
| Camera turning while sprinting | The sprint controller allows 10° per input update before overweight adjustment. | A sufficiently fast swipe can turn farther at higher FPS. Slower swipes below the cap retain their sensitivity. |
| Camera turning while aiming down sights | ADS uses the current movement state’s cap after applying aiming sensitivity. Standing idle aim allows 99° per update and prone idle aim allows 5°. | The effect is much easier to reach while prone. The standing value applies to the idle state specifically. |
| Sprint speed through turns | A 60-sample average of signed yaw changes feeds the sprint-speed curve. Both degrees per sample and the real-time span of those samples vary with update rate. | The same steady turn can cost more sprint speed at lower FPS, even when the camera turn cap never engages. |
| Overswing just after entering ADS | While entry sway is active, each first-person camera update adds a weighted velocity impulse to the sway spring. | More camera updates during the same fade can produce stronger entry wobble, even with the mouse still. Peak displacement also depends on spring dynamics. |

### 1. Sprint and ADS camera turning

The local mouse path goes through `MoveInputTranslator.TranslateAxes → Player.Rotate → current movement state`. On the normal client update path this delivers rotation with rendered updates. For a positive cap, `MovementState.ClampRotation` takes the yaw/pitch vector, multiplies both components by `Player.GetRotationMultiplier()` and `StateSensitivity`, then measures the resulting vector’s length. If it exceeds `RotationSpeedClamp`, the native code scales both components by `cap / length`. A nonpositive cap returns zero. There is no elapsed-time factor in the comparison. Diagonal input consumes one shared angular allowance. [Input delivery](#source-delivery) · [Mouse translation](#source-input) · [Rotation clamp](#source-clamp)

| Animation state | Base cap per update | State sensitivity | Base ceiling at 30 / 60 / 120 updates per second |
|---|---:|---:|---|
| Sprint | 10° | 0.50 | 300 / 600 / 1,200° per second |
| Standing idle aim | 99° | 1.00 | 2,970 / 5,940 / 11,880° per second |
| Prone idle aim | 5° | 0.33 | 150 / 300 / 600° per second |

These are saturation ceilings. The sensitivity column determines how much mouse movement it takes to reach the ceiling. Sprint entry scales both sensitivity and cap using sprint overweight and `SprintSensitivityLowerLimit`. ADS obtains the firearm’s effective aiming sensitivity, which can incorporate the weapon, optic, and selected mode. The controller supplies state-specific values at runtime, including distinct transition values. [Controller field order](#source-statedata) · [Sprint entry](#source-sprint) · [Overweight calculation](#source-overweight) · [Sensitivity selection](#source-mult) · [Firearm sensitivity](#source-scope)

**Turn allowance.** The sprint fix covers `SprintPlayerState` and `SprintToIdleTransitionState`. The ADS fix checks the local firearm controller’s aiming state. The base, roll, prone and mounted rotation paths use the same budget. The two prone overrides share one native body.

The first eligible clamp starts the frame with `reference FPS × deltaTime` reference updates available. Each clamp applies the live rotation multiplier and state sensitivity, limits the vector to `liveCap × remaining updates`, then deducts `clamped length / liveCap`. Repeated callbacks for the same movement context share the remaining fraction even if the state’s cap changes. If a prone or mounted collision cancels yaw, only the absolute pitch counts against the allowance. [Turning implementation](../Native/FrameSweep.cpp) · [Shared clamp](#source-clamp) · [Prone rotation](#source-prone) · [Mounted rotation](#source-mount)

### 2. Sprint speed through turns

`MovementContext.Rotation` appends `currentYaw − previousYaw` to `_averageRotationX`. `SprintAcceleration(dt)` evaluates `sprintSpeedInertiaCurve` at the **absolute value of the signed average**. A reversal can therefore cancel earlier samples. The acceleration step already uses `dt`. The curve input is the part measured per update. The result is subject to an inertia-dependent floor and other sprint-speed modifiers. [Yaw sample](#source-yaw) · [Moving average](#source-average) · [Sprint calculation](#source-accel) · [Inertia floor](#source-floor)

The reference configuration sets `AverageRotationFrameSpan = 60` and gives the curve keys as `(0.3°, 1.0)` and `(1.5°, 0.3)`. Consider a sustained 90°/s turn with one yaw sample per frame. At 60 FPS it produces 1.5° per sample over a one-second window. At 120 FPS it produces 0.75° per sample over half a second. Both are below the base sprint camera cap. This isolates a second cause of FPS dependence. The key values describe the curve before the speed floor and modifiers.

**Turn history.** Record signed yaw after EFT accepts the rotation, across all movement phases. A fixed-size ring stores cumulative signed yaw at the reference rate. Subtract the reading one window ago from the current total, interpolating when the window starts between ticks. The window spans `AverageRotationFrameSpan` reference ticks. Multiple writes in one frame share its elapsed time. A zero-yaw write ages the window, and frames without rotation writes hold the history. Measure constrained turns along the permitted yaw arc. With unrestricted yaw, the movement states’ relative rotation writes preserve swipes exceeding 180° across EFT’s ±360° wrap. Absolute heading writes use the shortest signed angle between accepted orientations. During sprint acceleration, supply the signed yaw in the window divided by the configured span. EFT takes its absolute value and evaluates the live curve. [Native turn history](../Native/TurnHistory.h) · [Yaw and curve sites](../Native/Native48982.cs)

### 3. Overswing just after entering ADS

The aiming setter initializes a sway blend and chooses a random direction when the calculated sway strength is positive. Weapon weight and handling feed this strength. The blend then fades with time. In the ordinary first-person camera path, the native operation while ADS and the blend are active is equivalent to `swaySpring.velocity += aimSwayDirection × blendValue`. The multiplication uses the live blend value. The recovered C# at this point misleadingly shows the strength field in its place. The native operation has no `dt` multiplier. The mounted camera contains a second copy of the addition. [ADS entry](#source-ads) · [Sway strength](#source-weight) · [Blend timing](#source-blender) · [First-person camera](#source-cam) · [Mounted camera](#source-mounted)

The spring itself advances through fixed ticks. Its entry impulse arrives from the camera update, on a different clock. This explains why the amount of entry wobble can change with render FPS and why doubling FPS does not imply exactly twice the peak angle. A flick after ADS has fully settled exercises a separate motion-response path. [Fixed-tick counter](#source-clock) · [Motion and spring updates](#source-fixed) · [Mounted camera route](#source-route)

**ADS-entry timing.** Sample the weapon’s randomized direction and fading blend at the reference rate selected for that ADS entry. Before each local sway spring advance, apply the samples due strictly before that tick. The first-person camera then applies samples through the render timestamp, including an entry between ticks. Both calls share the next sample index for that spring and entry. Releasing ADS leaves the rendered impulse in the spring. [ADS entry implementation](../Native/FrameSweep.cpp) · [Fixed-step processing](#source-fixed)

## Reference behavior and validation

The native timing suite covers 30, 60, 120 and alternating FPS. The disposable Unity probe exercises all four fixes on the installed build. [Native inventory](PATCHES.md) · [Timing and binding tests](../Tests/Test-Native.ps1) · [Unity probe](../Tests/NativeProbe.cs)

**In a raid.** A repeated callback must share its frame’s turn allowance. Resuming after a pause must spend only the current input frame’s allowance.

Replay the same **timestamped** mouse displacement at 30, 60, and 120 FPS and with alternating short and long frames. Redistribute the same input over each frame interval. Record actual update times and fixed-tick counts. Compare stock and patched behavior at 60 FPS first, then compare the patched runs across frame rates. Record the build, assembly hash, and active client mods alongside each run.

| Test | Measurement and acceptance |
|---|---|
| Sprint and ADS turning | Replay horizontal, vertical, and diagonal turns below and above the cap. Compare accepted total angle and saturated degrees/second. Include overweight sprint, sprint transitions, standing/prone ADS, and two optic sensitivities. The sub-cap gain and diagonal direction should match stock at the reference rate. |
| Sprint speed through turns | Use a steady 90°/s turn below the camera cap, then a reversal and a stop. Log accepted yaw, curve input, effective multiplier and sprint speed over time. Compare the onset and recovery curves as well as steady speed. Repeat with a different load to exercise the floor. |
| ADS entry wobble | Stand still, hold the mouse still, and enter ADS without firing. Hold weapon, pose, initial spring state and entry direction constant, or log the random direction and compare its projected response over repeated trials. Record injected velocity, peak sight angle and settling time. Include a weapon with zero entry sway, mounted ADS, and rapid ADS re-entry. |
| Interaction checks | With all corrections enabled, repeat the turning test while sprinting, then enter ADS. Check ordinary hip-fire turning, fully settled ADS sway, recoil, free look, and other actors for unintended changes. |

Record numerical tolerances alongside the raid measurements, particularly for peak sight angle and settling time during rapid ADS release and re-entry.

## Source references

The original patch checks used SPT 5.0 BE `c8ab681` with `GameAssembly.dll` SHA-256 `48FB50838455E6828717A892B6131664494723F293CF49642AB8F6467C0E88EC`. Verify calculations against the native code. [Recovered C#](#source-snapshot) can lose vector components or substitute the wrong variable.

The reference controller values came from `player_anim_controller.animatorcontrollerdata.bundle` and `animationcontrollers/playeranimcontroller.animatorcontrollerdata.bundle` under `EscapeFromTarkov_Data/StreamingAssets/Windows/assets/content/characters/controllers/`. The sample count and curve keys came from `SPT_Runtime/SPT_Data/database/globals.json` at lines 11424 and 11542.

The table uses the SPT 5.0.0 release snapshot, which has a different native DLL. Paths are relative to `EFT-Decompiled/1.3.5.1-48982-6fb17acb-SPT-5.0.0/`.

| Reference | File and line |
| --- | --- |
| <a id="source-interopinput"></a>TranslateAxes wrapper | `Interop-Assembly-CSharp/EFT/MoveInputTranslator.cs:157` |
| <a id="source-interopeffectors"></a>ProcessEffectors wrapper | `Interop-Assembly-CSharp/EFT/Animations/ProceduralWeaponAnimation.cs:8170` |
| <a id="source-interopclamp"></a>ClampRotation wrapper | `Interop-Assembly-CSharp/EFT/MovementState.cs:751` |
| <a id="source-snapshot"></a>5.0.0 recovery notes | `README.md` |
| <a id="source-input"></a>Mouse translation | `Recovered-Assembly-CSharp/EFT/MoveInputTranslator.cs:72` |
| <a id="source-delivery"></a>Input delivery | `Recovered-Assembly-CSharp/EFT/InputSystem/InputManager.cs:3771` |
| <a id="source-clamp"></a>Rotation clamp | `Recovered-Assembly-CSharp/EFT/MovementState.cs:761` |
| <a id="source-mult"></a>Sensitivity selection | `Recovered-Assembly-CSharp/EFT/Player.cs:110524` |
| <a id="source-scope"></a>Firearm sensitivity | `Recovered-Assembly-CSharp/EFT/Player.cs:47961` |
| <a id="source-sprint"></a>Sprint entry | `Recovered-Assembly-CSharp/EFT/SprintPlayerState.cs:62` |
| <a id="source-overweight"></a>Overweight calculation | `Recovered-Assembly-CSharp/EFT/MovementContext.cs:26261` |
| <a id="source-statedata"></a>Controller field order | `Recovered-Assembly-CSharp/AnimationEventSystem/FastAnimationPlayerStateContainerBehaviour.cs:234` |
| <a id="source-prone"></a>Prone rotation | `Recovered-Assembly-CSharp/EFT/PronePlayerState.cs:269` |
| <a id="source-mount"></a>Mounted rotation | `Recovered-Assembly-CSharp/EFT/WeaponMountingStates/IdleWeaponMountingState.cs:1905` |
| <a id="source-yaw"></a>Yaw sample | `Recovered-Assembly-CSharp/EFT/MovementContext.cs:6044` |
| <a id="source-average"></a>Moving average | `Recovered-Assembly-CSharp/MovingAverage.cs:65` |
| <a id="source-accel"></a>Sprint calculation | `Recovered-Assembly-CSharp/EFT/MovementContext.cs:17506` |
| <a id="source-floor"></a>Inertia floor | `Recovered-Assembly-CSharp/EFT/MovementContext.cs:12618` |
| <a id="source-ads"></a>ADS entry | `Recovered-Assembly-CSharp/EFT/Animations/ProceduralWeaponAnimation.cs:2076` |
| <a id="source-weight"></a>Sway strength | `Recovered-Assembly-CSharp/EFT/Animations/ProceduralWeaponAnimation.cs:5627` |
| <a id="source-cam"></a>First-person camera | `Recovered-Assembly-CSharp/EFT/Animations/ProceduralWeaponAnimation.cs:18448` |
| <a id="source-mounted"></a>Mounted camera | `Recovered-Assembly-CSharp/EFT/Animations/ProceduralWeaponAnimation.cs:15740` |
| <a id="source-fixed"></a>Motion and spring updates | `Recovered-Assembly-CSharp/FirstPersonStrategy.cs:162` |
| <a id="source-route"></a>Mounted camera route | `Recovered-Assembly-CSharp/MountingStrategy.cs:955` |
| <a id="source-clock"></a>Fixed-tick counter | `Recovered-Assembly-CSharp/EFT/Player.cs:150870` |
| <a id="source-blender"></a>Blend timing | `Recovered-Assembly-CSharp/EFT/Player.cs:8238` |
