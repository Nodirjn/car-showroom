using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;

/// <summary>
/// The Burst solver of the crash lattice (<see cref="TestDriveLattice"/>): XPBD (Macklin, Mueller and Chentanez 2016) with
/// small steps and one iteration per substep (Macklin 2019), distance constraints with force-based plastic yield and
/// breaking (BeamNG beamDeform / beamStrength semantics), a volume floor of 5 tetrahedra per hex, and nodes pushed out of
/// the obstacles with positional Coulomb friction. Written for this project from the papers; constraint formulas follow
/// InteractiveComputerGraphics/PositionBasedDynamics (MIT), from which no code is copied.
/// Everything is in car space (nose +Z, wheels on y = 0); the car frame's own acceleration enters as a pseudo force.
/// </summary>
public static class TestDriveLatticeJobs
{
    // Beam flags.
    public const byte FlagBreakable = 1, FlagGapStrut = 2, FlagBroken = 4, FlagOver = 8, FlagAttachment = 16, FlagTear30 = 32, FlagArm = 64;
    // Node flags.
    public const byte NodePinned = 1, NodeHub = 2, NodeFrozen = 4;

    public const int SlotsPerMember = 16;
    public const int SlotCount = 24 * SlotsPerMember;
    public const int RegionCount = 7;
    public const int MaxObstacles = 8;
    public const int MaxGroups = 16;
    /// <summary>Largest move of a node by the volume floor in one substep, m.</summary>
    public const float VolumeStep = 0.002f;
    /// <summary>Shortest plastic rest length and the volume floor, as fractions of the rest values. The brief's 0.3 and 0.15
    /// come from the coupled prototype, where the lattice itself stopped the car. Here PhysX and the crush curve move the
    /// car and the lattice follows the obstacle, so a row pushed past 0.3 stored that compression elastically and the nose
    /// sprang back by 0.2-0.3 m as soon as the obstacle let go. Hardening (4 x fy below 0.45) still makes the front rows
    /// fold first.</summary>
    public const float MinRestRatio = 0.1f, VolumeFloorRatio = 0.05f;
    /// <summary>Largest push of a node by the road in one substep, m.</summary>
    public const float GroundStep = 0.004f;
    /// <summary>Beam-interior contacts with poles and spheres per step, and the beams' contact radius, m.</summary>
    public const int MaxEdgeContacts = 256;
    public const float EdgeRadius = 0.03f;
    /// <summary>A beam stretched plastically past this ratio of its rest length hardens (sheet metal does not draw out like
    /// chewing gum); past TensionMax it no longer yields.</summary>
    public const float TensionHarden = 1.15f, TensionMax = 1.4f;

    // Out[] layout.
    public const int OutPlasticWork = 0, OutMaxSpeed = 1, OutBad = 2, OutBrokeNow = 3, OutSolveMs = 4, OutMaxNode = 5, OutCount = 6;

    private static readonly ProfilerMarker SolveMarker = new ProfilerMarker("TestDrive.Lattice.Solve");

    /// <summary>One distance constraint, 32 bytes.</summary>
    public struct Beam
    {
        public int2 Nodes;
        public float Rest, Rest0, Compliance, Fy, BreakLimit;
        public byte Class, Flags;
        public ushort Slot;
    }

    public struct SortKey : IComparable<SortKey>
    {
        public float Key;
        public int Index;
        public int CompareTo(SortKey other) => Key.CompareTo(other.Key);
    }

    public static int SlotOf(TestDriveMember member, int index) => (int)member * SlotsPerMember + math.clamp(index, 0, SlotsPerMember - 1);

    /// <summary>harden(L0 / rest0): 1 at 0.7 and above, rising linearly to 4 at 0.45, 4 below.</summary>
    public static float Harden(float r)
    {
        if (r >= 0.7f) return 1f;
        if (r <= 0.45f) return 4f;
        return 1f + (0.7f - r) / 0.25f * 3f;
    }

    /// <summary>Tension: 1 up to TensionHarden x rest0, rising linearly to 4 at TensionMax.</summary>
    public static float HardenTension(float r)
    {
        if (r <= TensionHarden) return 1f;
        if (r >= TensionMax) return 4f;
        return 1f + (r - TensionHarden) / (TensionMax - TensionHarden) * 3f;
    }

