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
    // Field order is part of the FrameSweep_Initialize_v5 ABI in FrameSweep.cpp.
    private struct Bindings
    {
        public nint Clamp;
        public nint Gain;
        public nint SetRotation;
        public nint ProcessSpring;
        public nint Assignable;
        public nint SprintClass;
        public nint TransitionClass;
        public nint FirearmClass;
        public nint GetStaticField;
        public nint WorldField;
        public nint CameraIsAiming;
        public nint FirstPerson;
        public nint Mounting;
        public nint Stationary;
        public nint AddValue;
        public nint FrameCount;
        public nint DeltaTime;
        public nint FixedTime;
        public nint RenderTime;
        public Native48982.Inputs* Inputs;
        public delegate* unmanaged<nint, int, double*> BindHistory;
    }

    private static nint _library;
    // Keep the native average alive while its pointer identifies the current history.
    private static MovingAverage? _historyOwner;
    private static double[]? _yawSamples;
    internal static nint Export(string name) => NativeLibrary.GetExport(_library, name);

    private static nint Clock(string getter)
    {
        string name = "UnityEngine.Time::get_" + getter;
        nint address = IL2CPP.il2cpp_resolve_icall(name);
        return address != 0 ? address : throw new MissingMethodException(name);
    }

    internal static void Load(nint image, NativeMethods methods, Native48982.Inputs* inputs)
    {
        string folder = Path.GetDirectoryName(typeof(Plugin).Assembly.Location)
            ?? throw new DirectoryNotFoundException("Cannot locate the FrameSweep plugin directory.");
        nint library = NativeLibrary.Load(Path.Combine(folder, "Liquidwarp-FrameSweep.Native.dll"));
        if (!NativeLibrary.TryGetExport(library, "FrameSweep_Initialize_v5", out nint initialize))
        {
            NativeLibrary.Free(library);
            throw new EntryPointNotFoundException("FrameSweep DLL version mismatch. Use the managed and native DLLs from the same build.");
        }
        var bindings = new Bindings
        {
            Clamp = image + methods.Clamp,
            Gain = image + methods.Gain,
            SetRotation = image + methods.SetRotation,
            ProcessSpring = image + methods.ProcessSpring,
            Assignable = NativeLibrary.GetExport(image, "il2cpp_class_is_assignable_from"),
            SprintClass = Il2CppClassPointerStore<SprintPlayerState>.NativeClassPtr,
            TransitionClass = Il2CppClassPointerStore<SprintToIdleTransitionState>.NativeClassPtr,
            FirearmClass = Il2CppClassPointerStore<Player.FirearmController>.NativeClassPtr,
            GetStaticField = NativeLibrary.GetExport(image, "il2cpp_field_static_get_value"),
            WorldField = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<Singleton<GameWorld>>.NativeClassPtr, "_instance"),
            CameraIsAiming = image + methods.CameraIsAiming,
            FirstPerson = Il2CppClassPointerStore<FirstPersonStrategy>.NativeClassPtr,
            Mounting = Il2CppClassPointerStore<MountingStrategy>.NativeClassPtr,
            Stationary = Il2CppClassPointerStore<StationaryStrategy>.NativeClassPtr,
            AddValue = image + methods.AddValue,
            FrameCount = Clock("frameCount"),
            DeltaTime = Clock("deltaTime"),
            FixedTime = Clock("fixedTimeAsDouble"),
            RenderTime = Clock("timeAsDouble"),
            Inputs = inputs,
            BindHistory = &BindHistory
        };
        if (bindings.WorldField == 0) throw new MissingFieldException("Singleton<GameWorld>._instance");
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
