using System;
using System.IO;
using System.Runtime.InteropServices;
using EFT;
using Comfort.Common;
using EFT.Animations;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Runtime;
using UnityEngine;

namespace Liquidwarp.FrameSweep;

internal static unsafe class NativeApi
{
    private struct Bindings
    {
        public nint Clamp, Gain, SetRotation, ProcessSpring, Assignable, SprintClass, TransitionClass;
        public nint FirearmClass;
        public nint GetStaticField, WorldField, CameraIsAiming, FirstPerson, Mounting, Stationary;
        public nint AddValue, FrameCount, DeltaTime, FixedTime, RenderTime;
        public Native48982.Inputs* Inputs;
        public delegate* unmanaged<nint, int, double*> BindHistory;
    }

    private static nint _library;
    // Keep the native average alive while its pointer identifies the current history.
    private static MovingAverage _historyOwner;
    private static double[] _yawSamples;
    internal static nint Export(string name) => NativeLibrary.GetExport(_library, name);

    private static nint Clock(string getter)
    {
        string name = "UnityEngine.Time::get_" + getter;
        nint address = IL2CPP.il2cpp_resolve_icall(name);
        return address != 0 ? address : throw new MissingMethodException(name);
    }

    internal static void Load(nint image, nint assignable, Native48982.Inputs* inputs)
    {
        string folder = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
        nint library = NativeLibrary.Load(Path.Combine(folder, "FrameSweep.Native.dll"));
        if (!NativeLibrary.TryGetExport(library, "FrameSweep_Initialize_v4", out nint initialize))
        {
            NativeLibrary.Free(library);
            throw new EntryPointNotFoundException("FrameSweep DLL version mismatch. Use the managed and native DLLs from the same build.");
        }
        var bindings = new Bindings
        {
            Clamp = image + Native48982.ClampRva,
            Gain = image + Native48982.GainRva,
            SetRotation = image + Native48982.SetRotationRva,
            ProcessSpring = image + Native48982.ProcessSpringRva,
            Assignable = assignable,
            SprintClass = Il2CppClassPointerStore<SprintPlayerState>.NativeClassPtr,
            TransitionClass = Il2CppClassPointerStore<SprintToIdleTransitionState>.NativeClassPtr,
            FirearmClass = Il2CppClassPointerStore<Player.FirearmController>.NativeClassPtr,
            GetStaticField = NativeLibrary.GetExport(image, "il2cpp_field_static_get_value"),
            WorldField = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<Singleton<GameWorld>>.NativeClassPtr, "_instance"),
            CameraIsAiming = image + Native48982.CameraIsAimingRva,
            FirstPerson = Il2CppClassPointerStore<FirstPersonStrategy>.NativeClassPtr,
            Mounting = Il2CppClassPointerStore<MountingStrategy>.NativeClassPtr,
            Stationary = Il2CppClassPointerStore<StationaryStrategy>.NativeClassPtr,
            AddValue = image + Native48982.AddValueRva,
            FrameCount = Clock("frameCount"),
            DeltaTime = Clock("deltaTime"),
            FixedTime = Clock("fixedTimeAsDouble"),
            RenderTime = Clock("timeAsDouble"),
            Inputs = inputs,
            BindHistory = &BindHistory
        };
        if (bindings.WorldField == 0 ||
            IL2CPP.il2cpp_field_get_offset(IL2CPP.GetIl2CppField(Il2CppClassPointerStore<UnityEngine.Object>.NativeClassPtr, "m_CachedPtr")) != 0x10)
            throw new InvalidOperationException("Unexpected IL2CPP world or Unity object layout.");
        ((delegate* unmanaged<Bindings*, void>)initialize)(&bindings);
        _library = library;
    }

    [UnmanagedCallersOnly]
    private static double* BindHistory(nint stock, int span)
    {
        try
        {
            var owner = Il2CppObjectPool.Get<MovingAverage>(stock);
            var samples = GC.AllocateArray<double>(checked(span + 1), pinned: true);
            _historyOwner = owner;
            _yawSamples = samples;
            fixed (double* ring = samples) return ring;
        }
        catch (Exception ex)
        {
            Plugin.ReportInteropError(ex);
            return null;
        }
    }
}
