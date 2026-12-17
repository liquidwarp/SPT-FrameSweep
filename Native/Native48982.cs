using System;
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Iced.Intel;
using MonoMod.Core.Platforms;
using static Iced.Intel.AssemblerRegisters;

namespace Liquidwarp.FrameSweep;

// Adapters for the SPT-installed Windows x64 client.
// Every expected byte is validated before redirecting the first call.
internal static unsafe class Native48982
{
    private const int Low = 0, High = 8, Stock = 16, Average = 24, Enabled = 32, ReferenceFps = 36;
    [Flags]
    internal enum Fix { SprintSpeed = 1, SprintTurning = 2, AdsTurning = 4, AdsOverswing = 8 }
    // The second incoming argument's home slot is unused in both 48982 Rotate bodies.
    // Offsets are relative to RSP inside the body, before another CALL pushes its return address.
    private const int ProneRefund = 0xB8, MountedRefund = 0x108;

    [StructLayout(LayoutKind.Explicit)]
    internal struct Inputs
    {
        [FieldOffset(Low)] public nuint StackLow;
        [FieldOffset(High)] public nuint StackHigh;

        [FieldOffset(Stock)] public nint StockAverage;
        [FieldOffset(Average)] public double CorrectedAverage;
        [FieldOffset(Enabled)] public volatile Fix EnabledFixes;
        [FieldOffset(ReferenceFps)] public volatile int Fps;
    }

    private static readonly Inputs[] Storage = GC.AllocateArray<Inputs>(1, pinned: true);
    internal static ref Inputs Data => ref Storage[0];

    private sealed class Site(int method, int offset, byte[] expected, Action<Assembler, ulong> emit, bool call, int resumeDelta)
    {
        public int Method { get; } = method;
        public int Offset { get; } = offset;
        public bool Call { get; } = call;
        public int ResumeDelta { get; } = resumeDelta;
        public int Rva => checked(Method + Offset);
        internal readonly Action<Assembler, ulong> Emit = emit;
        internal readonly byte[] Expected = expected;
        internal readonly byte[] Jump = new byte[expected.Length];
        internal IAllocatedMemory? Fragment;
        internal bool Installed;

        internal Site(int method, int offset, string bytes, Action<Assembler, ulong> emit, bool call = false, int resumeDelta = 0)
            : this(method, offset, Convert.FromHexString(bytes), emit, call, resumeDelta) { }

        // A direct call or tail jump can move independently of its destination.
        // Reconstruct its exact original bytes for both validation and rollback.
        internal Site(int method, int offset, int target, Action<Assembler, ulong> emit, bool call = true)
            : this(method, offset, new byte[5], emit, call, 0)
        {
            Expected[0] = call ? (byte)0xE8 : (byte)0xE9;
            BitConverter.TryWriteBytes(Expected.AsSpan(1), checked(target - Rva - 5));
        }
    }

    private static Site[] CreateSites(NativeMethods m) =>
    [
        new(m.SprintAcceleration, 0xEE, "F2440F104A30", SprintAverage),
        new(m.SetRotation, 0x1F2, m.AddValue, (a, _) => RecordYaw(a, (ulong)(_image + m.AddValue))),
        new(m.TranslateAxes, 0x157, "498B81C80500004D8B89D0050000FFD0", Forward("MouseRotate"), call: true),
        new(m.Rotate, 0x4B, m.Clamp, Forward("Clamp")),
        new(m.Prone, 0x2B, "4584C07547F30F104C2444", (a, _) => ClampCollidable(a, 0x40, r8b, ProneRefund), call: true, resumeDelta: 0x4C),
        new(m.Mounted, 0x1B1, "4084FF7546F30F104D9B", (a, _) => ClampCollidable(a, 0x30, dil, MountedRefund), call: true, resumeDelta: 0x4B),
        new(m.Roll, 0x4B, m.Clamp, Forward("Clamp")),
        new(m.Rotate, 0x123, m.SetRotation, Forward("SetRelative"), call: false),
        new(m.Roll, 0xBB, m.SetRotation, Forward("SetRelative"), call: false),
        new(m.Prone, 0x20C, m.SetRotation, (a, _) => SetCollidableRelative(a, ProneRefund, xmm6)),
        new(m.Mounted, 0x4E9, m.SetRotation, (a, _) => SetCollidableRelative(a, MountedRefund, xmm8)),
        new(m.FirstPerson, 0x33C, m.ProcessSpring, SpringTick),
        new(m.Mounting, 0x296, m.ProcessSpring, SpringTick),
        new(m.Stationary, 0x255, m.ProcessSpring, SpringTick),
        new(m.SetAiming, 0xA2, "498B80A80100004D8B80B0010000FFD0", Forward("RestartSwayBlend"), call: true),
        new(m.LerpCamera, 0x350, "410F2FF87679", (a, site) => CameraImpulse(a, site, rbx, xmm7, xmm8)),
        new(m.MountedCamera, 0xD9B, "450F2FC37679", (a, site) => CameraImpulse(a, site, rdi, xmm8, xmm11))
    ];