    /// <summary>Sorts the beams by the distance of their midpoint to the impact, nearest first.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct SortJob : IJob
    {
        [ReadOnly] public NativeArray<float3> X;
        [ReadOnly] public NativeArray<Beam> Beams;
        public NativeArray<SortKey> Keys;
        public NativeArray<int> Order;
        public float3 Impact;

        public void Execute()
        {
            for (int i = 0; i < Beams.Length; i++)
            {
                Beam b = Beams[i];
                float3 m = 0.5f * (X[b.Nodes.x] + X[b.Nodes.y]);
                Keys[i] = new SortKey { Key = math.lengthsq(m - Impact), Index = i };
            }
            Keys.Sort();
            for (int i = 0; i < Beams.Length; i++) Order[i] = Keys[i].Index;
        }
    }

    /// <summary>One fixed step of the lattice: n substeps of predict, beams, volume floor, contacts and velocity update,
    /// then the per-node deformation gradients and the outputs.</summary>
    [BurstCompile(DisableSafetyChecks = true, CompileSynchronously = true)]
    public struct SolveJob : IJob
    {
        public NativeArray<float3> X, XPrev, V;
        [ReadOnly] public NativeArray<float3> Rest;
        [ReadOnly] public NativeArray<float> InvMass, Radius, MinRest;
        public NativeArray<byte> NodeFlags;
        [ReadOnly] public NativeArray<byte> NodeGroup, NodeRegion;
        public NativeArray<Beam> Beams;
        public NativeArray<int> Order;
        /// <summary>1 at activation: sort the beams by distance to <see cref="Impact"/> first.</summary>
        public int Resort;
        public float3 Impact;
        [ReadOnly] public NativeArray<int> CellCorners;
        [ReadOnly] public NativeArray<float3> CellMin, CellMax;
        [ReadOnly] public NativeArray<float> TetRest;
        [ReadOnly] public NativeArray<TestDriveObstacle> ObstaclesPrev, Obstacles;
        public int ObstacleCount;

        public NativeArray<float3x3> F;
        public NativeArray<int> FCount;
        public NativeArray<float> SlotStrain;
        public NativeArray<byte> SlotBroken;
        public NativeArray<int> GroupAlive;
        public NativeArray<byte> GroupDetached;
        public NativeArray<float> RegionCrush;
        public NativeArray<float3> RegionMin, RegionMax;
        public NativeArray<float> Out;

        public float3 GCar, ALin, AlphaAng, Omega, Com;
        public float Dt;
        public int Substeps;
        public float Mu;
        /// <summary>Velocity kept per substep: 0.995 while the car is crushing, lower once the impact is over so the
        /// structure's elastic ringing dies out and the lattice goes to sleep.</summary>
        public float Damping;
        /// <summary>Node speed limit in the car frame, m/s: 1.5 x the impact speed (at least 4 m/s, at most 40 m/s). Nodes are
        /// pushed by the obstacle at about the closing speed; anything faster is a light node flung by a stiff beam.</summary>
        public float SpeedCap;
        public int VolumeFloor;
        public float NsPerTick;

        public void Execute()
        {
            long t0 = ProfilerUnsafeUtility.Timestamp;
            SolveMarker.Begin();
            Solve();
            SolveMarker.End();
            Out[OutSolveMs] = (ProfilerUnsafeUtility.Timestamp - t0) * NsPerTick * 1e-6f;
        }

