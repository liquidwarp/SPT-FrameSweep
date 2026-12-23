# Frame-rate dependence in EFT player turning and ADS entry

Jbobyh https://www.youtube.com/watch?v=RgwlELSofV4

**FrameSweep design · EFT `0.16.9.5-40743` (SPT 4.1.6) and `1.3.5.1-48982` (SPT 5.0 BE `c8ab681`) · December 12, 2026**

In both builds, the same four player-visible effects trace to three calculations. Sprint and ADS turning share an angular cap per input update. Sprint speed uses a moving average of yaw changes measured in degrees per sample. When a weapon enters ADS, a camera update can add velocity to the sway spring once per call. Each calculation gives the update count a gameplay meaning.

**`0.16.9.5-40743`** — The original and SPT-installed managed assemblies contain all four mechanisms. The 4.1 patch notes below refer to the installed `Assembly-CSharp.dll`, SHA-256 `EE25CEE1259777B38ED8B3E7841FDC2DB3C98540B1469FA539B1FF183476E436`. Tuning values were checked in the matching 4.1 Fika installation. [Snapshot fingerprints](#source-oldsnapshot) · [Original turn clamp](#source-oldoriginalclamp) · [Original sprint calculation](#source-oldoriginalsprint) · [Original ADS camera](#source-oldoriginalcamera)

**`1.3.5.1-48982`** — The original analysis used method and field names from the December 11 BE snapshot. All patch sites and the original call targets matched that installation's `GameAssembly.dll`, SHA-256 `48FB50838455E6828717A892B6131664494723F293CF49642AB8F6467C0E88EC`. Some recovered C# expressions lose vector components or substitute the wrong variable. [5.0.0 recovery notes](#source-snapshot)

The 5.0 tuning values below came from the December 11 BE installation. Under `EscapeFromTarkov_Data/StreamingAssets/Windows/assets/content/characters/controllers/`, the two bundles were `player_anim_controller.animatorcontrollerdata.bundle` and `animationcontrollers/playeranimcontroller.animatorcontrollerdata.bundle`. The sample count and curve keys came from `SPT_Runtime/SPT_Data/database/globals.json` at lines 11424 and 11542 respectively.

The `spt-4.1` branch implements all four fixes with Mono transpilers. The `spt-5.0` branch contains the build-specific native port. The default reference is stock 60 FPS. F12 exposes **Reference FPS** from 30 to 144. [5.0 patch inventory](PATCHES.md)

## Findings

| Behavior | Confirmed dependency | Expected player-visible effect |
|---|---|---|
| Camera turning while sprinting | The sprint controller allows 10° per input update before overweight adjustment. | A sufficiently fast swipe can turn farther at higher FPS. Slower swipes below the cap retain their sensitivity. |
| Camera turning while aiming down sights | ADS uses the current movement state’s cap after applying aiming sensitivity. Standing idle aim allows 99° per update and prone idle aim allows 5°. | The effect is much easier to reach while prone. The standing value applies to the idle state specifically. |
| Sprint speed through turns | A 60-sample average of signed yaw changes feeds the sprint-speed curve. Both degrees per sample and the real-time span of those samples vary with update rate. | The same steady turn can cost more sprint speed at lower FPS, even when the camera turn cap never engages. |
| Overswing just after entering ADS | While entry sway is active, each first-person camera update adds a weighted velocity impulse to the sway spring. | More camera updates during the same fade can produce stronger entry wobble, even with the mouse still. Peak displacement also depends on spring dynamics. |

### 1. Sprint and ADS camera turning

The local mouse path goes through `MoveInputTranslator.TranslateAxes → Player.Rotate → current movement state`. On the normal client update path this delivers rotation with rendered updates. For a positive cap, `MovementState.ClampRotation` takes the yaw/pitch vector, multiplies both components by `Player.GetRotationMultiplier()` and `StateSensitivity`, then measures the resulting vector’s length. If it exceeds `RotationSpeedClamp`, the native code scales both components by `cap / length`. A nonpositive cap returns zero. There is no elapsed-time factor in the comparison. Diagonal input consumes one shared angular allowance. [Input delivery](#source-delivery) · [Mouse translation](#source-input) · [Rotation clamp](#source-clamp)

| Animation state verified in both game versions | Base cap per update | State sensitivity | Base ceiling at 30 / 60 / 120 updates per second |
|---|---:|---:|---|
| Sprint | 10° | 0.50 | 300 / 600 / 1,200° per second |
| Standing idle aim | 99° | 1.00 | 2,970 / 5,940 / 11,880° per second |
| Prone idle aim | 5° | 0.33 | 150 / 300 / 600° per second |

These are saturation ceilings. The sensitivity column determines how much mouse movement it takes to reach the ceiling. Sprint entry scales both sensitivity and cap using sprint overweight and `SprintSensitivityLowerLimit`. ADS obtains the firearm’s effective aiming sensitivity, which can incorporate the weapon, optic, and selected mode. The controller supplies state-specific values at runtime, including distinct transition values. [Controller field order](#source-statedata) · [Sprint entry](#source-sprint) · [Overweight calculation](#source-overweight) · [Sensitivity selection](#source-mult) · [Firearm sensitivity](#source-scope)

**`0.16.9.5-40743`** — The installed fast controller has the same three cap and sensitivity pairs shown above. Sprint entry scales both fields through `Physical.SprintSensitivity`. During ADS, `ApplyExternalSense` applies the player’s aiming multiplier before the state clamps the vector. Both prone overrides and the mounted rotation path call `MovementState.ClampRotation(Vector3)`. The similarly named `MovementContext.ClampRotation(Vector2)` constrains the resulting orientation and serves a different purpose. [4.1 controller data](#source-oldbundle) · [Sprint scaling](#source-oldscale) · [ADS multiplier](#source-oldmult) · [Shared clamp](#source-oldclamp) · [Prone idle](#source-oldprone) · [Prone movement](#source-oldpronemove) · [Mounted rotation](#source-oldmount)

**Turn allowance.** On 5.0, the sprint fix covers `SprintPlayerState` and `SprintToIdleTransitionState`. The ADS fix checks the local firearm controller’s aiming state. The base, roll, prone and mounted rotation paths use the same budget. The two prone overrides share one native body.

The first eligible clamp starts the frame with `reference FPS × deltaTime` reference updates available. Each clamp applies the live rotation multiplier and state sensitivity, limits the vector to `liveCap × remaining updates`, then deducts `clamped length / liveCap`. Repeated callbacks for the same movement context share the remaining fraction even if the state’s cap changes. If a prone or mounted collision cancels yaw, only the absolute pitch counts against the allowance. [Turning implementation](../Native/FrameSweep.cpp) · [Shared clamp](#source-clamp) · [Prone rotation](#source-prone) · [Mounted rotation](#source-mount)

### 2. Sprint speed through turns

`MovementContext.Rotation` appends `currentYaw − previousYaw` to `_averageRotationX`. `SprintAcceleration(dt)` evaluates `sprintSpeedInertiaCurve` at the **absolute value of the signed average**. A reversal can therefore cancel earlier samples. The acceleration step already uses `dt`. The curve input is the part measured per update. The result is subject to an inertia-dependent floor and other sprint-speed modifiers. [Yaw sample](#source-yaw) · [Moving average](#source-average) · [Sprint calculation](#source-accel) · [Inertia floor](#source-floor)

The December 11 configuration sets `AverageRotationFrameSpan = 60` and gives the curve keys as `(0.3°, 1.0)` and `(1.5°, 0.3)`. Consider a sustained 90°/s turn with one yaw sample per frame. At 60 FPS it produces 1.5° per sample over a one-second window. At 120 FPS it produces 0.75° per sample over half a second. Both are below the base sprint camera cap. This isolates a second cause of FPS dependence. The key values describe the curve before the speed floor and modifiers.

**`0.16.9.5-40743`** — The managed rotation setter records `Yaw - PreviousRotation.x` after accepting the rotation. The installed configuration has the same 60-sample span and both curve keys. Build 40743 evaluates the curve at its upper extreme and multiplies by `2 - Physical.Inertia` inside `SprintAcceleration`. Build 48982 reads a cached floor. A port can normalize the input to the turn curve while retaining each build’s own floor and speed calculation. [4.1 yaw sample](#source-oldyaw) · [4.1 sprint calculation](#source-oldsprint) · [4.1 span](#source-oldspan) · [4.1 curve keys](#source-oldcurve) · [48982 floor](#source-floor)

**Turn history.** Record signed yaw after EFT accepts the rotation, across all movement phases. A fixed-size ring stores cumulative signed yaw at the reference rate. Subtract the reading one window ago from the current total, interpolating when the window starts between ticks. The window spans `AverageRotationFrameSpan` reference ticks. Multiple writes in one frame share its elapsed time. A zero-yaw write ages the window, and frames without rotation writes hold the history. Measure constrained turns along the permitted yaw arc. With unrestricted yaw, the movement states’ relative rotation writes preserve swipes exceeding 180° across EFT’s ±360° wrap. Absolute heading writes use the shortest signed angle between accepted orientations. During sprint acceleration, supply the signed yaw in the window divided by the configured span. EFT takes its absolute value and evaluates the live curve. [Native turn history](../Native/TurnHistory.h) · [Yaw and curve sites](../Native/Native48982.cs)

### 3. Overswing just after entering ADS

The aiming setter initializes a sway blend and chooses a random direction when the calculated sway strength is positive. Weapon weight and handling feed this strength. The blend then fades with time. In the ordinary first-person camera path, the native operation while ADS and the blend are active is equivalent to `swaySpring.velocity += aimSwayDirection × blendValue`. The multiplication uses the live blend value. The recovered C# at this point misleadingly shows the strength field in its place. The native operation has no `dt` multiplier. The mounted camera contains a second copy of the addition. [ADS entry](#source-ads) · [Sway strength](#source-weight) · [Blend timing](#source-blender) · [First-person camera](#source-cam) · [Mounted camera](#source-mounted)

The spring itself advances through fixed ticks. Its entry impulse arrives from the camera update, on a different clock. This explains why the amount of entry wobble can change with render FPS and why doubling FPS does not imply exactly twice the peak angle. A flick after ADS has fully settled exercises a separate motion-response path. [Fixed-tick counter](#source-clock) · [Motion and spring updates](#source-fixed) · [Mounted camera route](#source-route)

**`0.16.9.5-40743`** — `LerpCamera(float dt)` and `MountedWeaponCamera(float dt)` explicitly call `HandsContainer.SwaySpring.ApplyVelocity(_aimSwayDirection * value)`. Here `value` is the fading blend, and `ApplyVelocity(Vector3)` adds its argument directly to spring velocity. The first-person spring advances once per fixed tick. [4.1 ADS entry](#source-oldentry) · [Ordinary camera](#source-oldcamera) · [Mounted camera](#source-oldmountedcamera) · [Spring addition](#source-oldvelocity) · [Fixed-tick loop](#source-oldfixed)

**ADS-entry timing.** Sample the weapon’s randomized direction and fading blend at the reference rate selected for that ADS entry. Before each local sway spring advance, apply the samples due strictly before that tick. The first-person camera then applies samples through the render timestamp, including an entry between ticks. Both calls share the next sample index for that spring and entry. Releasing ADS leaves the rendered impulse in the spring. [ADS entry implementation](../Native/FrameSweep.cpp) · [Fixed-step processing](#source-fixed)

## Reference behavior and validation

**5.0 validation.** The native timing suite covers 30, 60, 120 and alternating FPS. The disposable Unity probe exercises all four fixes on the installed build. [Native inventory](PATCHES.md) · [Timing and binding tests](../Tests/Test-Native.ps1) · [Unity probe](../Tests/NativeProbe.cs)

**In-raid validation for both builds.** A repeated callback must share its frame’s turn allowance. Resuming after a pause must spend only the current input frame’s allowance.

Replay the same **timestamped** mouse displacement at 30, 60, and 120 FPS and with alternating short and long frames. Redistribute the same input over each frame interval. Record actual update times and fixed-tick counts. For each port, compare patched 60 FPS with that build’s own stock 60 FPS first, then compare its patched rates with each other. Record the build, assembly hash, and active client mods alongside each run.

| Test | Measurement and acceptance |
|---|---|
| Sprint and ADS turning | Replay horizontal, vertical, and diagonal turns below and above the cap. Compare accepted total angle and saturated degrees/second. Include overweight sprint, sprint transitions, standing/prone ADS, and two optic sensitivities. The sub-cap gain and diagonal direction should match stock at the reference rate. |
| Sprint speed through turns | Use a steady 90°/s turn below the camera cap, then a reversal and a stop. Log accepted yaw, curve input, effective multiplier and sprint speed over time. Compare the onset and recovery curves as well as steady speed. Repeat with a different load to exercise the floor. |
| ADS entry wobble | Stand still, hold the mouse still, and enter ADS without firing. Hold weapon, pose, initial spring state and entry direction constant, or log the random direction and compare its projected response over repeated trials. Record injected velocity, peak sight angle and settling time. Include a weapon with zero entry sway, mounted ADS, and rapid ADS re-entry. |
| Interaction checks | With all corrections enabled, repeat the turning test while sprinting, then enter ADS. Check ordinary hip-fire turning, fully settled ADS sway, recoil, free look, and other actors for unintended changes. |

Record numerical tolerances alongside the raid measurements, particularly for peak sight angle and settling time during rapid ADS release and re-entry.

## Source references

The 5.0 source locations below point to the release snapshot. Its native DLL differs from the December 11 BE build used for the measurements and patch checks above.

### SPT 5.0.0

Paths are relative to `EFT-Decompiled/1.3.5.1-48982-6fb17acb-SPT-5.0.0/`.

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

### SPT 4.1.6

Paths are relative to `EFT-Decompiled/0.16.9.5-40743-f137e819-SPT-4.1.6/`.

| Reference | File and line |
| --- | --- |
| <a id="source-oldsnapshot"></a>Snapshot fingerprints | `README.md` |
| <a id="source-oldoriginalclamp"></a>Original turn clamp | `Assembly-CSharp-Original/EFT/MovementState.cs:195` |
| <a id="source-oldoriginalsprint"></a>Original sprint calculation | `Assembly-CSharp-Original/EFT/MovementContext.cs:2325` |
| <a id="source-oldoriginalcamera"></a>Original ADS camera | `Assembly-CSharp-Original/EFT/Animations/ProceduralWeaponAnimation.cs:2003` |
| <a id="source-oldscale"></a>Sprint scaling | `Assembly-CSharp-Installed/EFT/MovementContext.cs:4148` |
| <a id="source-oldmult"></a>ADS multiplier | `Assembly-CSharp-Installed/EFT/Player.cs:25207` |
| <a id="source-oldclamp"></a>Shared clamp | `Assembly-CSharp-Installed/EFT/MovementState.cs:203` |
| <a id="source-oldprone"></a>Prone idle | `Assembly-CSharp-Installed/EFT/PronePlayerState.cs:103` |
| <a id="source-oldpronemove"></a>Prone movement | `Assembly-CSharp-Installed/EFT/ProneMovePlayerState.cs:66` |
| <a id="source-oldmount"></a>Mounted rotation | `Assembly-CSharp-Installed/EFT/WeaponMountingStates/IdleWeaponMountingState.cs:362` |
| <a id="source-oldyaw"></a>4.1 yaw sample | `Assembly-CSharp-Installed/EFT/MovementContext.cs:1059` |
| <a id="source-oldsprint"></a>4.1 sprint calculation | `Assembly-CSharp-Installed/EFT/MovementContext.cs:2556` |
| <a id="source-oldentry"></a>4.1 ADS entry | `Assembly-CSharp-Installed/EFT/Animations/ProceduralWeaponAnimation.cs:666` |
| <a id="source-oldcamera"></a>Ordinary camera | `Assembly-CSharp-Installed/EFT/Animations/ProceduralWeaponAnimation.cs:2083` |
| <a id="source-oldmountedcamera"></a>Mounted camera | `Assembly-CSharp-Installed/EFT/Animations/ProceduralWeaponAnimation.cs:1958` |
| <a id="source-oldvelocity"></a>Spring addition | `Assembly-CSharp-Installed/BetterSpring.cs:102` |
| <a id="source-oldfixed"></a>Fixed-tick loop | `Assembly-CSharp-Installed/FirstPersonStrategy.cs:60` |

### 4.1 installation data

These paths are relative to the 4.1 installation used for the original Fika measurements.

| Reference | File and line |
| --- | --- |
| <a id="source-oldbundle"></a>4.1 controller data | `EscapeFromTarkov_Data/StreamingAssets/Windows/assets/content/characters/controllers/player_anim_controller.animatorcontrollerdata.bundle` |
| <a id="source-oldspan"></a>4.1 span | `SPT_Runtime/SPT_Data/database/globals.json:33478` |
| <a id="source-oldcurve"></a>4.1 curve keys | `SPT_Runtime/SPT_Data/database/globals.json:33596` |
