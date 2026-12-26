# FrameSweep

FrameSweep makes movement and aiming consistent across frame rates. 

Credit: Jbobyh on https://www.youtube.com/watch?v=RgwlELSofV4

## Native patches

FrameSweep targets SPT on Windows x64. The native [patches](Docs/PATCHES.md) were tested on EFT build **48982**.

FrameSweep locates the game methods at startup, so updates can move them without requiring a new release. It checks the instructions inside each method, the functions they call, and the field offsets and virtual slots it uses. If a check fails, FrameSweep logs the mismatch and leaves all fixes disabled.

## Sprint turn limit

EFT limits sprint turns to 10° per mouse update. With one update per frame, a fast swipe can turn twice as far in one second at 120 FPS as it can at 60 FPS.

| Actual FPS | Stock maximum turn per second | FrameSweep allowance per frame | FrameSweep maximum turn per second |
| ---: | ---: | ---: | ---: |
| 30 | 300° | 20° | 600° |
| 60 | 600° | 10° | 600° |
| 120 | 1,200° | 5° | 600° |

## ADS turn limit (mostly prone)

EFT uses a turn cap for the current movement state. The effect is easiest to feel when aiming from prone at rest, where the cap is just 5° per update. Standing idle aim has a 99° cap, so you're unlikely to notice it there.

| Actual FPS | Stock maximum turn per second | FrameSweep allowance per frame | FrameSweep maximum turn per second |
| ---: | ---: | ---: | ---: |
| 30 | 150° | 10° | 300° |
| 60 | 300° | 5° | 300° |
| 120 | 600° | 2.5° | 300° |

## Sprint speed through turns

EFT reduces your speed when turning while sprinting. By default, it averages horizontal turn angles over the last 60 rotation samples. The example assumes a steady 90° turn per second.

| Actual FPS | Stock angle per sample | Stock history window | FrameSweep angle per sample | FrameSweep history window |
| ---: | ---: | ---: | ---: | ---: |
| 30 | 3° | 2 s | 1.5° | 1 s |
| 60 | 1.5° | 1 s | 1.5° | 1 s |
| 120 | 0.75° | 0.5 s | 1.5° | 1 s |

## ADS overswing

During the ADS animation, every update gives the weapon's sway spring a progressively weaker push. More frames during the fade mean more pushes, so the sights can swing farther at high FPS.

| Actual FPS | Stock sway samples in 100 ms | FrameSweep sway samples in 100 ms (60 FPS reference) |
| ---: | ---: | ---: |
| 30 | 3 | 6 |
| 60 | 6 | 6 |
| 120 | 12 | 6 |
