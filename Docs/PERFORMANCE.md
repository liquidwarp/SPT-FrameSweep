# FrameSweep performance on SPT 4.1 and 5.0

After warm-up, FrameSweep added **0 managed bytes per call** for local sprint input and active aim-down-sights (ADS) updates on both SPT 4.1 and 5.0.

## Overhead per call

The measurements cover FrameSweep 1.0.0 on SPT 4.1 Vanilla (EFT 40743, Mono) and FrameSweep 2.0.0 on SPT 5.0 BE `0208cf7` (EFT 48982, IL2CPP). The table gives **additional game-thread time in µs per call** compared with the same game build running without FrameSweep. The modded runs used 60 reference FPS with the fixes enabled. A dash marks an operation measured separately only on 4.1. Small negative differences fall within launch-to-launch timing variation.

| Operation | SPT 4.1 | SPT 5.0 |
| --- | ---: | ---: |
| Local sprint input, including the rotation write | 0.139 | 0.033 |
| Local rotation setter alone | 0.098 | — |
| Non-local rotation setter alone | 0.006 | 0.025 |
| Sprint acceleration, including the curve lookup | 0.003 | — |
| ADS spring tick during entry sway | 0.076 | 0.109 |
| ADS camera update during entry sway | 0.077 | 0.030 |
| ADS spring tick after sway settled | 0.057 | — |
| ADS camera update after sway settled | −0.003 | — |

On 4.1, all eight operations added 0 managed bytes per call after warm-up. On 5.0, the non-local setter also added 0 B. The first local rotation write after replacing a 60-sample turn-history buffer used 560 B with FrameSweep and 48 B on stock, a one-time difference of **512 B**. Subsequent writes used 48 B in both cases.

Both profiles used disposable Windows Unity clients on the same machine. For warm-up, the benchmark ran each operation 1,000 times before measuring time or allocations. It then measured seven batches of 6,000 calls per launch. The reported overhead is the difference between the modded and stock means of two launch medians. The harness used `Stopwatch` for elapsed time and `GC.GetAllocatedBytesForCurrentThread()` for managed allocations.

## Native ADS and sprint input on SPT 5.0

The table gives absolute game-thread time and managed allocation per call after warm-up. The enabled cases used both turn limits and ADS overswing. The disabled cases switched all three off. Sprint-speed correction stayed enabled at 60 reference FPS.

| Operation | Stock µs / B | FrameSweep µs / B |
| --- | ---: | ---: |
| Local sprint input, enabled | 1.012 / 88 | 1.045 / 88 |
| Active ADS spring tick, enabled | 1.062 / 136 | 1.171 / 136 |
| Active ADS camera update, enabled | 1.095 / 88 | 1.125 / 88 |
| Local sprint input, disabled | 0.959 / 88 | 1.034 / 88 |
| ADS spring tick, disabled | 1.067 / 136 | 1.159 / 136 |
| ADS camera update, disabled | 1.078 / 88 | 1.251 / 88 |
| Non-local rotation setter | 0.461 / 88 | 0.486 / 88 |

### Individual updates

With four active ADS spring ticks and one camera update, **p99.9 was 7.6–8.9 µs with FrameSweep and 8.3–8.4 µs on stock**. Across 100,000 updates per configuration, one FrameSweep update and three stock updates reached 1 ms. With ADS settled, FrameSweep measured 8.4–8.5 µs at p99.9 and every update finished within 1 ms.

Each launch warmed up for 2,000 updates, then timed 50,000 updates individually into a preallocated array. All four fixes were enabled. The sprint fixture used zero mouse displacement. The active ADS fixture held the blend at one Unity timestamp, so four 1/60-second spring ticks plus a camera update exercised the active path five times. The settled fixture used an expired fade. These measurements cover game callbacks in a headless client. Player-visible frame times in rendered raids remain unmeasured.

| Workload | Build / launch | p50 (µs) | p99 (µs) | p99.9 (µs) | Maximum (µs) | Updates ≥1 ms | Gen 0 / Gen 2 collections |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Sprint input | Stock 1 | 0.90 | 1.20 | 1.50 | 2846.10 | 1 | 1 / 0 |
| Sprint input | Stock 2 | 0.90 | 1.10 | 1.40 | 2721.40 | 1 | 1 / 0 |
| Sprint input | FrameSweep 1 | 1.10 | 1.30 | 1.60 | 4.00 | 0 | 0 / 0 |
| Sprint input | FrameSweep 2 | 1.10 | 1.30 | 1.70 | 12.10 | 0 | 0 / 0 |
| Active ADS, 1 tick + render | Stock 1 | 2.10 | 2.70 | 4.70 | 583.40 | 0 | 0 / 0 |
| Active ADS, 1 tick + render | Stock 2 | 2.10 | 2.70 | 3.80 | 619.80 | 0 | 0 / 0 |
| Active ADS, 1 tick + render | FrameSweep 1 | 2.30 | 3.80 | 5.80 | 1240.80 | 1 | 0 / 0 |
| Active ADS, 1 tick + render | FrameSweep 2 | 2.30 | 3.10 | 7.30 | 621.80 | 0 | 0 / 0 |
| Active ADS, 4 ticks + render | Stock 1 | 2.40 | 5.10 | 8.40 | 1324.40 | 1 | 0 / 0 |
| Active ADS, 4 ticks + render | Stock 2 | 2.50 | 5.00 | 8.30 | 2258.60 | 2 | 0 / 0 |
| Active ADS, 4 ticks + render | FrameSweep 1 | 2.60 | 5.50 | 8.90 | 183.80 | 0 | 0 / 0 |
| Active ADS, 4 ticks + render | FrameSweep 2 | 2.70 | 5.20 | 7.60 | 1178.50 | 1 | 0 / 0 |
| Settled ADS, 4 ticks + render | Stock 1 | 2.30 | 4.90 | 6.90 | 528.80 | 0 | 0 / 0 |
| Settled ADS, 4 ticks + render | Stock 2 | 2.50 | 4.80 | 5.90 | 491.80 | 0 | 0 / 0 |
| Settled ADS, 4 ticks + render | FrameSweep 1 | 2.50 | 5.30 | 8.40 | 546.80 | 0 | 0 / 0 |
| Settled ADS, 4 ticks + render | FrameSweep 2 | 2.60 | 5.50 | 8.50 | 525.60 | 0 | 0 / 0 |

### SPT 5.0 benchmark binaries

These hashes identify the builds measured before the native DLL was renamed to `Liquidwarp-FrameSweep.Native.dll`.

| File | SHA-256 |
| --- | --- |
| `GameAssembly.dll` | `7A3D51B010301B32A6B92879D86EF1E79B799D41DDAAD92EACE72A11DB7015A3` |
| `Liquidwarp-FrameSweep.dll` | `F51A84505B512CBB26A0B255079EF4B1C998ED135CC3AA50A5A07DAB054AE1BA` |
| Native DLL | `EC9587E69830C6A0D3C4DED1447D06346442F788E37DC7ED3AF6CB362F2160C8` |
