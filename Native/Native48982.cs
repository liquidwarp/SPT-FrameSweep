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
    internal const int ClampRva = 0x8AA2B0, GainRva = 0x25B1030, SetRotationRva = 0x884F70,
        ProcessSpringRva = 0x1E8CA50, CameraIsAimingRva = 0xEE5BF0, AddValueRva = 0x1DB2550;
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

    [DllImport("kernel32.dll")]
    private static extern void GetCurrentThreadStackLimits(out nuint low, out nuint high);

    private sealed record Site(int Rva, string Original, Action<Assembler, ulong> Emit, bool Call = false, int Resume = 0)
    {
        internal readonly byte[] Expected = Convert.FromHexString(Original);
        internal IAllocatedMemory Fragment;
        internal byte[] Jump;
        internal bool Installed;
    }

    private static readonly Site[] Sites =
    [
        new(0x886D0E, "F2440F104A30", SprintAverage),
        new(0x885162, "E8E9D35201", RecordYaw, Call: true),
        Forward(0xB89607, "498B81C80500004D8B89D0050000FFD0", "MouseRotate"),
        Forward(0x8AA1CB, "E8E0000000", "Clamp"),
        new(0x8ABFAB, "4584C07547F30F104C2444", (a, _) => ClampCollidable(a, 0x40, r8b, ProneRefund), Call: true, Resume: 0x8ABFF7),
        new(0xECD531, "4084FF7546F30F104D9B", (a, _) => ClampCollidable(a, 0x30, dil, MountedRefund), Call: true, Resume: 0xECD57C),
        Forward(0x8ACE4B, "E860D4FFFF", "Clamp"),
        Forward(0x8AA2A3, "E9C8ACFDFF", "SetRelative", call: false),
        Forward(0x8ACEBB, "E9B080FDFF", "SetRelative", call: false),
        new(0x8AC18C, "E8DF8DFDFF", (a, _) => SetCollidableRelative(a, ProneRefund, xmm6), Call: true),
        new(0xECD869, "E802779BFF", (a, _) => SetCollidableRelative(a, MountedRefund, xmm8), Call: true),
        new(0x1E96C3C, "E80F5EFFFF", SpringTick, Call: true),
        new(0x1E9B7A6, "E8A512FFFF", SpringTick, Call: true),
        new(0x1E99A05, "E84630FFFF", SpringTick, Call: true),
        Forward(0xEE5CF2, "498B80A80100004D8B80B0010000FFD0", "RestartSwayBlend"),
        new(0xEFAB90, "410F2FF87679", (a, image) => CameraImpulse(a, image, rbx, xmm7, xmm8, 0xEFAB96, 0xEFAC0F)),
        new(0xEF809B, "450F2FC37679", (a, image) => CameraImpulse(a, image, rdi, xmm8, xmm11, 0xEF80A1, 0xEF811A))
    ];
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

    private static void SprintAverage(Assembler a, ulong image)
    {
        var stock = a.CreateLabel();
        MatchOwner(a, rdx, Stock, stock);
        a.test(__dword_ptr[r11 + Enabled], (int)Fix.SprintSpeed);
        a.je(stock);
        a.movsd(xmm9, __qword_ptr[r11 + Average]);
        a.jmp(image + 0x886D14);
        a.Label(ref stock);
        a.movsd(xmm9, __qword_ptr[rdx + 0x30]);
        a.jmp(image + 0x886D14);
    }

    private static void RecordYaw(Assembler a, ulong image)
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
        a.jmp(image + AddValueRva);
    }

    private static Site Forward(int rva, string bytes, string export, bool call = true)
    {
        return new(rva, bytes, (a, _) =>
        {
            a.mov(r11, (ulong)NativeApi.Export(export));
            a.jmp(r11);
        }, call);
    }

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

    private static void SpringTick(Assembler a, ulong image)
    {
        // All three strategy loops keep pwa in RBX, the count in ESI and the
        // zero-based index in EDI. RCX and XMM1 already hold the spring and dt.
        a.mov(r8, rbx);
        a.mov(r9d, esi);
        a.sub(r9d, edi);
        a.mov(r11, (ulong)NativeApi.Export("SpringTick"));
        a.jmp(r11);
    }

    private static void CameraImpulse(Assembler a, ulong image, AssemblerRegister64 animation,
        AssemblerRegisterXMM blend, AssemblerRegisterXMM zero, uint resume, uint skip)
    {
        var stock = a.CreateLabel();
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
        a.jmp(image + skip);
        a.Label(ref stock);
        a.comiss(blend, zero);
        a.jbe(image + skip);
        a.jmp(image + resume);
    }

    // Check the loaded bytes, including any changes made by earlier plugins.
    // The offline suite runs the same checks on a file-backed PEReader.
    private static void Validate(PEReader image)
    {
        if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64)
            throw new NotSupportedException("FrameSweep requires a Windows x64 GameAssembly.dll.");

        ReadOnlySpan<byte> RequireCode(int rva, int length = 1)
        {
            int index = image.PEHeaders.GetContainingSectionIndex(rva);
            var block = image.GetSectionData(rva);
            const SectionCharacteristics code = SectionCharacteristics.MemRead | SectionCharacteristics.MemExecute;
            if (index < 0 || (image.PEHeaders.SectionHeaders[index].SectionCharacteristics & code) != code ||
                block.Length < length ||
                (image.IsLoadedImage && PlatformTriple.Current.System.GetSizeOfReadableMemory((nint)block.Pointer, length) < length))
                throw new NotSupportedException($"FrameSweep requires readable executable code at RVA {rva:X}.");
            return new ReadOnlySpan<byte>(block.Pointer, length);
        }

        foreach (var site in Sites)
        {
            if (!RequireCode(site.Rva, site.Expected.Length).SequenceEqual(site.Expected))
                throw new NotSupportedException($"FrameSweep's replacement site at RVA {site.Rva:X} has changed.");
            if (site.Resume != 0) RequireCode(site.Resume);
        }
        // The native companion also calls these addresses directly.
        RequireCode(ClampRva);
        RequireCode(GainRva);
        RequireCode(SetRotationRva);
        RequireCode(ProcessSpringRva);
        RequireCode(CameraIsAimingRva);
        RequireCode(AddValueRva);
    }

    internal static void Install()
    {
        using var process = Process.GetCurrentProcess();
        foreach (ProcessModule module in process.Modules)
        {
            using (module)
            {
                if (!string.Equals(module.ModuleName, "GameAssembly.dll", StringComparison.OrdinalIgnoreCase)) continue;
                using var image = new PEReader((byte*)module.BaseAddress, module.ModuleMemorySize, isLoadedImage: true);
                Validate(image);
                _image = module.BaseAddress;
                break;
            }
        }
        if (_image == 0) throw new InvalidOperationException("GameAssembly.dll is not loaded.");

        fixed (Inputs* inputs = Storage)
            NativeApi.Load(_image, NativeLibrary.GetExport(_image, "il2cpp_class_is_assignable_from"), inputs);
        var system = PlatformTriple.Current.System;
        foreach (var site in Sites)
        {
            nint address = _image + site.Rva;
            var request = new PositionedAllocationRequest(address, address - 0x40000000, address + 0x40000000,
                new AllocationRequest(192) { Executable = true, Alignment = 16 });
            if (!system.MemoryAllocator.TryAllocateInRange(request, out site.Fragment))
                throw new InvalidOperationException($"Could not allocate FrameSweep's fragment for {site.Rva:X}.");
            var assembler = new Assembler(64);
            site.Emit(assembler, (ulong)_image);
            using var code = new MemoryStream();
            assembler.Assemble(new StreamCodeWriter(code), (ulong)site.Fragment.BaseAddress);
            if (code.Length > site.Fragment.Size) throw new InvalidOperationException("Native fragment exceeds its allocation.");
            system.PatchData(PatchTargetKind.Executable, site.Fragment.BaseAddress, code.ToArray(), default);
            site.Jump = new byte[site.Expected.Length];
            Array.Fill(site.Jump, (byte)0x90);
            site.Jump[0] = site.Call ? (byte)0xE8 : (byte)0xE9;
            BitConverter.TryWriteBytes(site.Jump.AsSpan(1), checked((int)(site.Fragment.BaseAddress - address - 5)));
            if (site.Resume != 0)
            {
                site.Jump[5] = 0xE9;
                BitConverter.TryWriteBytes(site.Jump.AsSpan(6), site.Resume - site.Rva - 10);
            }
        }
        foreach (var site in Sites)
        {
            system.PatchData(PatchTargetKind.Executable, _image + site.Rva, site.Jump, default);
            site.Installed = true;
        }
    }

    private static ReadOnlySpan<byte> BytesAt(Site site) => new((void*)(_image + site.Rva), site.Expected.Length);

    internal static void Enable()
    {
        GetCurrentThreadStackLimits(out Data.StackLow, out Data.StackHigh);
        Plugin.ReferenceFps.SettingChanged += UpdateSettings;
        Plugin.SprintSpeed.SettingChanged += UpdateSettings;
        Plugin.SprintTurning.SettingChanged += UpdateSettings;
        Plugin.AdsTurning.SettingChanged += UpdateSettings;
        Plugin.AdsOverswing.SettingChanged += UpdateSettings;
        UpdateSettings(null, EventArgs.Empty);
    }

    private static void UpdateSettings(object sender, EventArgs args)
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