    private static Site[] Sites = [];
    private static nint _image;

    // R11 is dead across these sites. Reject other threads before reading game-thread state.
    // Each outgoing path either recreates the original flags or leads to code that sets them.
    private static void MatchOwner(Assembler a, AssemblerRegister64 owner, int field, Label other)
    {
        fixed (Inputs* inputs = Storage) a.mov(r11, (ulong)inputs);
        a.cmp(rsp, __qword_ptr[r11 + Low]);
        a.jb(other);
        a.cmp(rsp, __qword_ptr[r11 + High]);
        a.jae(other);
        a.cmp(owner, __qword_ptr[r11 + field]);
        a.jne(other);
    }

    private static void SprintAverage(Assembler a, ulong site)
    {
        var stock = a.CreateLabel();
        MatchOwner(a, rdx, Stock, stock);
        a.test(__dword_ptr[r11 + Enabled], (int)Fix.SprintSpeed);
        a.je(stock);
        a.movsd(xmm9, __qword_ptr[r11 + Average]);
        a.jmp(site + 6);
        a.Label(ref stock);
        a.movsd(xmm9, __qword_ptr[rdx + 0x30]);
        a.jmp(site + 6);
    }

    private static void RecordYaw(Assembler a, ulong addValue)
    {
        // Stock passes the MovingAverage in RCX and the accepted delta in XMM1.
        // RBX is the context. XMM6 holds the original request, including unwrapped yaw.
        var stock = a.CreateLabel();
        a.mov(rax, __qword_ptr[rbx + 0x40]);
        a.test(rax, rax);
        a.je(stock);
        a.cmp(__byte_ptr[rax + 0xCA1], 0); // Player.IsYourPlayer
        a.je(stock);
        a.mov(r8, rbx);
        a.movss(xmm0, __dword_ptr[rsp + 8 + 0xD8]); // PreviousRotation.x at the stock subtraction
        a.unpcklps(xmm0, xmm6);
        a.movq(r9, xmm0);
        a.mov(rax, (ulong)NativeApi.Export("RecordYaw"));
        a.jmp(rax);
        a.Label(ref stock);
        a.jmp(addValue);
    }

    private static Action<Assembler, ulong> Forward(string export) => (a, _) =>
    {
        a.mov(r11, (ulong)NativeApi.Export(export));
        a.jmp(r11);
    };

    private static void ClampCollidable(Assembler a, int delta, AssemblerRegister8 ignore, int refund)
    {
        // Adjust the caller's input in place, then resume at EFT's existing load of that input.
        // Tail jump so exceptions from EFT unwind through the original Rotate frame.
        a.mov(rcx, rbx);
        a.lea(rdx, __[rsp + 8 + delta]);
        a.movzx(r8d, ignore);
        a.lea(r9, __[rsp + 8 + refund]);
        a.mov(rax, (ulong)NativeApi.Export("ClampCollidable"));
        a.jmp(rax);
    }

    private static void SetCollidableRelative(Assembler a, int refund, AssemblerRegisterXMM yaw)
    {
        a.movss(xmm2, __dword_ptr[rsp + 8 + refund]);
        a.movaps(xmm3, yaw);
        a.mov(r11, (ulong)NativeApi.Export("SetCollidableRelative"));
        a.jmp(r11);
    }

    private static void SpringTick(Assembler a, ulong _)
    {
        // All three strategy loops keep pwa in RBX, the count in ESI and the
        // zero-based index in EDI. RCX and XMM1 already hold the spring and dt.
        a.mov(r8, rbx);
        a.mov(r9d, esi);
        a.sub(r9d, edi);
        a.mov(r11, (ulong)NativeApi.Export("SpringTick"));
        a.jmp(r11);
    }

    private static void CameraImpulse(Assembler a, ulong site, AssemblerRegister64 animation,
        AssemblerRegisterXMM blend, AssemblerRegisterXMM zero)
    {
        var stock = a.CreateLabel();
        ulong resume = site + 6, skip = resume + 0x79;
        // The stock blend and zero are in nonvolatile XMM registers on both paths.
        a.mov(rdx, __qword_ptr[animation + 0x40]);
        a.test(rdx, rdx);
        a.je(stock);
        a.mov(rdx, __qword_ptr[rdx + 0x58]);
        a.test(rdx, rdx);
        a.je(stock);
        a.mov(rcx, animation);
        a.xor(r8d, r8d);
        a.movaps(xmm3, blend);
        a.mov(rax, (ulong)NativeApi.Export("SampleAds"));
        a.call(rax);
        a.test(al, al);
        a.je(stock);
        a.jmp(skip);
        a.Label(ref stock);
        a.comiss(blend, zero);
        a.jbe(skip);
        a.jmp(resume);
    }

