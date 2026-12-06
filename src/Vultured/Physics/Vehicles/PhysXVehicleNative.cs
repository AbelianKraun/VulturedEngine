using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Physics;

/// <summary>
/// The engine_vehicle_* C ABI that tools/physx-patches adds to libmagicphysx.dll (source:
/// tools/physx-patches/vehicle2/engine_vehicle2.cpp). Bound through function pointers from the same DLL MagicPhysX loads,
/// so a libmagicphysx built without the patch just reports <see cref="IsAvailable"/> false.
/// </summary>
internal static unsafe class PhysXVehicleNative
{
    public const uint AbiVersion = 1;

    /// <summary>Gearbox index that hands the gear choice to Vehicle2's autobox.</summary>
    public const uint AutomaticGear = 0xff;

    private static readonly delegate* unmanaged[Cdecl]<void*, uint, uint, nint> s_create;
    private static readonly delegate* unmanaged[Cdecl]<nint, uint, void> s_destroy;
    private static readonly delegate* unmanaged[Cdecl]<nint, EvParams*, EvWheelParams*, void> s_setParams;
    private static readonly delegate* unmanaged[Cdecl]<nint, nint*, float*, uint, float, void> s_setFrictions;
    private static readonly delegate* unmanaged[Cdecl]<nint, uint, void> s_reset;
    private static readonly delegate* unmanaged[Cdecl]<nint, void*, float, EvInput*, EvWheelInput*, EvWheelOutput*, EvOutput*, void> s_step;

    static PhysXVehicleNative()
    {
        try
        {
            if (!NativeLibrary.TryLoad(PhysicsWorld.NativePath, out var library)) return;
            if (!NativeLibrary.TryGetExport(library, "engine_vehicle_abi", out var abi)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_create", out var create)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_destroy", out var destroy)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_set_params", out var setParams)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_set_frictions", out var setFrictions)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_reset", out var reset)
                || !NativeLibrary.TryGetExport(library, "engine_vehicle_step", out var step))
                return;

            // The native side reports its struct sizes; any drift between the two halves disables the backend.
            var sizes = stackalloc uint[6];
            var version = ((delegate* unmanaged[Cdecl]<uint*, uint, uint>)abi)(sizes, 6);
            if (version != AbiVersion || sizes[0] != sizeof(EvParams) || sizes[1] != sizeof(EvWheelParams)
                || sizes[2] != sizeof(EvInput) || sizes[3] != sizeof(EvWheelInput) || sizes[4] != sizeof(EvWheelOutput)
                || sizes[5] != sizeof(EvOutput))
                return;

