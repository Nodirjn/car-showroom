using System;
using System.Collections.Generic;
using UnityEngine;

// Shared contracts of the test drive's damage, lights and build steps. Every package codes against these types only,
// so they stay small and stable: ask the vehicle-core owner before changing a field.

/// <summary>What the car hit, as the crash intake classes it.</summary>
public enum TestDriveCrashClass { Generic, Wall, Pole, Car }

/// <summary>One impact (or one tick of a sustained scrape) on one car. A car-to-car collision raises two events,
/// one per car, each with its own <see cref="Direction"/>.</summary>
public struct TestDriveCrashEvent
{
    /// <summary>Root of the damaged car: the test car, or a traffic or parked car.</summary>
    public Transform Car;
    /// <summary>The test car's vehicle; null for traffic.</summary>
    public TestDriveVehicle Vehicle;
    /// <summary>World contact point.</summary>
    public Vector3 Point;
    /// <summary>World unit vector pointing INTO the damaged car.</summary>
    public Vector3 Direction;
    /// <summary>Change of velocity along the impact normal, m/s.</summary>
    public float DeltaV;
    /// <summary>Tangential (sliding) speed at the contact, m/s.</summary>
    public float Slip;
    public TestDriveCrashClass Class;
    public Collider Other;
    public Rigidbody OtherBody;
    /// <summary>True for sustained-scrape ticks, raised at most every 0.07 s.</summary>
    public bool Scrape;
}

/// <summary>
/// The crash bus: the crash intake raises one event per impact, and the deformation, sound, haptics, particles,
/// parts and glass listen. Listeners run on the main thread inside the physics callback: they must not throw and
/// must not allocate (no closures, LINQ, string building or new arrays per event).
/// </summary>
public static class TestDriveCrashBus
{
    public static event Action<TestDriveCrashEvent> Impact;

    public static void Raise(TestDriveCrashEvent e) => Impact?.Invoke(e);
}

/// <summary>
/// Lamp state of one car (the test car or a traffic car), shared by the lamp code, the lamp breakage and the traffic
/// crash response. Slots are the car's own left and right.
/// </summary>
[DisallowMultipleComponent]
public sealed class TestDriveLampState : MonoBehaviour
{
    public const int FrontLeft = 0, FrontRight = 1, RearLeft = 2, RearRight = 3;

    /// <summary>A broken lamp stays dark until <see cref="Clear"/>.</summary>
    public readonly bool[] Broken = new bool[4];
    /// <summary>Time.time until which a damaged lamp flickers.</summary>
    public readonly float[] FlickerUntil = new float[4];
    /// <summary>Lamp centres in car space, written by the lights code; zero means unknown.</summary>
    public readonly Vector3[] Centres = new Vector3[4];
    /// <summary>Hazard lights on (a wrecked traffic car).</summary>
    public bool Hazard;

    public static TestDriveLampState Of(Transform car)
    {
        if (car == null) return null;
        TestDriveLampState state = car.GetComponent<TestDriveLampState>();
        if (state == null) state = car.gameObject.AddComponent<TestDriveLampState>();
        return state;
    }

    /// <summary>Every lamp whole and steady, hazards off. The centres are kept.</summary>
    public void Clear()
    {
        for (int i = 0; i < 4; i++)
        {
            Broken[i] = false;
            FlickerUntil[i] = 0f;
        }
        Hazard = false;
    }
}

/// <summary>What a build step (<see cref="TestDriveCarBuilder.AddBuildStep"/>) gets about the car being built.
/// Car space: nose along +Z, wheels on y = 0.</summary>
public struct TestDriveCarBuildInfo
{
    public Transform Root, Model;
    public TestDriveVehicle Vehicle;
    /// <summary>Enabled mesh renderers of the body, the wheels left out.</summary>
    public List<MeshRenderer> BodyRenderers;
    public float FrontZ, RearZ, WheelRadius, Track, BeltY;
    /// <summary>Bounds of the body in car space.</summary>
    public Bounds Body;
    /// <summary>The lower body collider (crush-aware) and the cabin collider (the safety cell, never shrunk).</summary>
    public BoxCollider BodyBox, CabinBox;
}

// ------------------------------------------------------------------ structure (the crash lattice, TestDriveLattice)

/// <summary>Regions of a car's structure, in the car's own left and right (car space: nose +Z, left -X).
/// Nose = ahead of the firewall, Tail = behind the rear axle, Core = the lower body between them (below the belt),
/// Cabin = the greenhouse above the belt, Roof = the roof skin.</summary>
public enum TestDriveRegion : byte { NoseLeft, NoseRight, Core, TailLeft, TailRight, Cabin, Roof }

/// <summary>Structural member classes of the crash lattice. Index conventions in <see cref="TestDriveStructureEvent.Index"/>.</summary>
public enum TestDriveMember : byte
{
    CrashBox, FrontRail, RearRail, Apron, Frame, Sill, APillar, BPillar, CPillar, RoofRail, DoorBeam, Body, BonnetSheet,
    BootSheet, BumperCover, BonnetHinge, BonnetLatch, BootLatch, DoorHinge, DoorLatch, BumperClip, SuspensionArm, EngineMount,
    GapStrut
}

/// <summary>A structural member yielded further or broke. Index: door 0-3 (FL, FR, RL, RR), wheel 0-3 (FL, FR, RL, RR),
/// the side 0 left / 1 right for rails, pillars and sills, or the clip or mount number (front bumper clips 0-7, rear 8-15).</summary>
public struct TestDriveStructureEvent
{
    public Transform Car;
    public TestDriveMember Member;
    public int Index;
    public bool Broken;
    /// <summary>The member's largest beam strain |l / rest0 - 1|.</summary>
    public float Strain;
    /// <summary>Car-space point on the member (rest position of its first beam's midpoint).</summary>
    public Vector3 CarPoint;
}

/// <summary>Structure events from the crash lattice, raised on the main thread after a lattice step is published.
/// Listeners must not allocate and must not throw.</summary>
public static class TestDriveStructureBus
{
    public static event Action<TestDriveStructureEvent> Changed;

    public static void Raise(TestDriveStructureEvent e) => Changed?.Invoke(e);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Changed = null;
}

/// <summary>One obstacle the crash lattice saw in its last step, in car space.</summary>
public struct TestDriveObstacle
{
    public const byte Box = 0, Capsule = 1, Sphere = 2, Plane = 3;

    /// <summary><see cref="Box"/>, <see cref="Capsule"/>, <see cref="Sphere"/> or <see cref="Plane"/>.</summary>
    public byte Kind;
    /// <summary>Narrower than 0.6 m across the impact (a pole, a bumper edge).</summary>
    public bool Narrow;
    /// <summary>True for the road plane under the car.</summary>
    public bool Ground;
    /// <summary>Box and sphere centre; capsule centre; a point on a plane.</summary>
    public Unity.Mathematics.float3 Centre;
    /// <summary>Box: unit axes as columns. Capsule: c1 is the unit axis. Plane: c1 is the unit normal, pointing out of the obstacle.</summary>
    public Unity.Mathematics.float3x3 Axes;
    /// <summary>Box half extents; capsule: y is the half length of its segment.</summary>
    public Unity.Mathematics.float3 HalfExtents;
    public float Radius;
    /// <summary>Instance ID of the other car's root Transform when the obstacle is a car's body, else 0 (an unmanaged
    /// stand-in for the Transform, so the struct can live in a NativeArray; <see cref="TestDriveLattice.ObstacleCar"/>
    /// returns the Transform).</summary>
    public int OtherCar;
}
