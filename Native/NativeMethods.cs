using System;
using System.Reflection;
using EFT;
using EFT.Animations;
using EFT.WeaponMountingStates;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.Class;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.MethodInfo;
using UnityEngine;

namespace Liquidwarp.FrameSweep;

// Resolve method starts once during plugin startup. Offsets inside the bodies remain build-specific.
internal sealed unsafe class NativeMethods
{
    internal int SprintAcceleration, SetRotation, TranslateAxes, Rotate, Prone, Mounted, Roll;
    internal int FirstPerson, Mounting, Stationary, SetAiming, LerpCamera, MountedCamera;
    internal int Clamp, Gain, ProcessSpring, CameraIsAiming, AddValue;

    internal static NativeMethods Resolve(nint image)
    {
        CheckLayout();
        int Rva<T>(string name, Type result, params Type[] args)
        {
            nint pointer = Method<T>(name, result, args).MethodPointer;
            long offset = pointer - (long)image;
            if (offset <= 0 || offset > int.MaxValue)
                throw new NotSupportedException($"Invalid native address for {typeof(T).Name}.{name}.");
            return (int)offset;
        }

        int RotateBody<T>() => Rva<T>("Rotate", typeof(void), typeof(Vector2), typeof(bool));
        int Effectors<T>() => Rva<T>("ProcessEffectors", typeof(void), typeof(ProceduralWeaponAnimation), typeof(float), typeof(int));
        int prone = RotateBody<PronePlayerState>();
        if (prone != RotateBody<ProneMovePlayerState>())
            throw new NotSupportedException("The prone Rotate overrides no longer share one native body.");

        return new NativeMethods
        {
            SprintAcceleration = Rva<MovementContext>("SprintAcceleration", typeof(void), typeof(float)),
            SetRotation = Rva<MovementContext>("set_Rotation", typeof(void), typeof(Vector2)),
            TranslateAxes = Rva<MoveInputTranslator>("TranslateAxes", typeof(void), typeof(Il2CppStructArray<float>).MakeByRefType()),
            Rotate = RotateBody<MovementState>(),
            Prone = prone,
            Mounted = RotateBody<IdleWeaponMountingState>(),
            Roll = RotateBody<RollPlayerState>(),
            FirstPerson = Effectors<FirstPersonStrategy>(),
            Mounting = Effectors<MountingStrategy>(),
            Stationary = Effectors<StationaryStrategy>(),
            SetAiming = Rva<ProceduralWeaponAnimation>("set_IsAiming", typeof(void), typeof(bool)),
            LerpCamera = Rva<ProceduralWeaponAnimation>("LerpCamera", typeof(void), typeof(float)),
            MountedCamera = Rva<ProceduralWeaponAnimation>("MountedWeaponCamera", typeof(void), typeof(float)),
            Clamp = Rva<MovementState>("ClampRotation", typeof(Vector3), typeof(Vector3)),
            Gain = Rva<Player>("GetRotationMultiplier", typeof(float)),
            ProcessSpring = Rva<BetterSpring>("Process", typeof(void), typeof(float)),
            CameraIsAiming = Rva<ProceduralWeaponAnimation>("get_IsAiming", typeof(bool)),
            AddValue = Rva<MovingAverage>("AddValue", typeof(void), typeof(double))
        };
    }