            s_create = (delegate* unmanaged[Cdecl]<void*, uint, uint, nint>)create;
            s_destroy = (delegate* unmanaged[Cdecl]<nint, uint, void>)destroy;
            s_setParams = (delegate* unmanaged[Cdecl]<nint, EvParams*, EvWheelParams*, void>)setParams;
            s_setFrictions = (delegate* unmanaged[Cdecl]<nint, nint*, float*, uint, float, void>)setFrictions;
            s_reset = (delegate* unmanaged[Cdecl]<nint, uint, void>)reset;
            s_step = (delegate* unmanaged[Cdecl]<nint, void*, float, EvInput*, EvWheelInput*, EvWheelOutput*, EvOutput*, void>)step;
            IsAvailable = true;
        }
        catch (Exception e) when (e is BadImageFormatException or DllNotFoundException)
        {
        }
    }

    public static bool IsAvailable { get; }

    /// <summary>A vehicle over the dynamic chassis actor, its gearbox in <paramref name="gearIndex"/>; zero on failure.</summary>
    public static nint Create(void* chassisActor, int wheelCount, uint gearIndex) => s_create(chassisActor, (uint)wheelCount, gearIndex);

    /// <summary>Frees the vehicle; <paramref name="releaseNative"/> false when its chassis actor is already released.</summary>
    public static void Destroy(nint vehicle, bool releaseNative) => s_destroy(vehicle, releaseNative ? 1u : 0u);

    public static void SetParams(nint vehicle, EvParams* parameters, EvWheelParams* wheels) => s_setParams(vehicle, parameters, wheels);

    public static void SetFrictions(nint vehicle, nint* materials, float* frictions, int count, float defaultFriction) =>
        s_setFrictions(vehicle, materials, frictions, (uint)count, defaultFriction);

    public static void Reset(nint vehicle, uint gearIndex) => s_reset(vehicle, gearIndex);

    public static void Step(nint vehicle, void* scene, float dt, EvInput* input, EvWheelInput* wheels, EvWheelOutput* wheelOutputs, EvOutput* output) =>
        s_step(vehicle, scene, dt, input, wheels, wheelOutputs, output);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct EvWheelParams
{
    public Vector3 Mount;
    public float RestLength;
    public float Travel;
    public float Radius;
    public float HalfWidth;
    public float Mass;
    public float Moi;
    public float Stiffness;
    public float LatStiffX;
    public float LatStiffYPerLoad;
    public float LongStiffPerLoad;
    public fixed float FrictionVsSlip[6];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct EvParams
{
    public const int MaxWheels = 16;
    public const int MaxAntiRoll = 8;
    public const int MaxTorqueCurve = 8;
    public const int MaxGears = 32;

    public uint WheelCount;
    public uint AntiRollCount;
    public fixed uint AntiRollWheel0[MaxAntiRoll];
    public fixed uint AntiRollWheel1[MaxAntiRoll];
    public fixed float AntiRollStiffness[MaxAntiRoll];

    public uint TorqueCurveCount;
    public fixed float TorqueCurveX[MaxTorqueCurve];
    public fixed float TorqueCurveY[MaxTorqueCurve];
    public float PeakTorque;
    public float EngineMoi;
    public float IdleOmega;
    public float MaxOmega;
    public float DampingFullThrottle;
    public float DampingZeroThrottleEngaged;
    public float DampingZeroThrottleDisengaged;

    public uint GearCount;
    public uint NeutralGear;
    public fixed float Ratios[MaxGears];
    public float FinalRatio;
    public float SwitchTime;
    public fixed float UpRatios[MaxGears];
    public fixed float DownRatios[MaxGears];
    public float AutoboxLatency;
    public float ClutchStrength;

    public fixed float TorqueRatios[MaxWheels];
    public fixed uint FrontWheels[2];
    public fixed uint RearWheels[2];
    public float FrontBias;
    public float FrontTarget;
    public float RearBias;
    public float RearTarget;
    public float CenterBias;
    public float CenterTarget;
    public float DifferentialRate;

    public float DragCoefficient;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EvInput
{
    public float Throttle;

    /// <summary>0 engaged, 1 disengaged.</summary>
    public float Clutch;

    public uint TargetGear;
    public uint Substeps;
    public uint Wake;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EvWheelInput
{
    /// <summary>Radians, positive to the left.</summary>
    public float Steer;

    public float BrakeTorque;
    public float WheelDamping;
    public float SuspensionDamping;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EvWheelOutput
{
    public nint Actor;
    public nint Material;
    public uint Grounded;
    public float Jounce;
    public float JounceSpeed;
    public Vector3 ContactPoint;
    public Vector3 ContactNormal;
    public float Load;
    public float RotationSpeed;
    public float RotationAngle;
    public float LongitudinalSlip;

    /// <summary>atan(lateral speed / forward speed) with the lateral axis pointing left.</summary>
    public float LateralSlip;

    public float LongitudinalForce;

    /// <summary>Newtons towards the wheel's left.</summary>
    public float LateralForce;

    public float LongitudinalSpeed;

    /// <summary>m/s towards the wheel's left.</summary>
    public float LateralSpeed;

    public float Friction;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EvOutput
{
    public float EngineOmega;
    public uint CurrentGear;
    public uint TargetGear;
    public float ClutchSlip;
    public uint Sleeping;
}
