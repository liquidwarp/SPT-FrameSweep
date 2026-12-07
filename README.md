# FrameSweep

FrameSweep makes movement and aiming consistent across frame rates. 

## Sprint turn limit

EFT limits how far you can turn per mouse update while sprinting. Before overweight adjustments, the cap is 10° per update. With one update per frame, a fast swipe can turn twice as far in one second at 120 FPS as it can at 60 FPS.

FrameSweep scales the current cap using the formula `cap × reference FPS × frame duration in seconds`. With the base sprint cap and a 60 FPS reference, that gives the following limits.

| Actual FPS | Stock maximum turn per second | FrameSweep allowance per frame | FrameSweep maximum turn per second |
| ---: | ---: | ---: | ---: |
| 30 | 300° | 20° | 600° |
| 60 | 600° | 10° | 600° |
| 120 | 1,200° | 5° | 600° |

EFT applies sensitivity before the cap, so small mouse movements retain their usual feel. Horizontal and vertical movement share the allowance. If the game processes mouse input twice in one frame, the second update can use only the angle left after the first. The fix also covers the transition out of sprint.

## ADS turn limit

When aiming down sights (ADS), EFT uses the current movement state's turn cap. The effect is easiest to feel when aiming from prone at rest, where the cap is just 5° per update. A fast swipe can turn up to 150° per second at 30 FPS or 600° per second at 120 FPS. Standing idle aim has a 99° cap, so it takes a much faster swipe to reach it.

FrameSweep applies the same time scaling to the active state's cap. At a 60 FPS reference, prone idle aim allows **300° per second** at either frame rate. Weapon, optic, and stance sensitivity still determine how much mouse movement it takes to reach that limit.

## Sprint speed through turns

Even below the turn cap, rounding the same corner can cost more sprint speed at low FPS. EFT feeds its sprint speed curve the average horizontal angle turned over the last 60 rotation samples by default. At 30 FPS, a steady 90°-per-second turn produces 3° per sample, and those samples cover two seconds. At 120 FPS, the same turn produces only 0.75° per sample, and the history covers half a second.

FrameSweep records the horizontal rotation EFT actually accepts and samples that history at the reference rate. At a 60 FPS reference, the default window covers one second, and that sustained turn gives the curve **1.5° per sample** at either frame rate. Left and right turns count in opposite directions, so reversing a turn can cancel part of the earlier movement. EFT applies its usual inertia floor and acceleration to the result.

## ADS overswing

When you raise a weapon to aim, EFT picks a sway direction. During the brief fade that follows, every first-person camera update gives the weapon's sway spring a progressively weaker push in that direction. More frames during the fade mean more pushes, so the sights can swing farther at high FPS even with the mouse still.

FrameSweep times those pushes from the moment you enter ADS. At a 60 FPS reference, the first is due immediately, the next about 16.7 milliseconds later, and so on. The camera and the spring's fixed physics updates share a record of the next push due. A slow frame can deliver several pushes across its physics steps, while a fast frame may have none due. Each push reaches the spring once, including the initial push from a quick ADS tap between physics steps.