        private void Solve()
        {
            if (Resort != 0) Order.Sort(new NearestFirst { X = X, Beams = Beams, P = Impact });
            int n = math.max(1, Substeps);
            float h = Dt / n, h2 = h * h;
            float plastic = 0f;
            int broke = 0;
            int nodes = X.Length;
            // effective inverse masses for this step (pinned and frozen nodes are immovable)
            var w = new NativeArray<float>(nodes, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < nodes; i++) w[i] = Weight(i);
            // beams a pole or a sphere can reach this step: a narrow obstacle can slip between two node columns
            // (stations 0.3-0.7 m apart), so its contact also acts on the beams' interiors
            var edgeHits = new NativeArray<int2>(MaxEdgeContacts, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            int edgeCount = 0;
            for (int o = 0; o < ObstacleCount && edgeCount < MaxEdgeContacts; o++)
            {
                TestDriveObstacle cur = Obstacles[o];
                if (cur.Ground || (cur.Kind != TestDriveObstacle.Capsule && cur.Kind != TestDriveObstacle.Sphere)) continue;
                TestDriveObstacle prev = ObstaclesPrev[o];
                for (int e = 0; e < Beams.Length && edgeCount < MaxEdgeContacts; e++)
                {
                    Beam b = Beams[e];
                    if ((b.Flags & (FlagBroken | FlagGapStrut)) != 0 || w[b.Nodes.x] + w[b.Nodes.y] <= 0f) continue;
                    float3 xa = X[b.Nodes.x], xb = X[b.Nodes.y];
                    float3 mid = 0.5f * (xa + xb);
                    float reach = 0.5f * math.distance(xa, xb) + 0.12f;
                    Distance(cur, cur.Centre, mid, out float d1, out float3 _);
                    Distance(cur, prev.Centre, mid, out float d0, out float3 _);
                    if (math.min(d0, d1) < reach) edgeHits[edgeCount++] = new int2(o, e);
                }
            }
            for (int q = 0; q < n; q++)
            {
                float t = (q + 1f) / n;
                // (a) predict
                for (int i = 0; i < nodes; i++)
                {
                    XPrev[i] = X[i];
                    if ((NodeFlags[i] & (NodePinned | NodeFrozen)) != 0 || InvMass[i] <= 0f) continue;
                    float3 r = X[i] - Com;
                    float3 a = GCar - (ALin + math.cross(AlphaAng, r) + math.cross(Omega, math.cross(Omega, r)));
                    float3 v = (V[i] + h * a) * Damping;
                    float3 dx = h * v;
                    float lim = 0.3f * MinRest[i];
                    float l = math.length(dx);
                    if (l > lim && l > 1e-9f) { dx *= lim / l; v = dx / h; }
                    V[i] = v;
                    X[i] = X[i] + dx;
                }

                // (b) beams, Gauss-Seidel, nearest to the impact first
                for (int k = 0; k < Order.Length; k++)
                {
                    int e = Order[k];
                    Beam b = Beams[e];
                    if ((b.Flags & FlagBroken) != 0) continue;
                    if ((b.Flags & FlagAttachment) != 0 && SlotBroken[b.Slot] != 0) continue;
                    int ia = b.Nodes.x, ib = b.Nodes.y;
                    float wa = w[ia], wb = w[ib];
                    if (wa + wb <= 0f) continue;
                    float3 d = X[ib] - X[ia];
                    float l = math.length(d);
                    if (l < 1e-6f) continue;
                    float3 nrm = d / l;
                    if ((b.Flags & FlagGapStrut) != 0)
                    {
                        if (l >= b.Rest) continue;
                        float cg = l - b.Rest;
                        float dlg = -cg / (wa + wb);
                        float fg = math.abs(dlg / h2);
                        if (fg > b.Fy)
                        {
                            // The stop gives way (an engine sliding under the firewall): accept the new length.
                            float old = b.Rest;
                            b.Rest = math.max(l, 0.3f * b.Rest0);
                            plastic += b.Fy * math.abs(old - b.Rest);
                            Beams[e] = b;
                            cg = l - b.Rest;
                            dlg = -cg / (wa + wb);
                        }
                        X[ia] = X[ia] - wa * dlg * nrm;
                        X[ib] = X[ib] + wb * dlg * nrm;
                        continue;
                    }
                    float alphaT = b.Compliance / h2;
                    float c = l - b.Rest;
                    float dl = -c / (wa + wb + alphaT);
                    float f = -dl / h2;
                    // hardening only raises the yield force: below Fy nothing yields, skip the ratio work
                    float fyEff = b.Fy;
                    // attachments (suspension arms, engine mounts) bend at fy without hardening: they let go by tearing
                    // (tension strain), not by a compression force that only hardening could raise past the break limit
                    if (math.abs(f) > fyEff && (b.Flags & FlagAttachment) == 0)
                    {
                        float ratio = b.Rest / b.Rest0;
                        fyEff = b.Fy * (c < 0f ? Harden(ratio) : HardenTension(ratio));
                    }
                    bool dirty = false;
                    if (math.abs(f) > fyEff)
                    {
                        dirty = true;
                        // Plastic flow. The beam gives way, but it still resists with fy: of this substep's approach (or
                        // separation) of its ends it takes back at most the impulse fy * h, and never more than the
                        // approach itself, so crushed nodes stop with the obstacle instead of gliding on into the car.
                        float lPrev = math.distance(XPrev[ia], XPrev[ib]);
                        float moved = l - lPrev;
                        float maxCorr = fyEff * h2 * (wa + wb);
                        float corr = c < 0f ? math.clamp(-moved, 0f, maxCorr) : -math.clamp(moved, 0f, maxCorr);
                        float lNew = l + corr;
                        float target = lNew - math.sign(c) * fyEff * b.Compliance;
                        target = math.clamp(target, MinRestRatio * b.Rest0, TensionMax * b.Rest0);
                        plastic += fyEff * math.abs(target - b.Rest);
                        b.Rest = target;
                        // move the ends by the plastic correction, then the elastic remainder against the new rest length
                        float share = 1f / (wa + wb);
                        X[ia] = X[ia] - (wa * share * corr) * nrm;
                        X[ib] = X[ib] + (wb * share * corr) * nrm;
                        l = lNew;
                        c = l - b.Rest;
                        dl = -c / (wa + wb + alphaT);
                        // the force the yielding beam really carries (it decides breaking): the plastic impulse plus the
                        // elastic remainder
                        f = -(corr * share + dl) / h2;
                    }
                    if ((b.Flags & FlagBreakable) != 0)
                    {
                        // suspension arms bend a long way before a joint lets go: a wheel pushed back in a frontal hit
                        // stays on; covers tear at 30 %, everything else at 20 %
                        float limit = (b.Flags & FlagArm) != 0 ? 1.6f : (b.Flags & FlagTear30) != 0 ? 1.3f : 1.2f;
                        bool over = math.abs(f) > b.BreakLimit;
                        bool wasOver = (b.Flags & FlagOver) != 0;
                        if (l > limit * b.Rest0 || (over && wasOver))
                        {
                            b.Flags |= FlagBroken;
                            Beams[e] = b;
                            if ((b.Flags & FlagAttachment) != 0) SlotBroken[b.Slot] = 1;
                            broke++;
                            continue;
                        }
                        byte flags = over ? (byte)(b.Flags | FlagOver) : (byte)(b.Flags & ~FlagOver);
                        if (flags != b.Flags) { b.Flags = flags; dirty = true; }
                    }
                    if (dirty) Beams[e] = b;
                    X[ia] = X[ia] - wa * dl * nrm;
                    X[ib] = X[ib] + wb * dl * nrm;
                }

                // (c) volume floor: only a tetrahedron squashed below 15 % of its rest volume is pushed back
                if (VolumeFloor != 0)
                {
                    int cells = CellCorners.Length / 8;
                    for (int cidx = 0; cidx < cells; cidx++)
                    {
                        int o = cidx * 8;
                        for (int tet = 0; tet < 5; tet++)
                        {
                            float v0 = TetRest[cidx * 5 + tet];
                            if (v0 == 0f) continue;
                            int4 tc = Tet(tet);
                            int p0 = CellCorners[o + tc.x], p1 = CellCorners[o + tc.y], p2 = CellCorners[o + tc.z], p3 = CellCorners[o + tc.w];
                            ProjectVolume(p0, p1, p2, p3, v0);
                        }
                    }
                }

                // (d) contacts
                for (int i = 0; i < nodes; i++)
                {
                    if ((NodeFlags[i] & (NodePinned | NodeFrozen)) != 0 || InvMass[i] <= 0f) continue;
                    bool hub = (NodeFlags[i] & NodeHub) != 0;
                    float rad = Radius[i];
                    for (int o = 0; o < ObstacleCount; o++)
                    {
                        TestDriveObstacle cur = Obstacles[o];
                        if (hub && cur.Ground) continue;
                        TestDriveObstacle prev = ObstaclesPrev[o];
                        float3 centre = math.lerp(prev.Centre, cur.Centre, t);
                        float3 motion = (cur.Centre - prev.Centre) / n;
                        float3 p = X[i];
                        float dist;
                        float3 nrm;
                        if (cur.Kind == TestDriveObstacle.Plane)
                        {
                            TestDriveObstacle lerped = cur;
                            lerped.Axes.c1 = math.normalizesafe(math.lerp(prev.Axes.c1, cur.Axes.c1, t), cur.Axes.c1);
                            Distance(lerped, centre, p, out dist, out nrm);
                        }
                        else if (!Distance(cur, centre, p, Com, out dist, out nrm)) continue;
                        float pen = rad - dist;
                        if (pen <= 0f) continue;
                        // the road pushes a low node up by at most GroundStep per substep (a soft scrape, no fling)
                        if (cur.Ground) pen = math.min(pen, GroundStep);
                        p += nrm * pen;
                        // positional Coulomb friction against the obstacle's own motion
                        float3 rel = (p - XPrev[i]) - motion;
                        float3 tan = rel - math.dot(rel, nrm) * nrm;
                        float tl = math.length(tan);
                        if (tl > 1e-7f)
                        {
                            float limit = Mu * pen;
                            p -= tl <= limit ? tan : tan * (limit / tl);
                        }
                        X[i] = p;
                    }
                }

                // (d2) poles and spheres against the beams' interiors (the nodes themselves were handled above)
                for (int k = 0; k < edgeCount; k++)
                {
                    int2 hit = edgeHits[k];
                    Beam b = Beams[hit.y];
                    if ((b.Flags & FlagBroken) != 0 || ((b.Flags & FlagAttachment) != 0 && SlotBroken[b.Slot] != 0)) continue;
                    TestDriveObstacle cur = Obstacles[hit.x];
                    float3 centre = math.lerp(ObstaclesPrev[hit.x].Centre, cur.Centre, t);
                    int ia = b.Nodes.x, ib = b.Nodes.y;
                    float3 xa = X[ia], xb = X[ib];
                    float sa;
                    float3 onAxis;
                    if (cur.Kind == TestDriveObstacle.Capsule)
                    {
                        float3 axis = cur.Axes.c1 * cur.HalfExtents.y;
                        ClosestSegments(xa, xb, centre - axis, centre + axis, out sa, out onAxis);
                    }
                    else
                    {
                        float3 ab = xb - xa;
                        float len2 = math.lengthsq(ab);
                        sa = len2 > 1e-9f ? math.saturate(math.dot(centre - xa, ab) / len2) : 0f;
                        onAxis = centre;
                    }
                    if (sa <= 0.05f || sa >= 0.95f) continue;
                    float3 pt = math.lerp(xa, xb, sa);
                    float3 d = pt - onAxis;
                    float dist = math.length(d);
                    float reachR = cur.Radius + EdgeRadius;
                    if (dist >= reachR) continue;
                    float3 nrm = dist > 1e-6f ? d / dist : math.normalizesafe(Com - centre, new float3(1f, 0f, 0f));
                    float wa = w[ia] * (1f - sa), wb = w[ib] * sa;
                    float denom = wa * (1f - sa) + wb * sa;
                    if (denom < 1e-9f) continue;
                    float lambda = (reachR - dist) / denom;
                    X[ia] = xa + nrm * (lambda * wa);
                    X[ib] = xb + nrm * (lambda * wb);
                }

                // (e) velocities
                for (int i = 0; i < nodes; i++)
                {
                    if ((NodeFlags[i] & (NodePinned | NodeFrozen)) != 0 || InvMass[i] <= 0f) { V[i] = 0f; continue; }
                    float3 v = (X[i] - XPrev[i]) / h;
                    float s = math.length(v);
                    if (s > SpeedCap) v *= SpeedCap / s;
                    V[i] = v;
                }
            }

            w.Dispose();
            edgeHits.Dispose();
            // (f) deformation gradients and (g) outputs
            Gradients(X, CellCorners, CellMin, CellMax, F, FCount);
            Outputs(plastic, broke);
        }

        private float Weight(int i) => (NodeFlags[i] & (NodePinned | NodeFrozen)) != 0 ? 0f : InvMass[i];

        private void ProjectVolume(int a, int b, int c, int d, float v0)
        {
            float3 xa = X[a], xb = X[b], xc = X[c], xd = X[d];
            float vol = math.dot(math.cross(xb - xa, xc - xa), xd - xa) / 6f;
            float target = VolumeFloorRatio * v0;
            // v0 is signed; compare in the rest orientation
            if (v0 > 0f ? vol >= target : vol <= target) return;
            float3 gb = math.cross(xc - xa, xd - xa) / 6f;
            float3 gc = math.cross(xd - xa, xb - xa) / 6f;
            float3 gd = math.cross(xb - xa, xc - xa) / 6f;
            float3 ga = -(gb + gc + gd);
            float wa = Weight(a), wb = Weight(b), wc = Weight(c), wd = Weight(d);
            float denom = wa * math.lengthsq(ga) + wb * math.lengthsq(gb) + wc * math.lengthsq(gc) + wd * math.lengthsq(gd);
            if (denom < 1e-12f) return;
            float s = -(vol - target) / denom;
            // a squashed or inverted cell is eased back, at most VolumeStep per node and substep: a flattened nose pressed
            // against a wall must not fling its nodes (the full projection of an inverted tetrahedron moves them by
            // centimetres in one substep)
            float move = math.abs(s) * math.max(math.max(wa * math.length(ga), wb * math.length(gb)), math.max(wc * math.length(gc), wd * math.length(gd)));
            if (move > VolumeStep) s *= VolumeStep / move;
            X[a] = xa + s * wa * ga;
            X[b] = xb + s * wb * gb;
            X[c] = xc + s * wc * gc;
            X[d] = xd + s * wd * gd;
        }

        private void Outputs(float plastic, int broke)
        {
            float maxSpeed = 0f;
            bool bad = false;
            for (int r = 0; r < RegionCount; r++)
            {
                RegionCrush[r] = 0f;
                RegionMin[r] = new float3(float.MaxValue);
                RegionMax[r] = new float3(float.MinValue);
            }
            for (int i = 0; i < X.Length; i++)
            {
                float3 x = X[i];
                if (!math.all(math.isfinite(x)) || math.any(math.abs(x) > 10f)) bad = true;
                float s = math.length(V[i]);
                if (s > maxSpeed) maxSpeed = s;
                int r = NodeRegion[i];
                if (r >= RegionCount) continue;
                RegionMin[r] = math.min(RegionMin[r], x);
                RegionMax[r] = math.max(RegionMax[r], x);
                float3 rest = Rest[i];
                float inward;
                switch (r)
                {
                    case 0: case 1: inward = rest.z - x.z; break;
                    case 3: case 4: inward = x.z - rest.z; break;
                    case 6: inward = rest.y - x.y; break;
                    default:
                        inward = rest.x < -0.01f ? x.x - rest.x : rest.x > 0.01f ? rest.x - x.x : 0f;
                        break;
                }
                if (inward > RegionCrush[r]) RegionCrush[r] = inward;
            }
            for (int s = 0; s < SlotCount; s++) SlotStrain[s] = 0f;
            for (int g = 0; g < MaxGroups; g++) GroupAlive[g] = 0;
            for (int e = 0; e < Beams.Length; e++)
            {
                Beam b = Beams[e];
                bool broken = (b.Flags & FlagBroken) != 0 || ((b.Flags & FlagAttachment) != 0 && SlotBroken[b.Slot] != 0);
                if (broken)
                {
                    if ((b.Flags & FlagAttachment) == 0) SlotBroken[b.Slot] = 1;
                    continue;
                }
                float l = math.distance(X[b.Nodes.x], X[b.Nodes.y]);
                float strain = (b.Flags & FlagGapStrut) != 0 ? math.max(0f, 1f - b.Rest / b.Rest0) : math.abs(l / b.Rest0 - 1f);
                if (strain > SlotStrain[b.Slot]) SlotStrain[b.Slot] = strain;
                if ((b.Flags & FlagAttachment) != 0)
                {
                    int ga = NodeGroup[b.Nodes.x], gb = NodeGroup[b.Nodes.y];
                    int g = ga != 0 ? ga : gb;
                    if (g < MaxGroups) GroupAlive[g] = GroupAlive[g] + 1;
                }
            }
            // nodes left without a single beam stop (a torn-off scrap of a cover): they would fall through the car frame
            for (int i = 0; i < FCount.Length; i++) FCount[i] = 0;
            for (int e = 0; e < Beams.Length; e++)
            {
                Beam b = Beams[e];
                if ((b.Flags & (FlagBroken | FlagGapStrut)) != 0 || ((b.Flags & FlagAttachment) != 0 && SlotBroken[b.Slot] != 0)) continue;
                FCount[b.Nodes.x] = FCount[b.Nodes.x] + 1;
                FCount[b.Nodes.y] = FCount[b.Nodes.y] + 1;
            }
            maxSpeed = 0f;
            int maxNode = -1;
            for (int i = 0; i < X.Length; i++)
            {
                if (FCount[i] == 0 && (NodeFlags[i] & NodeFrozen) == 0)
                {
                    NodeFlags[i] = (byte)(NodeFlags[i] | NodeFrozen);
                    V[i] = 0f;
                }
                if ((NodeFlags[i] & (NodePinned | NodeFrozen)) != 0) continue;
                float s = math.length(V[i]);
                if (s > maxSpeed) { maxSpeed = s; maxNode = i; }
            }
            Out[OutMaxNode] = maxNode;
            Out[OutPlasticWork] = plastic;
            Out[OutMaxSpeed] = maxSpeed;
            Out[OutBad] = bad ? 1f : 0f;
            Out[OutBrokeNow] = broke;
        }
    }