    // Harmony can detour method entries before we load. Check only the prologues
    // on disk. Every replacement site and other guard still uses live code.
    private static void Validate(PEReader live, PEReader disk, NativeMethods methods, Site[] sites)
    {
        if (live.PEHeaders.CoffHeader.Machine != Machine.Amd64 || disk.PEHeaders.CoffHeader.Machine != Machine.Amd64)
            throw new NotSupportedException("FrameSweep requires a Windows x64 GameAssembly.dll.");

        ReadOnlySpan<byte> RequireCode(int rva, int length = 1, bool prologue = false)
        {
            var image = prologue ? disk : live;
            int index = image.PEHeaders.GetContainingSectionIndex(rva);
            var block = image.GetSectionData(rva);
            const SectionCharacteristics code = SectionCharacteristics.MemRead | SectionCharacteristics.MemExecute;
            if (index < 0 || (image.PEHeaders.SectionHeaders[index].SectionCharacteristics & code) != code ||
                block.Length < length ||
                (image.IsLoadedImage && PlatformTriple.Current.System.GetSizeOfReadableMemory((nint)block.Pointer, length) < length))
                throw new NotSupportedException($"FrameSweep requires readable executable code at RVA {rva:X}.");
            return new ReadOnlySpan<byte>(block.Pointer, length);
        }

        void RequireBytes(int rva, string hex, bool prologue = false)
        {
            var bytes = Convert.FromHexString(hex);
            if (!RequireCode(rva, bytes.Length, prologue).SequenceEqual(bytes))
                throw new NotSupportedException($"FrameSweep's adapter layout at RVA {rva:X} has changed.");
        }

        void RequireClamp(int rva)
        {
            var call = RequireCode(rva, 5);
            if (call[0] != 0xE8 || rva + 5L + BitConverter.ToInt32(call[1..]) != methods.Clamp)
                throw new NotSupportedException($"FrameSweep expected a ClampRotation call at RVA {rva:X}.");
        }

        // The collision adapters bypass the entire clamp branch. Check the stack frame,
        // input stores, skipped instructions and both reloads at the resume point.
        // Prone uses RSP+40h for input and RSP+B8h for the second argument's home slot.
        RequireBytes(methods.Prone, "488BC4534881ECA00000000F2970E8", prologue: true);
        RequireBytes(methods.Prone + 0xF, "488BD90F2978D8440F2940C8450F57C04889542440C7401800000000");
        RequireBytes(methods.Prone + 0x36, "4C8D4098F30F10442440488BD10F14C1488D48A84533C9F20F114098F3440F1140A0");
        RequireClamp(methods.Prone + 0x58);
        RequireBytes(methods.Prone + 0x5D, "F20F10308B40080F28FE0FC6FF5589442448F20F11742440EB0CF30F107C2444F30F10742440");

        // Mounted uses RBP-69h (RSP+30h) and RSP+108h respectively.
        RequireBytes(methods.Mounted, "40555357488D6C24B94881ECE0000000", prologue: true);
        RequireBytes(methods.Mounted + 0x17, "410FB6F8488BD948895597");
        RequireBytes(methods.Mounted + 0x1BB, "4C8D45A7F30F104597488D4DB70F14C14533C9488BD3F20F1145A7F30F1175AF");
        RequireClamp(methods.Mounted + 0x1DB);
        RequireBytes(methods.Mounted + 0x1E0, "F2440F10008B4008450F28D0450FC6D2558945AFF2440F1145A7EB0CF3440F10559BF3440F104597");

        // RecordYaw reads RBX, XMM6 and PreviousRotation.x at RSP+D8h.
        RequireBytes(methods.SetRotation, "40534881ECB0000000", prologue: true);
        RequireBytes(methods.SetRotation + 0x10, "488BD90F29B424A000000066480F6EF2");
        RequireBytes(methods.SetRotation + 0x1C6, "48898424D8000000");
        RequireBytes(methods.SetRotation + 0x1D7, "F30F108424C00000004533C0F30F5C8424D8000000488BCF0F5AC8");

        for (int i = 0; i < sites.Length; ++i)
        {
            var site = sites[i];
            RequireCode(site.Method);
            if (!RequireCode(site.Rva, site.Expected.Length).SequenceEqual(site.Expected))
                throw new NotSupportedException($"FrameSweep's replacement site at RVA {site.Rva:X} has changed.");
            if (site.ResumeDelta != 0) RequireCode(checked(site.Rva + site.ResumeDelta));
            for (int j = 0; j < i; ++j)
            {
                var other = sites[j];
                if (site.Rva < other.Rva + other.Expected.Length && other.Rva < site.Rva + site.Expected.Length)
                    throw new NotSupportedException($"Overlapping FrameSweep sites at RVA {site.Rva:X} and {other.Rva:X}.");
            }
        }
        RequireCode(methods.Clamp);
        RequireCode(methods.Gain);
        RequireCode(methods.SetRotation);
        RequireCode(methods.ProcessSpring);
        RequireCode(methods.CameraIsAiming);
        RequireCode(methods.AddValue);
    }

