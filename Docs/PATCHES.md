# SPT 5.0 native patches

FrameSweep 2.0.0 targets SPT 5.0 BE (EFT 48982) on Windows x64. At startup, FrameSweep resolves the native entry points through the generated IL2CPP wrappers. It adds each patch's offset to the start of its containing method. For direct calls and tail jumps it computes the expected displacement to the resolved destination, so callers and callees can move independently. [Method resolution](../Native/NativeMethods.cs) · [Native sites](../Native/Native48982.cs) · [C++ implementations](../Native/FrameSweep.cpp)

Before writing any patches, the loader verifies the field offsets, virtual slots, shared prone rotation body, executable addresses and instructions at every live patch site. For prone and mounted turns it checks the stack frame and input storage, the entire skipped clamp branch including the call destination, and the input reloads where execution resumes. For yaw history it checks the rotation setter's frame, saved request and previous yaw operands. A mismatch stops installation. If installation fails partway through, FrameSweep restores the sites it changed. Instructions must still appear at the expected offsets within their methods. Recheck stack layout, register usage and calling conventions when porting to a new EFT build.

## How native instruction replacement works

FrameSweep edits the x64 instructions in the process's loaded copy of `GameAssembly.dll`. The file on disk stays unchanged. Each patch redirects execution from a specific point inside an IL2CPP method to a short block of machine code called an **adapter**.

After validation, [`Native48982.Install`](../Native/Native48982.cs) uses MonoMod to allocate executable memory within 1 GiB of each site. It uses `Iced.Intel` to assemble each adapter at its allocated address. Once all adapters are ready, MonoMod's `PatchData` writes a five-byte `CALL` (`E8`) or `JMP` (`E9`) at each site. The four bytes after the opcode encode the signed distance from the end of that instruction to the adapter. FrameSweep fills unused bytes with `NOP` (`90`) so the surrounding instructions keep their addresses.

### Example — replacing the sprint average read

On build 48982, `MovementContext.SprintAcceleration + 0xEE` reads the stock yaw average into `XMM9`. The replacement fits in the same six bytes. Each `??` below represents a displacement byte calculated at startup.

```asm
; Original
movsd xmm9, qword ptr [rdx+30h]   ; F2 44 0F 10 4A 30

; Patched
jmp   SprintAverage               ; E9 ?? ?? ?? ??
nop                               ; 90
```

The `SprintAverage` adapter checks that execution is on the game thread, `RDX` points to the local player's tracked `MovingAverage`, and the sprint speed fix is enabled. If all three checks pass, it loads the corrected average into `XMM9`. Otherwise it executes the original `movsd`. Both paths jump back to `SprintAcceleration + 0xF4`, immediately after the six replaced bytes. EFT then applies its own speed curve, inertia floor and acceleration.

### Calling a C++ replacement

The sprint read runs entirely in the adapter. Other sites need a function from [`FrameSweep.Native.dll`](../Native/FrameSweep.cpp). Their adapters gather arguments from the registers or stack slots EFT uses at that point in the method.

For example, the patched `CALL` to the `SpringTick` adapter saves the return address in EFT. The adapter keeps the spring in `RCX` and the time step in `XMM1`, copies the camera from `RBX` to `R8`, and puts the remaining tick count (`ESI - EDI`) in `R9D`. It then jumps to the C++ `SpringTick` function, which samples ADS sway, calls the original `BetterSpring.Process`, and returns directly to EFT.

For prone and mounted turns, a second `JMP` immediately after the patched `CALL` skips the original clamp branch on return. EFT resumes where it reloads the input that the replacement adjusted on the stack.

## Harmony compatibility

Harmony prefixes, postfixes and finalizers wrap a method at its entry. FrameSweep redirects instructions farther inside the body. If a prefix skips the original method, the FrameSweep sites in that body do not run. Likewise, a patch on `MovementState.ClampRotation` only sees calls that still reach it. FrameSweep calculates eligible local sprint and ADS turns itself.

The adapters depend on the stack layout of three methods. FrameSweep reads the original prologue of each from the on-disk `GameAssembly.dll` at the method's resolved RVA. It checks the first 15 bytes of the shared prone `Rotate` body, 16 bytes of mounted `Rotate` and 9 bytes of `MovementContext.set_Rotation`. Every patch site and all other guarded instructions, including the prone input stores, are checked in memory.

This lets Harmony install before or after FrameSweep. FrameSweep assumes entry hooks preserve the original stack layout when they run the body. It cannot detect an incompatible in-memory edit confined to those prologues.

## Patch inventory

| Feature | Patched code | Behavior |
| --- | --- | --- |
| Sprint and ADS turn limits | The virtual `Player.Rotate` call inside `MoveInputTranslator.TranslateAxes`, the base and roll clamp calls, and the prone and mounted clamp-or-ignore branches | Local mouse input uses the live sensitivity and a shared angular allowance for the rendered frame. Each collidable rotation keeps its own refundable yaw charge until the collision test finishes. Both prone states share a native implementation. |
| Collision and relative turns | Four relative writes to `MovementContext.Rotation` | The prone and mounted callers pass their final yaw to the replacement. A collision that discards yaw refunds that part of the turn allowance. The four writers mark relative changes for the duration of the original setter. |
| Sprint speed through turns | The `MovingAverage.AddValue` call in `MovementContext.set_Rotation` and the inlined average read in `SprintAcceleration` | EFT supplies the accepted yaw at the native history-write site. Local writes update a reference-rate ring, and non-local writes go directly to the stock method. EFT maintains its stock history and applies its own curve, inertia floor and acceleration. |
| ADS overswing | The sway blend reset in the aiming setter, the blend-weight branches in `LerpCamera` and `MountedWeaponCamera`, and one `BetterSpring.Process` call in each of the first-person, mounting and stationary strategies | Both cameras check aiming and blindfire before the hook. Each fixed tick consumes samples due before its advance. The camera delivers any remaining samples through render time, including the last impulse if the fade ended between ticks. A blend restart resets the cursor even when two entries share a timestamp. Each entry uses the reference FPS from its first sample. |

## Verification

The offline suite uses the 48982 reference layout to verify the installed instructions. It changes clamp calls and stack operands in memory to exercise rejection, simulates independent method moves and checks the compiled C++ calling convention, turn budgets and ADS impulses across frame schedules. The disposable Unity probe exercises live method resolution, rejection of incorrect offsets and gameplay with the fixes enabled and disabled. Its test-only hooks use SPT's `ModulePatch` as each fixture becomes ready. [Offline checks](../Tests/Test-Native.ps1) · [Unity probe](../Tests/NativeProbe.cs)

The probe runs the gameplay checks twice. The first run adds a rotation setter prefix and prone and mounted postfixes after FrameSweep installs. The second restores the original sites, enables those hooks and reruns the FrameSweep installer. The offline suite changes the simulated disk and memory images independently to verify that only the prologue checks tolerate live changes.

`Tests\Invoke-NativeProbe.ps1 -PrepareOnly` verifies the copied runtime against the selected installation and compiles the fixture without starting Unity. Every run restores the source configuration in the copy before hashing, refreshes changed or missing inputs, then disables interop regeneration in the copy. If extra files in a tracked folder still cause a mismatch after copying, preparation stops. [Runtime checks](../Tests/ProbeInputs.ps1)

For a client with relocated methods, run `Tests\Invoke-NativeProbe.ps1 -SPTPath <client> -LiveOnly` to skip the offline reference suite and test the addresses resolved by IL2CPP.