    /// <summary>Beam order: the midpoint nearest to the impact first.</summary>
    public struct NearestFirst : System.Collections.Generic.IComparer<int>
    {
        [ReadOnly] public NativeArray<float3> X;
        [ReadOnly] public NativeArray<Beam> Beams;
        public float3 P;

        public int Compare(int a, int b)
        {
            Beam ba = Beams[a], bb = Beams[b];
            float da = math.lengthsq(0.5f * (X[ba.Nodes.x] + X[ba.Nodes.y]) - P);
            float db = math.lengthsq(0.5f * (X[bb.Nodes.x] + X[bb.Nodes.y]) - P);
            return da.CompareTo(db);
        }
    }

    /// <summary>Closest points of segments p1-q1 and p2-q2 (Ericson, Real-Time Collision Detection 5.1.9): the parameter on
    /// the first segment and the point on the second.</summary>
    public static void ClosestSegments(float3 p1, float3 q1, float3 p2, float3 q2, out float s, out float3 c2)
    {
        float3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = math.dot(d1, d1), e = math.dot(d2, d2), f = math.dot(d2, r);
        float t;
        const float eps = 1e-9f;
        if (a <= eps && e <= eps) { s = 0f; t = 0f; }
        else if (a <= eps) { s = 0f; t = math.saturate(f / e); }
        else
        {
            float c = math.dot(d1, r);
            if (e <= eps) { t = 0f; s = math.saturate(-c / a); }
            else
            {
                float b = math.dot(d1, d2);
                float denom = a * e - b * b;
                s = denom > eps ? math.saturate((b * f - c * e) / denom) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = math.saturate(-c / a); }
                else if (t > 1f) { t = 1f; s = math.saturate((b - c) / a); }
            }
        }
        c2 = p2 + d2 * t;
    }