    private static INativeMethodInfoStruct Method<T>(string name, Type result, params Type[] args)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly | BindingFlags.ExactBinding;
        var method = typeof(T).GetMethod(name, flags, null, args, null);
        if (method == null || method.ReturnType != result)
            throw new MissingMethodException(typeof(T).FullName, name);
        var field = Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(method);
        if (field?.GetValue(null) is not nint info || info == 0 ||
            IL2CPP.il2cpp_method_get_class(info) != Il2CppClassPointerStore<T>.NativeClassPtr ||
            IL2CPP.il2cpp_method_get_name_(info) != name || IL2CPP.il2cpp_method_get_param_count(info) != args.Length)
            throw new MissingMethodException(typeof(T).FullName, name);
        return UnityVersionHandler.Wrap((Il2CppMethodInfo*)info);
    }

    private static void Slot<T>(int offset, string name, Type result, params Type[] args)
    {
        var method = Method<T>(name, result, args);
        nint klass = Il2CppClassPointerStore<T>.NativeClassPtr;
        var type = UnityVersionHandler.Wrap((Il2CppClass*)klass);
        // Interop 1.6.11 exposes VTable as IntPtr and spells the count VtableCount.
        // 1.6.19 returns VirtualInvokeData* and renamed the count to VTableCount.
        var layout = typeof(INativeClassStruct);
        var count = layout.GetProperty("VTableCount", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        object? table = layout.GetProperty("VTable")?.GetValue(type);
        nint start = table is nint ptr ? ptr : table is Pointer ? (nint)Pointer.Unbox(table) : 0;
        if (count?.GetValue(type) is not ushort length || method.Slot >= length ||
            start - klass + method.Slot * 2 * sizeof(nint) != offset)
            throw new NotSupportedException($"Unexpected virtual slot for {typeof(T).Name}.{name}.");
    }

    private static void Field<T>(string name, int offset)
    {
        nint klass = Il2CppClassPointerStore<T>.NativeClassPtr;
        if (klass == 0) throw new TypeLoadException(typeof(T).FullName);
        nint field = IL2CPP.il2cpp_class_get_field_from_name(klass, name);
        if (field == 0 || IL2CPP.il2cpp_field_get_offset(field) != offset)
            throw new NotSupportedException($"Expected {typeof(T).Name}.{name} at offset 0x{offset:X}.");
    }

    // All direct object and vtable accesses in FrameSweep.cpp and the x64 adapters.
    private static void CheckLayout()
    {
        Slot<Player>(0x5C8, "Rotate", typeof(void), typeof(Vector2), typeof(bool));
        Slot<Player>(0xB78, "get_HandsController", typeof(Player.AbstractHandsController));
        Slot<Player.FirearmController>(0x6C8, "get_IsAiming", typeof(bool));
        Slot<Player.ValueBlender>(0x1A8, "set_Value", typeof(void), typeof(float));

        Field<UnityEngine.Object>("m_CachedPtr", 0x10);
        Field<GameWorld>("MainPlayer", 0x230);
        Field<Player>("<MovementContext>k__BackingField", 0x60);
        Field<Player>("<ProceduralWeaponAnimation>k__BackingField", 0x3C0);
        Field<Player>("<IsYourPlayer>k__BackingField", 0xCA1);
        Field<BaseMovementState>("StateSensitivity", 0x30);
        Field<BaseMovementState>("RotationSpeedClamp", 0x40);
        Field<MovementState>("MovementContext", 0x48);
        Field<MovementContext>("_player", 0x40);
        Field<MovementContext>("_yawLimit", 0x14C);
        Field<MovingAverage>("_bufferSize", 0x10);
        Field<MovingAverage>("_average", 0x30);
        Field<ProceduralWeaponAnimation>("HandsContainer", 0x40);
        Field<ProceduralWeaponAnimation>("_isAiming", 0x175);
        Field<ProceduralWeaponAnimation>("_pointOfView", 0x1A0);
        Field<ProceduralWeaponAnimation>("_aimSwayStrength", 0x2FC);
        Field<ProceduralWeaponAnimation>("_aimSwayDirection", 0x300);
        Field<ProceduralWeaponAnimation>("_aimSwayBlender", 0x310);
        Field<ProceduralWeaponAnimation>("BlindfireBlender", 0x3B8);
        Field<ProceduralWeaponAnimation>("_strategy", 0x488);
        Field<PlayerSpring>("SwaySpring", 0x58);
        Field<BetterSpring>("_pVel", 0x1C);
        Field<Player.ValueBlender>("_startTime", 0x14);
        Field<Player.ValueBlender>("_startValue", 0x18);
        Field<Player.ValueBlender>("Speed", 0x1C);
    }
}
