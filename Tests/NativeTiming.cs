using System;
using System.Runtime.InteropServices;

// Exercise the shipped Windows x64 C++ ABI with the same argument and field layouts
// as build 48982. The disposable Unity probe separately drives the patched callers.
public static unsafe class NativeTiming
{
    [StructLayout(LayoutKind.Sequential)] struct Vec2 { public float X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Vec3 { public float X, Y, Z; }
    [StructLayout(LayoutKind.Sequential)] struct Timing
    {
        public double Start, End;
        public float Entry, Initial, Speed;
        public int Fps;
    }

    static delegate* unmanaged<Vec3*, nint, Vec3*, nint, Vec3*> clamp;
    static delegate* unmanaged<nint, Vec2*, byte, float*, void> clampCollidable;
    static delegate* unmanaged<nint, Vec2, float, float, void> settle;
    static nint state, context;
    static int frame;
    static float seconds;
    static double fixedTime, renderTime;
    static nint world;
    static double* ring;
    static int binds, adsReads, aimingReads, mouseReads, stockWrites;
    static double lastStockDelta;
    static int springTicks;
    static nint lastSpring, lastSpringMethod;
    static float lastStep, velocityAtTick;

    [StructLayout(LayoutKind.Explicit, Size = 40)] struct Shared
    {
        [FieldOffset(0)] public nuint StackLow;
        [FieldOffset(8)] public nuint StackHigh;
        [FieldOffset(16)] public nint Stock;
        [FieldOffset(24)] public double Average;
        [FieldOffset(32)] public int Enabled;
        [FieldOffset(36)] public int Fps;
    }
    [UnmanagedCallersOnly] static int FrameCount() => frame;
    [UnmanagedCallersOnly] static float DeltaTime() => seconds;
    [UnmanagedCallersOnly] static double FixedTime() => fixedTime;
    [UnmanagedCallersOnly] static double* Bind(nint stock, int span)
    {
        new Span<double>(ring, span + 1).Clear();
        binds++;
        return ring;
    }
    [UnmanagedCallersOnly] static void StockYaw(nint stock, double delta, nint method)
    {
        stockWrites++;
        lastStockDelta = delta;
    }
    [UnmanagedCallersOnly] static void ReadWorld(nint field, nint* result) { adsReads++; *result = world; }
    [UnmanagedCallersOnly] static byte CameraAiming(nint camera, nint method) { aimingReads++; return 1; }
    [UnmanagedCallersOnly] static double RenderTime() => renderTime;
    [UnmanagedCallersOnly] static void SetBlend(nint blend, float value, nint method)
    {
        *(float*)(blend + 0x18) = value;
    }
    static float accepted;

    [UnmanagedCallersOnly] static float Gain(nint player, nint method) => 1;
    [UnmanagedCallersOnly] static byte Assignable(nint parent, nint klass) => 1;
    [UnmanagedCallersOnly] static void SetRotation(nint ctx, Vec2 value, nint method) {}
    [UnmanagedCallersOnly] static void ProcessSpring(nint spring, float dt, nint method)
    {
        springTicks++;
        lastSpring = spring;
        lastSpringMethod = method;
        lastStep = dt;
        velocityAtTick = *(float*)(spring + 0x1C);
    }
    [UnmanagedCallersOnly] static Vec3* Stock(Vec3* result, nint s, Vec3* delta, nint method)
    {
        *result = new Vec3 { X = -1 };
        return result;
    }
    [UnmanagedCallersOnly] static nint Hands(nint player, nint method)
    {
        mouseReads++;
        return *(nint*)(player + 0x68);
    }
    [UnmanagedCallersOnly] static byte Aim(nint hands, nint method) => 1;
    [UnmanagedCallersOnly] static void Rotate(nint player, Vec2 delta, byte ignore, nint method)
    {
        Vec3 input = new Vec3 { X = delta.X, Y = delta.Y }, result;
        clamp(&result, state, &input, 0);
        accepted = result.X < 0 ? -1 : MathF.Sqrt(result.X * result.X + result.Y * result.Y);
    }
    [UnmanagedCallersOnly] static void BlockYaw(nint player, Vec2 delta, byte ignore, nint method)
    {
        float refund;
        clampCollidable(state, &delta, ignore, &refund);
        // A second Rotate completes inside the outer collision callback.
        Vec2 nested = default;
        float innerRefund;
        clampCollidable(state, &nested, 0, &innerRefund);
        settle(context, nested, innerRefund, 0);
        settle(context, new Vec2 { Y = delta.Y }, refund, 0);
    }
    static void Close(float actual, float expected, string label)
    {
        if (!float.IsFinite(actual) || Math.Abs(actual - expected) > 0.001f)
            throw new Exception($"{label} expected {expected}, got {actual}");
    }
    public static void Check(string path)
    {
        nint lib = NativeLibrary.Load(path);
        nint Export(string name) => NativeLibrary.GetExport(lib, name);
        var init = (delegate* unmanaged<nint*, void>)Export("FrameSweep_Initialize_v5");
        var translate = (delegate* unmanaged<nint, Vec2, byte, nint, void>)Export("MouseRotate");
        var samples = (delegate* unmanaged<nint, nint, Timing*, byte, void>)Export("ApplySamples");
        clamp = (delegate* unmanaged<Vec3*, nint, Vec3*, nint, Vec3*>)Export("Clamp");
        clampCollidable = (delegate* unmanaged<nint, Vec2*, byte, float*, void>)Export("ClampCollidable");
        settle = (delegate* unmanaged<nint, Vec2, float, float, void>)Export("SetCollidableRelative");
        double* buffer = stackalloc double[61];
        ring = buffer;
        Shared shared = default;
        const int firstPersonClass = 1, mountingClass = 2, stationaryClass = 3, firearmClass = 4;
        nint* bindings = stackalloc nint[] {
            (nint)(delegate* unmanaged<Vec3*, nint, Vec3*, nint, Vec3*>)&Stock,
            (nint)(delegate* unmanaged<nint, nint, float>)&Gain,
            (nint)(delegate* unmanaged<nint, Vec2, nint, void>)&SetRotation,
            (nint)(delegate* unmanaged<nint, float, nint, void>)&ProcessSpring,
            (nint)(delegate* unmanaged<nint, nint, byte>)&Assignable,
            0, // SprintClass
            0, // TransitionClass
            firearmClass,
            (nint)(delegate* unmanaged<nint, nint*, void>)&ReadWorld,
            0, // WorldField
            (nint)(delegate* unmanaged<nint, nint, byte>)&CameraAiming,
            firstPersonClass,
            mountingClass,
            stationaryClass,
            (nint)(delegate* unmanaged<nint, double, nint, void>)&StockYaw,
            (nint)(delegate* unmanaged<int>)&FrameCount,
            (nint)(delegate* unmanaged<float>)&DeltaTime,
            (nint)(delegate* unmanaged<double>)&FixedTime,
            (nint)(delegate* unmanaged<double>)&RenderTime,
            (nint)(&shared),
            (nint)(delegate* unmanaged<nint, int, double*>)&Bind
        };
        init(bindings);
        nuint stackAddress = (nuint)(&shared);
        if (shared.StackLow == 0 || stackAddress < shared.StackLow || stackAddress >= shared.StackHigh)
            throw new Exception("Native initializer did not capture the calling thread's stack bounds.");
        byte* storage = stackalloc byte[0x2000];
        new Span<byte>(storage, 0x2000).Clear();
        state = (nint)storage;
        context = state + 0x100;
        nint klass = state + 0x200, camera = state + 0x800, spring = state + 0xD00;
        world = state + 0xE00;
        nint player = state + 0x1200, strategy = state + 0x1F00;
        *(nint*)(world + 0x10) = *(nint*)(player + 0x10) = *(nint*)(camera + 0x10) = 1;
        *(nint*)(player + 0x60) = context;
        *(byte*)(player + 0xCA1) = 1;
        *(nint*)(player + 0x68) = player;
        *(nint*)player = klass;
        *(nint*)(klass + 0xB78) = (nint)(delegate* unmanaged<nint, nint, nint>)&Hands;
        *(nint*)(klass + 0x6C8) = (nint)(delegate* unmanaged<nint, nint, byte>)&Aim;
        *(nint*)(world + 0x230) = player;
        *(nint*)(player + 0x3C0) = camera;
        *(nint*)(camera + 0x488) = strategy;
        *(nint*)(camera + 0x3B8) = 1;
        *(nint*)strategy = firstPersonClass;
        *(nint*)(state + 0x48) = context;
        *(float*)(state + 0x30) = 1;
        *(float*)(state + 0x40) = 10;
        *(nint*)(klass + 0x5C8) = (nint)(delegate* unmanaged<nint, Vec2, byte, nint, void>)&Rotate;
        *(Vec3*)(camera + 0x300) = new Vec3 { X = 1 };
        const int speed = 1, sprint = 2, adsTurn = 4, overswing = 8;
        shared.Enabled = speed | sprint | adsTurn | overswing;
        foreach (int fps in new[] { 30, 60, 120, 0 }) {
            foreach (int reference in new[] { 30, 60, 144 }) {
                float total = 0;
                int ticks = 0;
                var time = new Timing { Entry = frame + 1, Initial = 1, Speed = 2, Fps = reference };
                *(Vec3*)(spring + 0x1C) = default;
                double origin = time.Entry;
                for (int t = 0; t < 120;) {
                    int length = fps == 0 ? (t % 4 == 0 ? 1 : 3) : 120 / fps;
                    seconds = length / 120f;
                    shared.Fps = reference;
                    frame++;
                    translate(player, new Vec2 { X = 0.6f, Y = 0.8f }, 0, klass);
                    total += accepted;
                    translate(player, new Vec2 { X = 600, Y = 800 }, 0, klass);
                    total += accepted;
                    t += length;
                    while ((ticks + 1) * 120 <= t * 50) {
                        time.Start = origin + ticks / 50.0;
                        time.End = origin + ++ticks / 50.0;
                        samples(camera, spring, &time, 0);
                    }
                    time.Start = origin + ticks / 50.0;
                    time.End = origin + t / 120.0;
                    samples(camera, spring, &time, 1);
                    samples(camera, spring, &time, 1);
                }
                Close(total, 10 * reference, "saturated turn over one second");
                Close(*(float*)(spring + 0x1C), 0.5f + reference / 4f, "ADS fade across fixed ticks and renders");
            }
        }
        frame++;
        shared.Fps = 60;
        seconds = 1f / 60;
        *(nint*)(klass + 0x5C8) = (nint)(delegate* unmanaged<nint, Vec2, byte, nint, void>)&BlockYaw;
        translate(player, new Vec2 { X = 8, Y = 6 }, 0, klass);
        translate(player, new Vec2 { X = 50 }, 1, klass);
        *(nint*)(klass + 0x5C8) = (nint)(delegate* unmanaged<nint, Vec2, byte, nint, void>)&Rotate;
        translate(player, new Vec2 { Y = 100 }, 0, klass);
        Close(accepted, 4, "blocked diagonal charges only six degrees of pitch across nested and ignored rotations");
        Console.WriteLine("PASS  nested collision refund and ignored clamp");
        shared.Enabled = speed | overswing;
        int reads = mouseReads;
        translate(player, new Vec2 { X = 100 }, 0, klass);
        Close(accepted, -1, "disabled stock route");
        if (mouseReads != reads) throw new Exception("Disabled turn fixes queried the hands controller");
        foreach (int turnSwitch in new[] { sprint, adsTurn }) {
            frame++;
            shared.Enabled = speed | overswing | turnSwitch;
            translate(player, new Vec2 { X = 100 }, 0, klass);
            Close(accepted, 10, "each turn switch independently enables correction");
        }
        Console.WriteLine("PASS  native turn budget and ADS impulse at 30, 60, 120 and alternating FPS");
        nint destroyedFirearm = state + 0x1F20;
        *(nint*)destroyedFirearm = klass; // The IL2CPP wrapper survives with a null Unity object pointer.
        *(nint*)(player + 0x68) = destroyedFirearm;
        shared.Enabled = adsTurn;
        frame++;
        translate(player, new Vec2 { X = 100 }, 0, klass);
        Close(accepted, -1, "destroyed firearm takes the stock route");

        var record = (delegate* unmanaged<nint, double, nint, Vec2, void>)Export("RecordYaw");
        nint average = state + 0x500;
        *(int*)(average + 0x10) = 60;
        *(Vec2*)(context + 0x14C) = new Vec2 { X = -360, Y = 360 };
        seconds = 1f / 120;
        foreach (int reference in new[] { 30, 120, 144, 60 }) {
            shared.Fps = reference;
            for (int i = 0; i < 360; i++) {
                frame++;
                record(average, 0.25, context, default);
                record(average, 0.50, context, default);
            }
            Close((float)shared.Average, 90f / reference, "same-frame writes and live reference rate");
        }
        average += 0x40;
        *(int*)(average + 0x10) = 2;
        *(Vec2*)(context + 0x14C) = new Vec2 { X = -140, Y = 140 };
        frame++;
        record(average, 260, context, new Vec2 { X = -130 });
        Close((float)shared.Average, 130, "restricted yaw follows the permitted arc");
        seconds = 0;
        frame++;
        record(average, -260, context, new Vec2 { X = 130 });
        Close((float)shared.Average, 130, "paused frame");
        if (binds != 2 || stockWrites != 2882 || lastStockDelta != -260) throw new Exception("Stock history forwarding");
        Console.WriteLine("PASS  native yaw history, average replacement and stock sample forwarding");

        var sampleAds = (delegate* unmanaged<nint, nint, int, float, byte>)Export("SampleAds");
        nint blender = state + 0x600;
        *(nint*)(camera + 0x310) = blender;
        *(byte*)(camera + 0x175) = 1;
        *(float*)(camera + 0x2FC) = 1;
        renderTime = fixedTime = 10;

        *(float*)(blender + 0x14) = 9.97f;
        *(float*)(blender + 0x18) = 1;
        *(float*)(blender + 0x1C) = 100;
        *(Vec3*)(spring + 0x1C) = default;
        shared.Enabled = speed | sprint | adsTurn;
        if (sampleAds(camera, spring, 0, 0) != 0 || sampleAds(camera, spring, 2, 0.02f) != 0 || adsReads != 0)
            throw new Exception("Disabled overswing did not bypass both sampling paths");
        shared.Enabled |= overswing;
        sampleAds(camera, spring, 2, 0.02f);
        sampleAds(camera, spring, 1, 0.02f);
        Close(*(float*)(spring + 0x1C), 1, "batch straddles the fade");
        fixedTime += 1;
        int before = adsReads;
        sampleAds(camera, spring, 1, 0.02f);
        if (adsReads != before) throw new Exception("Settled spring entered managed code");
        *(float*)(blender + 0x14) = 10.99f;
        sampleAds(camera, spring, 1, 0.02f);
        Close(*(float*)(spring + 0x1C), 2, "new ADS entry after settlement");
        if (adsReads != before + 1) throw new Exception("New ADS entry missed");
        var restart = (delegate* unmanaged<nint, float, nint, void>)Export("RestartSwayBlend");
        *(nint*)(klass + 0x1A8) = (nint)(delegate* unmanaged<nint, float, nint, void>)&SetBlend;
        restart(blender, 0.75f, klass);
        sampleAds(camera, spring, 1, 0.02f);
        sampleAds(camera, spring, 1, 0.02f);
        Close(*(float*)(spring + 0x1C), 2.75f, "new entry at identical timestamp delivered once");

        // A different blend at the same timestamp starts a new sequence too.
        nint replacement = state + 0x700;
        *(float*)(replacement + 0x14) = 10.99f;
        *(float*)(replacement + 0x18) = 0.5f;
        *(float*)(replacement + 0x1C) = 100;
        *(nint*)(camera + 0x310) = replacement;
        sampleAds(camera, spring, 1, 0.02f);
        Close(*(float*)(spring + 0x1C), 3.25f, "replaced blend at identical timestamp starts a new sequence");
        restart(blender, 1, klass);
        sampleAds(camera, spring, 1, 0.02f);
        Close(*(float*)(spring + 0x1C), 3.25f, "only the current blend restarts the cursor");
        *(nint*)(camera + 0x310) = blender;

        // Select 30 Hz at the first render. Keep that cadence through a live
        // reference-rate change while reading the edited blend on the next call.
        shared.Fps = 30;
        renderTime = fixedTime = 12;
        *(float*)(blender + 0x14) = 12;
        *(float*)(blender + 0x18) = 1;
        *(float*)(blender + 0x1C) = 0;
        *(Vec3*)(spring + 0x1C) = default;
        int fixedAimingReads = aimingReads;
        sampleAds(camera, spring, 0, 1);
        shared.Fps = 120;
        *(float*)(blender + 0x18) = 0.5f;
        renderTime += 0.04;
        sampleAds(camera, spring, 0, 0.5f);
        Close(*(float*)(spring + 0x1C), 1.5f, "entry cadence and live blend at render time");
        if (fixedAimingReads == 0 || aimingReads != fixedAimingReads)
            throw new Exception("Expected only fixed ticks to query camera aiming");
        if (binds != 2) throw new Exception("An ADS callback rebound the history buffer");
        Console.WriteLine("PASS  ADS fade expiry, same-time re-entry, live blend and per-entry rate");

        // A sample exactly on the fixed boundary belongs to the render call.
        var tick = (delegate* unmanaged<nint, float, nint, int, void>)Export("SpringTick");
        shared.Fps = 64;
        const float step = 1f / 64;
        fixedTime = renderTime = 14;
        *(float*)(blender + 0x14) = 14 - step;
        *(float*)(blender + 0x18) = 1;
        *(Vec3*)(spring + 0x1C) = default;
        tick(spring, step, camera, 1);
        if (springTicks != 1 || lastSpring != spring || lastSpringMethod != 0 || lastStep != step)
            throw new Exception("SpringTick did not forward the original spring and step exactly once");
        Close(velocityAtTick, 1, "sample applied before stock spring processing");
        sampleAds(camera, spring, 0, 1);
        sampleAds(camera, spring, 0, 1);
        Close(*(float*)(spring + 0x1C), 2, "render consumes the boundary sample only once");
        shared.Enabled &= ~overswing;
        fixedTime += 2 * step;
        tick(spring, step, camera, 1);
        if (springTicks != 2) throw new Exception("Disabled overswing must still advance the spring");
        Close(velocityAtTick, 2, "disabled overswing forwards without sampling");
        Console.WriteLine("PASS  fixed spring forwarding and shared fixed/render boundary");
    }
}