    /// <summary>Recomputes the per-node gradients from the current nodes (debug deformation, repair).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct GradientJob : IJob
    {
        [ReadOnly] public NativeArray<float3> X;
        [ReadOnly] public NativeArray<int> CellCorners;
        [ReadOnly] public NativeArray<float3> CellMin, CellMax;
        public NativeArray<float3x3> F;
        public NativeArray<int> FCount;

        public void Execute() => Gradients(X, CellCorners, CellMin, CellMax, F, FCount);
    }

    /// <summary>Corners of the 5 tetrahedra of a hex (corner index = x + 2y + 4z).</summary>
    public static int4 Tet(int t)
    {
        switch (t)
        {
            case 0: return new int4(0, 1, 2, 4);
            case 1: return new int4(3, 2, 1, 7);
            case 2: return new int4(5, 1, 4, 7);
            case 3: return new int4(6, 2, 7, 4);
            default: return new int4(1, 2, 4, 7);
        }
    }

    /// <summary>Per node: the average of the adjacent cells' trilinear Jacobians at that corner.</summary>
    public static void Gradients(NativeArray<float3> x, NativeArray<int> corners, NativeArray<float3> cellMin, NativeArray<float3> cellMax,
        NativeArray<float3x3> f, NativeArray<int> count)
    {
        for (int i = 0; i < f.Length; i++) { f[i] = float3x3.zero; count[i] = 0; }
        int cells = corners.Length / 8;
        for (int c = 0; c < cells; c++)
        {
            int o = c * 8;
            float3 size = math.max(cellMax[c] - cellMin[c], new float3(1e-4f));
            for (int k = 0; k < 8; k++)
            {
                int dx = k & 1, dy = (k >> 1) & 1, dz = (k >> 2) & 1;
                int node = corners[o + k];
                float3 p = x[node];
                float3 ex = (x[corners[o + (k ^ 1)]] - p) * (dx == 0 ? 1f : -1f) / size.x;
                float3 ey = (x[corners[o + (k ^ 2)]] - p) * (dy == 0 ? 1f : -1f) / size.y;
                float3 ez = (x[corners[o + (k ^ 4)]] - p) * (dz == 0 ? 1f : -1f) / size.z;
                f[node] = f[node] + new float3x3(ex, ey, ez);
                count[node] = count[node] + 1;
            }
        }
        for (int i = 0; i < f.Length; i++)
        {
            if (count[i] > 0) f[i] = f[i] * (1f / count[i]);
            else f[i] = float3x3.identity;
        }
    }