    internal static void Install()
    {
        NativeMethods? methods = null;
        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
        {
            using (module)
            {
                if (!string.Equals(module.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) continue;
                using var image = new PEReader((byte*)module.BaseAddress, module.ModuleMemorySize, isLoadedImage: true);
                methods = NativeMethods.Resolve(module.BaseAddress);
                Sites = CreateSites(methods);
                using var disk = new PEReader(File.OpenRead(module.FileName));
                Validate(image, disk, methods, Sites);
                _image = module.BaseAddress;
                break;
            }
        }
        if (methods == null) throw new InvalidOperationException("GameAssembly.dll is not loaded.");

        fixed (Inputs* inputs = Storage)
            NativeApi.Load(_image, methods, inputs);

        // Finish every adapter before redirecting the first live site.
        var system = PlatformTriple.Current.System;
        foreach (var site in Sites) PrepareFragment(system, site);
        foreach (var site in Sites)
        {
            system.PatchData(PatchTargetKind.Executable, _image + site.Rva, site.Jump, default);
            site.Installed = true;
        }
    }

    private static void PrepareFragment(ISystem system, Site site)
    {
        nint address = _image + site.Rva;
        var request = new PositionedAllocationRequest(address, address - 0x40000000, address + 0x40000000,
            new AllocationRequest(192) { Executable = true, Alignment = 16 });
        if (!system.MemoryAllocator.TryAllocateInRange(request, out site.Fragment))
            throw new InvalidOperationException($"Could not allocate FrameSweep's fragment for {site.Rva:X}.");

        var assembler = new Assembler(64);
        site.Emit(assembler, (ulong)address);
        using var code = new MemoryStream();
        assembler.Assemble(new StreamCodeWriter(code), (ulong)site.Fragment.BaseAddress);
        if (code.Length > site.Fragment.Size) throw new InvalidOperationException("Native fragment exceeds its allocation.");
        system.PatchData(PatchTargetKind.Executable, site.Fragment.BaseAddress, code.ToArray(), default);

        Array.Fill(site.Jump, (byte)0x90);
        site.Jump[0] = site.Call ? (byte)0xE8 : (byte)0xE9;
        BitConverter.TryWriteBytes(site.Jump.AsSpan(1), checked((int)(site.Fragment.BaseAddress - address - 5)));
        if (site.ResumeDelta != 0)
        {
            site.Jump[5] = 0xE9;
            BitConverter.TryWriteBytes(site.Jump.AsSpan(6), site.ResumeDelta - 10);
        }
    }

    private static ReadOnlySpan<byte> BytesAt(Site site) => new((void*)(_image + site.Rva), site.Expected.Length);

    internal static void Enable()
    {
        Plugin.ReferenceFps.SettingChanged += UpdateSettings;
        Plugin.SprintSpeed.SettingChanged += UpdateSettings;
        Plugin.SprintTurning.SettingChanged += UpdateSettings;
        Plugin.AdsTurning.SettingChanged += UpdateSettings;
        Plugin.AdsOverswing.SettingChanged += UpdateSettings;
        UpdateSettings(null, EventArgs.Empty);
    }

    private static void UpdateSettings(object? sender, EventArgs args)
    {
        // Config changes can arrive on different threads. Only writers take this lock.
        lock (Storage)
        {
            Data.Fps = Plugin.ReferenceFps.Value;
            Data.EnabledFixes = (Plugin.SprintSpeed.Value ? Fix.SprintSpeed : 0)
                | (Plugin.SprintTurning.Value ? Fix.SprintTurning : 0)
                | (Plugin.AdsTurning.Value ? Fix.AdsTurning : 0)
                | (Plugin.AdsOverswing.Value ? Fix.AdsOverswing : 0);
        }
    }

    internal static void Restore()
    {
        // Called on startup failure, before the first gameplay update.
        foreach (var site in Sites)
        {
            if (site.Installed)
            {
                if (!BytesAt(site).SequenceEqual(site.Jump)) continue;
                PlatformTriple.Current.System.PatchData(PatchTargetKind.Executable, _image + site.Rva, site.Expected, default);
                site.Installed = false;
            }
            site.Fragment?.Dispose();
            site.Fragment = null;
        }
    }
}