    /// <summary>Signed distance of point p to the obstacle (centre already interpolated), and the outward unit normal.</summary>
    public static bool Distance(in TestDriveObstacle o, float3 centre, float3 p, out float dist, out float3 nrm) =>
        Distance(o, centre, p, new float3(float.NaN), out dist, out nrm);

    /// <summary>As above; a point inside a box leaves through the face of least penetration among the faces that look toward
    /// <paramref name="towards"/> (the car's centre of mass), so a deeply crushed node is never pushed out of a wall's far side.</summary>
    public static bool Distance(in TestDriveObstacle o, float3 centre, float3 p, float3 towards, out float dist, out float3 nrm)
    {
        switch (o.Kind)
        {
            case TestDriveObstacle.Plane:
            {
                nrm = o.Axes.c1;
                dist = math.dot(p - centre, nrm);
                return true;
            }
            case TestDriveObstacle.Sphere:
            {
                float3 d = p - centre;
                float l = math.length(d);
                nrm = l > 1e-6f ? d / l : new float3(0f, 1f, 0f);
                dist = l - o.Radius;
                return true;
            }
            case TestDriveObstacle.Capsule:
            {
                float3 axis = o.Axes.c1;
                float3 d = p - centre;
                float along = math.clamp(math.dot(d, axis), -o.HalfExtents.y, o.HalfExtents.y);
                float3 r = d - along * axis;
                float l = math.length(r);
                nrm = l > 1e-6f ? r / l : new float3(0f, 0f, 1f);
                dist = l - o.Radius;
                return true;
            }
            default:
            {
                float3 d = p - centre;
                float3 local = new float3(math.dot(d, o.Axes.c0), math.dot(d, o.Axes.c1), math.dot(d, o.Axes.c2));
                float3 he = o.HalfExtents;
                float3 q = math.abs(local) - he;
                if (math.any(q > 0f))
                {
                    float3 clamped = math.clamp(local, -he, he);
                    float3 diff = local - clamped;
                    float l = math.length(diff);
                    float3 dl = l > 1e-7f ? diff / l : new float3(0f, 0f, 1f);
                    nrm = math.normalizesafe(o.Axes.c0 * dl.x + o.Axes.c1 * dl.y + o.Axes.c2 * dl.z, new float3(0f, 0f, 1f));
                    dist = l;
                    return true;
                }
                // inside: out along the axis of least penetration, through a face that looks toward the car
                if (math.all(math.isfinite(towards)))
                {
                    float3 tc = towards - centre;
                    float3 tl = new float3(math.dot(tc, o.Axes.c0), math.dot(tc, o.Axes.c1), math.dot(tc, o.Axes.c2));
                    float best = float.MaxValue;
                    nrm = new float3(0f, 0f, 1f);
                    dist = 0f;
                    for (int ax = 0; ax < 3; ax++)
                    {
                        float3 axis = ax == 0 ? o.Axes.c0 : ax == 1 ? o.Axes.c1 : o.Axes.c2;
                        for (int sgn = -1; sgn <= 1; sgn += 2)
                        {
                            // only faces on the car's side of the box (the car's centre beyond that face's plane)
                            if (sgn * tl[ax] < he[ax]) continue;
                            float depth = he[ax] - sgn * local[ax];
                            if (depth < best) { best = depth; nrm = axis * sgn; dist = -depth; }
                        }
                    }
                    if (best < float.MaxValue) return true;
                }
                if (q.x >= q.y && q.x >= q.z) { nrm = o.Axes.c0 * math.sign(local.x == 0f ? 1f : local.x); dist = q.x; }
                else if (q.y >= q.z) { nrm = o.Axes.c1 * math.sign(local.y == 0f ? 1f : local.y); dist = q.y; }
                else { nrm = o.Axes.c2 * math.sign(local.z == 0f ? 1f : local.z); dist = q.z; }
                return true;
            }
        }
    }
}
