using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

/// <summary>
/// The Burst jobs behind <see cref="TestDriveDeform"/>: the one-off setup of a car (weld groups, the group-to-triangle
/// and group-to-vertex tables, a uniform grid over the rest positions, the crush limit of every vertex) and, per impact,
/// the plastic displacement of the vertices near it followed by the rotation of the normals of every weld group the
/// displacement touched. Written for this project; the ideas (Burst normal and bounds jobs, MeshData with jobs,
/// inverse-distance falloff) follow keenanwoodall/Deform (MIT), Unity-Technologies/MeshApiExamples (MIT) and
/// Randomation Vehicle Physics' VehicleDamage (MIT), from which no code is copied.
/// Every array is indexed by a car-wide vertex index: the vertices of all the car's deformable meshes, one after the
/// other. Positions used for the impact are in car space (nose +Z, wheels on y = 0); the vertex buffer the jobs write
/// is each mesh's own stream 0 (position, normal and, when the mesh has them, tangent; 32-bit floats).
/// </summary>
public static class TestDriveDeformJobs
{
    public const int KindDent = 0, KindPlane = 1, KindScrape = 2;

    /// <summary>One impact in car space.</summary>
    public struct Impact
    {
        public float3 Point;     // contact point
        public float3 Dir;       // unit, pointing into the car
        public float Depth;      // dent depth at the centre, plane advance, or scrape depth per tick
        public float Radius;     // dent or scrape radius
        public float3 Axis;      // pole dent: the pole's axis (unit); the dent is a cylinder around it
        public int Cylinder;     // 1 for a pole dent
        public float HalfSpan;   // plane crush: lateral half width of the crushed band
        public float ScrapeCap;  // scrape: the most a scrape may push a vertex in along Dir
        public int Kind;
        public int Clamps;       // 1 for the test car: keep the driver's eye bubble and the steering wheel clear
        public float3 Eye;
        public float EyeRadius;
        public float3 Wheel;
        public float WheelRadius;
    }

    /// <summary>The crush limits of the car's regions (car space).</summary>
    public struct Regions
    {
        public float FrontZ, RearZ, WheelRadius, BeltY;
        public float3 CabinMin, CabinMax;   // the cabin box shrunk 0.15 m in x; empty (min > max) for none
        public float Front, Rear, Side, Upper, Cabin;
    }

    public struct GridInfo
    {
        public float3 Origin;
        public float Cell;
        public int3 Dims;
    }

    /// <summary>A rest position snapped to the weld grid (0.1 mm): every vertex of one weld position computes exactly the
    /// same displacement, so the two sides of a UV seam or a hard edge can never drift apart.</summary>
    public static float3 Snap(float3 p) => math.round(p * 10000f) * 0.0001f;

    public static int CellIndex(float3 p, GridInfo g)
    {
        int3 c = math.clamp((int3)math.floor((p - g.Origin) / g.Cell), 0, g.Dims - 1);
        return (c.z * g.Dims.y + c.y) * g.Dims.x + c.x;
    }

    /// <summary>Crush limit by region: the crumple zones in front of the front axle and behind the rear axle, the
    /// sides between the axles below the window line, the pillars and roof above it, and the cabin, blended over a
    /// short band so a limit never steps from one vertex row to the next.</summary>
    public static float RegionLimit(float3 p, Regions r)
    {
        if (math.all(p >= r.CabinMin) && math.all(p <= r.CabinMax)) return r.Cabin;
        float middle = math.lerp(r.Side, r.Upper, math.smoothstep(r.BeltY - 0.05f, r.BeltY + 0.05f, p.y));
        float frontEdge = r.FrontZ - 0.2f * r.WheelRadius, rearEdge = r.RearZ + 0.2f * r.WheelRadius;
        float front = math.smoothstep(frontEdge - 0.2f, frontEdge, p.z);
        float rear = 1f - math.smoothstep(rearEdge, rearEdge + 0.2f, p.z);
        float limit = math.lerp(middle, r.Front, front);
        return math.lerp(limit, r.Rear, rear);
    }

    // ------------------------------------------------------------------ setup

    /// <summary>
    /// Builds everything the impacts need from the rest pose: car-space rest positions, the weld groups (one per
    /// position quantised to 0.1 mm and normal quantised to 2 x 8 bits octahedral, within one mesh: UV seams weld,
    /// hard edges stay apart), the rest normal of each group (area-weighted face normals), the group-to-triangle and
    /// group-to-vertex tables, the uniform grid, the crush limit of every vertex and the vertex buffer at rest.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct SetupJob : IJob
    {
        public int VertexCount, TriangleCount;
        public GridInfo Grid;
        public Regions Regions;

        [ReadOnly] public NativeArray<float3> RestLocal;
        [ReadOnly] public NativeArray<float3> RestNormal;
        [ReadOnly] public NativeArray<float4> RestTangent;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<float4x4> MeshToCar;
        [ReadOnly] public NativeArray<int> MeshStride;     // floats per vertex in the mesh's stream 0: 6 or 10
        [ReadOnly] public NativeArray<int> VertexOffset;   // float index of the vertex in VertexBuffer
        [ReadOnly] public NativeArray<int3> Triangles;     // car-wide vertex indices

        public NativeArray<float3> RestCar;
        public NativeArray<float> MaxDepth;
        public NativeArray<int> VertexGroup;
        public NativeArray<int> GroupCount;                // [0] = number of groups
        public NativeArray<float3> GroupRestNormal;        // sized VertexCount
        public NativeArray<int> GroupVertexStart;          // sized VertexCount + 1
        public NativeArray<int> GroupVertices;             // sized VertexCount
        public NativeArray<int> GroupTriangleStart;        // sized VertexCount + 1
        public NativeArray<int> GroupTriangles;            // sized TriangleCount * 3
        public NativeArray<int> CellStart;                 // sized cells + 1
        public NativeArray<int> CellVertices;              // sized VertexCount
        public NativeArray<float> VertexBuffer;
        public NativeParallelHashMap<int4, int> Weld;      // capacity VertexCount, empty

        public void Execute()
        {
            // Rest positions in car space, the vertex buffer at rest and each vertex's crush limit.
            for (int v = 0; v < VertexCount; v++)
            {
                int m = VertexMesh[v];
                float3 p = math.transform(MeshToCar[m], RestLocal[v]);
                RestCar[v] = p;
                MaxDepth[v] = RegionLimit(Snap(p), Regions);
                int o = VertexOffset[v];
                float3 l = RestLocal[v], n = RestNormal[v];
                VertexBuffer[o] = l.x; VertexBuffer[o + 1] = l.y; VertexBuffer[o + 2] = l.z;
                VertexBuffer[o + 3] = n.x; VertexBuffer[o + 4] = n.y; VertexBuffer[o + 5] = n.z;
                if (MeshStride[m] == 10)
                {
                    float4 t = RestTangent[v];
                    VertexBuffer[o + 6] = t.x; VertexBuffer[o + 7] = t.y; VertexBuffer[o + 8] = t.z; VertexBuffer[o + 9] = t.w;
                }
            }

            // Weld groups.
            int groups = 0;
            for (int v = 0; v < VertexCount; v++)
            {
                int3 q = (int3)math.round(RestCar[v] * 10000f);
                // Welding is within one mesh, so its own (local) normal is a consistent key.
                float3 nl = math.normalizesafe(RestNormal[v], new float3(0f, 1f, 0f));
                int key = (VertexMesh[v] << 16) | Octahedral(nl);
                var k = new int4(q, key);
                int g;
                if (!Weld.TryGetValue(k, out g))
                {
                    g = groups++;
                    Weld.TryAdd(k, g);
                }
                VertexGroup[v] = g;
            }
            GroupCount[0] = groups;

            // Group -> vertices.
            for (int g = 0; g <= groups; g++) GroupVertexStart[g] = 0;
            for (int v = 0; v < VertexCount; v++) GroupVertexStart[VertexGroup[v] + 1]++;
            for (int g = 0; g < groups; g++) GroupVertexStart[g + 1] += GroupVertexStart[g];
            var fill = new NativeArray<int>(groups, Allocator.Temp);
            for (int v = 0; v < VertexCount; v++)
            {
                int g = VertexGroup[v];
                GroupVertices[GroupVertexStart[g] + fill[g]++] = v;
            }

            // Group -> triangles (each triangle once per distinct group among its corners), and the groups' rest normals
            // from the same area-weighted face normals the impacts recompute, so an untouched group never turns.
            for (int g = 0; g < groups; g++) GroupRestNormal[g] = float3.zero;
            for (int g = 0; g <= groups; g++) GroupTriangleStart[g] = 0;
            for (int t = 0; t < TriangleCount; t++)
            {
                int3 tri = Triangles[t];
                int ga = VertexGroup[tri.x], gb = VertexGroup[tri.y], gc = VertexGroup[tri.z];
                float3 a = RestLocal[tri.x], b = RestLocal[tri.y], c = RestLocal[tri.z];
                float3 face = math.cross(b - a, c - a);
                GroupTriangleStart[ga + 1]++;
                GroupRestNormal[ga] += face;
                if (gb != ga)
                {
                    GroupTriangleStart[gb + 1]++;
                    GroupRestNormal[gb] += face;
                }
                if (gc != ga && gc != gb)
                {
                    GroupTriangleStart[gc + 1]++;
                    GroupRestNormal[gc] += face;
                }
            }
            for (int g = 0; g < groups; g++)
            {
                GroupTriangleStart[g + 1] += GroupTriangleStart[g];
                float3 n = GroupRestNormal[g];
                GroupRestNormal[g] = math.lengthsq(n) > 1e-24f ? math.normalize(n) : float3.zero;
                fill[g] = 0;
            }
            for (int t = 0; t < TriangleCount; t++)
            {
                int3 tri = Triangles[t];
                int ga = VertexGroup[tri.x], gb = VertexGroup[tri.y], gc = VertexGroup[tri.z];
                GroupTriangles[GroupTriangleStart[ga] + fill[ga]++] = t;
                if (gb != ga) GroupTriangles[GroupTriangleStart[gb] + fill[gb]++] = t;
                if (gc != ga && gc != gb) GroupTriangles[GroupTriangleStart[gc] + fill[gc]++] = t;
            }
            fill.Dispose();

            // Uniform grid over the rest positions.
            int cells = Grid.Dims.x * Grid.Dims.y * Grid.Dims.z;
            for (int c = 0; c <= cells; c++) CellStart[c] = 0;
            for (int v = 0; v < VertexCount; v++) CellStart[CellIndex(RestCar[v], Grid) + 1]++;
            for (int c = 0; c < cells; c++) CellStart[c + 1] += CellStart[c];
            var cursor = new NativeArray<int>(cells, Allocator.Temp);
            for (int v = 0; v < VertexCount; v++)
            {
                int c = CellIndex(RestCar[v], Grid);
                CellVertices[CellStart[c] + cursor[c]++] = v;
            }
            cursor.Dispose();
        }

        private static int Octahedral(float3 n)
        {
            n /= math.abs(n.x) + math.abs(n.y) + math.abs(n.z);
            float2 e = n.z >= 0f ? n.xy : (1f - math.abs(n.yx)) * math.select(new float2(-1f), new float2(1f), n.xy >= 0f);
            int2 q = (int2)math.round((e * 0.5f + 0.5f) * 255f);
            return (q.x & 255) | ((q.y & 255) << 8);
        }
    }

    // ------------------------------------------------------------------ one impact

    /// <summary>
    /// Moves the vertices near one impact. A dent (poles, cars, anything else) pushes vertices within the radius R in
    /// along the impact direction by depth * (1 - (r/R)^2)^2, roughened by simplex noise (0.7 to 1 of it), and pulls a rim of displaced
    /// metal out between 0.85 R and 1.2 R; r is the distance from the contact point, or for a pole from its axis, so a
    /// pole cuts a narrow groove through the whole height of the nose. A wall crushes everything within depth D of the contact plane into an
    /// accordion band (15 % of its former length, with small folds) across the contact's span. A scrape presses a few
    /// millimetres in, never more than its cap. The accumulated displacement is limited by each vertex's region, then
    /// kept out of the driver's eye bubble and away from the steering wheel. The moved vertices are listed for the
    /// normal job; the crush reached at the front, rear, left and right is written to Stats.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ImpactJob : IJob
    {
        public Impact Hit;
        public GridInfo Grid;
        public float MiddleZ;
        [ReadOnly] public NativeArray<int> CellStart;
        [ReadOnly] public NativeArray<int> CellVertices;
        [ReadOnly] public NativeArray<float3> RestCar;
        [ReadOnly] public NativeArray<float> MaxDepth;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<byte> MeshSkip;
        public NativeArray<float3> Displacement;
        public NativeArray<byte> Touched;
        public NativeList<int> TouchedList;
        public NativeList<int> Moved;
        /// <summary>[0] moved count, [1] deepest step along Dir, [2] front, [3] rear, [4] left, [5] right, [6] largest
        /// total displacement among the moved vertices.</summary>
        public NativeArray<float> Stats;

        private const float Band = 0.12f;
        /// <summary>How far along a pole's axis its dent reaches from the contact point: the car's whole height.</summary>
        private const float PoleReach = 1.6f;

        public void Execute()
        {
            Moved.Clear();
            for (int i = 0; i < Stats.Length; i++) Stats[i] = 0f;
            Impact h = Hit;
            float3 d = h.Dir;

            // The box of cells the impact can reach.
            float3 centre, half;
            if (h.Kind == KindPlane)
            {
                float behind = h.Depth + Band, ahead = 0.5f;
                centre = h.Point + d * ((behind - ahead) * 0.5f);
                float3 lateral = math.sqrt(math.saturate(1f - d * d)) * h.HalfSpan;
                half = math.abs(d) * ((behind + ahead) * 0.5f) + lateral;
            }
            else
            {
                float reach = h.Kind == KindDent ? h.Radius * 1.2f : h.Radius;
                centre = h.Point;
                half = new float3(reach);
                if (h.Kind == KindDent && h.Cylinder != 0)
                {
                    float3 a = math.abs(h.Axis);
                    half = a * PoleReach + math.sqrt(math.saturate(1f - a * a)) * reach;
                }
            }
            int3 lo = math.clamp((int3)math.floor((centre - half - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);
            int3 hi = math.clamp((int3)math.floor((centre + half - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);

            for (int z = lo.z; z <= hi.z; z++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                int cell = (z * Grid.Dims.y + y) * Grid.Dims.x + x;
                int end = CellStart[cell + 1];
                for (int i = CellStart[cell]; i < end; i++)
                {
                    int v = CellVertices[i];
                    if (MeshSkip[VertexMesh[v]] != 0) continue;
                    float3 x0 = Snap(RestCar[v]);
                    float3 before = Displacement[v];
                    float3 now = before;
                    float3 p = x0 + before;
                    if (h.Kind == KindDent)
                    {
                        float3 rel = p - h.Point;
                        if (h.Cylinder != 0) rel -= math.dot(rel, h.Axis) * h.Axis;
                        float r = math.length(rel);
                        float t = r / h.Radius;
                        if (t >= 1.2f) continue;
                        if (t < 1f)
                        {
                            float w = 1f - t * t;
                            // Roughened by noise between 0.7 and 1 of the depth, so the deepest point is the depth itself.
                            now += d * (h.Depth * w * w * (0.85f + 0.15f * noise.snoise(x0 * 9f)));
                        }
                        if (t > 0.85f)
                        {
                            float b = math.saturate((t - 0.85f) / 0.35f);
                            now -= d * (0.08f * h.Depth * 16f * b * b * (1f - b) * (1f - b));
                        }
                    }
                    else if (h.Kind == KindPlane)
                    {
                        float3 rel = p - h.Point;
                        float along = math.dot(rel, d);
                        float lateral = math.length(rel - along * d);
                        if (lateral >= h.HalfSpan) continue;
                        // s = dot(p - Point, -d): 0 at the contact plane, negative inside the car.
                        float s = -along;
                        float tt = s + h.Depth;
                        if (tt <= -Band * 0.5f) continue;
                        // s' = -D + 0.15 (s + D): the push along d is 0.85 (s + D), eased in over the transition band.
                        float ramp = tt >= Band * 0.5f ? tt : (tt + Band * 0.5f) * (tt + Band * 0.5f) / (2f * Band);
                        float ridge = 1f - math.abs(noise.snoise(x0 * 14f));
                        float fold = 0.02f * h.Depth * (ridge - 0.5f) * math.saturate(tt / Band);
                        float side = math.smoothstep(h.HalfSpan, h.HalfSpan - 0.25f, lateral);
                        now += d * ((0.85f * ramp + fold) * side);
                    }
                    else
                    {
                        float r = math.length(p - h.Point);
                        if (r >= h.Radius) continue;
                        float w = 1f - (r / h.Radius) * (r / h.Radius);
                        float pressed = math.dot(before, d);
                        if (pressed >= h.ScrapeCap) continue;
                        now += d * math.min(h.Depth * w * w, h.ScrapeCap - pressed);
                    }

                    // The region's crush limit.
                    float limit = MaxDepth[v];
                    float length = math.length(now);
                    if (length > limit) now *= limit / length;

                    // The driver's head and hands: no vertex may enter the eye bubble or come near the steering wheel
                    // (one that was already closer at rest may come no closer).
                    if (h.Clamps != 0)
                    {
                        now = KeepOut(x0, now, h.Eye, h.EyeRadius);
                        now = KeepOut(x0, now, h.Wheel, h.WheelRadius);
                    }

                    float3 step = now - before;
                    if (math.lengthsq(step) < 1e-12f) continue;
                    Displacement[v] = now;
                    Moved.Add(v);
                    if (Touched[v] == 0)
                    {
                        Touched[v] = 1;
                        TouchedList.Add(v);
                    }
                    Stats[1] = math.max(Stats[1], math.dot(step, d));
                    if (x0.z > MiddleZ) Stats[2] = math.max(Stats[2], -now.z);
                    else Stats[3] = math.max(Stats[3], now.z);
                    if (x0.x < 0f) Stats[4] = math.max(Stats[4], now.x);
                    else Stats[5] = math.max(Stats[5], -now.x);
                    Stats[6] = math.max(Stats[6], math.length(now));
                }
            }
            Stats[0] = Moved.Length;
        }

        private static float3 KeepOut(float3 rest, float3 displacement, float3 centre, float radius)
        {
            if (radius <= 0f) return displacement;
            float allowed = math.min(radius, math.length(rest - centre));
            float3 p = rest + displacement;
            float3 e = p - centre;
            float l = math.length(e);
            if (l >= allowed) return displacement;
            float3 outward = l > 1e-5f ? e / l : math.normalizesafe(rest - centre, new float3(0f, 1f, 0f));
            return centre + outward * allowed - rest;
        }
    }

    /// <summary>Scales the displacement of every touched vertex (the animated repair) and lists them as moved.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct ScaleJob : IJob
    {
        public float Factor;
        [ReadOnly] public NativeList<int> TouchedList;
        [ReadOnly] public NativeArray<float3> From;
        public NativeArray<float3> Displacement;
        public NativeList<int> Moved;

        public void Execute()
        {
            Moved.Clear();
            for (int i = 0; i < TouchedList.Length; i++)
            {
                int v = TouchedList[i];
                Displacement[v] = From[v] * Factor;
                Moved.Add(v);
            }
        }
    }

    // ------------------------------------------------------------------ normals

    /// <summary>
    /// Writes the moved vertices' positions into the vertex buffer, then re-orients the normals of every weld group
    /// that shares a triangle with a moved vertex: the group turns by the rotation from its rest normal to the sum of
    /// its deformed, area-weighted face normals, and every vertex of the group gets its own rest normal and tangent
    /// turned by that rotation. Authored smoothing and normal maps survive, and the two sides of a UV seam (one group)
    /// turn alike, so no seam line appears. Each mesh's range of rewritten vertices is returned for the upload.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct NormalJob : IJob
    {
        public int MeshCount;
        [ReadOnly] public NativeList<int> Moved;
        [ReadOnly] public NativeArray<float3> Displacement;
        [ReadOnly] public NativeArray<float3> RestLocal;
        [ReadOnly] public NativeArray<float3> RestNormal;
        [ReadOnly] public NativeArray<float4> RestTangent;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<int> VertexOffset;
        [ReadOnly] public NativeArray<int> VertexGroup;
        [ReadOnly] public NativeArray<int> MeshStride;
        [ReadOnly] public NativeArray<int> MeshFirstVertex;
        [ReadOnly] public NativeArray<float3x3> CarToMesh;
        [ReadOnly] public NativeArray<int3> Triangles;
        [ReadOnly] public NativeArray<int> GroupTriangleStart;
        [ReadOnly] public NativeArray<int> GroupTriangles;
        [ReadOnly] public NativeArray<int> GroupVertexStart;
        [ReadOnly] public NativeArray<int> GroupVertices;
        [ReadOnly] public NativeArray<float3> GroupRestNormal;
        public NativeArray<float> VertexBuffer;
        public NativeArray<byte> GroupDirty;
        public NativeList<int> DirtyGroups;
        public NativeList<int> MovedGroups;
        /// <summary>Per mesh: first and last rewritten vertex (mesh-local index); (int.MaxValue, -1) when none.</summary>
        public NativeArray<int2> MeshRange;
        public NativeArray<int> GroupsUpdated;

        public void Execute()
        {
            for (int m = 0; m < MeshCount; m++) MeshRange[m] = new int2(int.MaxValue, -1);
            for (int i = 0; i < Moved.Length; i++)
            {
                int v = Moved[i];
                int m = VertexMesh[v];
                float3 local = RestLocal[v] + math.mul(CarToMesh[m], Displacement[v]);
                int o = VertexOffset[v];
                VertexBuffer[o] = local.x;
                VertexBuffer[o + 1] = local.y;
                VertexBuffer[o + 2] = local.z;
                Mark(m, v);
            }

            // The groups of the moved vertices, each once (bit 2), then every group sharing a triangle with them (bit 1).
            MovedGroups.Clear();
            for (int i = 0; i < Moved.Length; i++)
            {
                int g = VertexGroup[Moved[i]];
                if ((GroupDirty[g] & 2) != 0) continue;
                GroupDirty[g] |= 2;
                MovedGroups.Add(g);
            }
            DirtyGroups.Clear();
            for (int i = 0; i < MovedGroups.Length; i++)
            {
                int g = MovedGroups[i];
                int end = GroupTriangleStart[g + 1];
                for (int k = GroupTriangleStart[g]; k < end; k++)
                {
                    int3 tri = Triangles[GroupTriangles[k]];
                    Dirty(VertexGroup[tri.x]);
                    Dirty(VertexGroup[tri.y]);
                    Dirty(VertexGroup[tri.z]);
                }
            }

            for (int i = 0; i < DirtyGroups.Length; i++)
            {
                int g = DirtyGroups[i];
                GroupDirty[g] = 0;
                float3 sum = float3.zero;
                int end = GroupTriangleStart[g + 1];
                for (int k = GroupTriangleStart[g]; k < end; k++)
                {
                    int3 tri = Triangles[GroupTriangles[k]];
                    float3 a = Position(tri.x), b = Position(tri.y), c = Position(tri.z);
                    sum += math.cross(b - a, c - a);
                }
                float3 rest = GroupRestNormal[g];
                quaternion q = quaternion.identity;
                if (math.lengthsq(sum) > 1e-24f && math.lengthsq(rest) > 0.5f) q = FromTo(rest, math.normalize(sum));
                int vEnd = GroupVertexStart[g + 1];
                for (int k = GroupVertexStart[g]; k < vEnd; k++)
                {
                    int v = GroupVertices[k];
                    int m = VertexMesh[v];
                    int o = VertexOffset[v];
                    float3 n = math.rotate(q, RestNormal[v]);
                    VertexBuffer[o + 3] = n.x;
                    VertexBuffer[o + 4] = n.y;
                    VertexBuffer[o + 5] = n.z;
                    if (MeshStride[m] == 10)
                    {
                        float4 rt = RestTangent[v];
                        float3 t = math.rotate(q, rt.xyz);
                        VertexBuffer[o + 6] = t.x;
                        VertexBuffer[o + 7] = t.y;
                        VertexBuffer[o + 8] = t.z;
                        VertexBuffer[o + 9] = rt.w;
                    }
                    Mark(m, v);
                }
            }
            GroupsUpdated[0] = DirtyGroups.Length;
        }

        private void Dirty(int g)
        {
            byte flags = GroupDirty[g];
            if ((flags & 1) != 0) return;
            GroupDirty[g] = (byte)(flags | 1);
            DirtyGroups.Add(g);
        }

        private float3 Position(int v)
        {
            int o = VertexOffset[v];
            return new float3(VertexBuffer[o], VertexBuffer[o + 1], VertexBuffer[o + 2]);
        }

        private void Mark(int m, int v)
        {
            int local = v - MeshFirstVertex[m];
            int2 r = MeshRange[m];
            MeshRange[m] = new int2(math.min(r.x, local), math.max(r.y, local));
        }

        private static quaternion FromTo(float3 a, float3 b)
        {
            float d = math.dot(a, b);
            if (d > 0.9999999f) return quaternion.identity;
            if (d < -0.9999f)
            {
                float3 axis = math.normalizesafe(math.cross(new float3(1f, 0f, 0f), a), new float3(0f, 0f, 1f));
                if (math.lengthsq(math.cross(new float3(1f, 0f, 0f), a)) < 1e-6f) axis = math.normalize(math.cross(new float3(0f, 1f, 0f), a));
                return quaternion.AxisAngle(axis, math.PI);
            }
            float3 c = math.cross(a, b);
            return math.normalize(new quaternion(c.x, c.y, c.z, 1f + d));
        }
    }

    // ------------------------------------------------------------------ rigid parts

    /// <summary>
    /// For each sample point (car space), the deformable vertex nearest to it at rest within <see cref="Reach"/>, or -1:
    /// the anchors a rigid part (one left out of the deformation by the vertex budget) follows the body by.
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AnchorJob : IJobParallelFor
    {
        public float Reach;
        public GridInfo Grid;
        [ReadOnly] public NativeArray<float3> Samples;
        [ReadOnly] public NativeArray<int> CellStart;
        [ReadOnly] public NativeArray<int> CellVertices;
        [ReadOnly] public NativeArray<float3> RestCar;
        [WriteOnly] public NativeArray<int> Nearest;

        public void Execute(int i)
        {
            float3 p = Samples[i];
            int3 lo = math.clamp((int3)math.floor((p - Reach - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);
            int3 hi = math.clamp((int3)math.floor((p + Reach - Grid.Origin) / Grid.Cell), 0, Grid.Dims - 1);
            int best = -1;
            float bestDistance = Reach * Reach;
            for (int z = lo.z; z <= hi.z; z++)
            for (int y = lo.y; y <= hi.y; y++)
            for (int x = lo.x; x <= hi.x; x++)
            {
                int cell = (z * Grid.Dims.y + y) * Grid.Dims.x + x;
                int end = CellStart[cell + 1];
                for (int k = CellStart[cell]; k < end; k++)
                {
                    int v = CellVertices[k];
                    float d = math.distancesq(RestCar[v], p);
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = v;
                    }
                }
            }
            Nearest[i] = best;
        }
    }

    // ------------------------------------------------------------------ repair

    /// <summary>Puts every vertex back at rest: zero displacement and the rest position, normal and tangent in the
    /// vertex buffer.</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct RestoreJob : IJob
    {
        public int VertexCount;
        [ReadOnly] public NativeArray<float3> RestLocal;
        [ReadOnly] public NativeArray<float3> RestNormal;
        [ReadOnly] public NativeArray<float4> RestTangent;
        [ReadOnly] public NativeArray<int> VertexMesh;
        [ReadOnly] public NativeArray<int> VertexOffset;
        [ReadOnly] public NativeArray<int> MeshStride;
        public NativeArray<float3> Displacement;
        public NativeArray<byte> Touched;
        public NativeList<int> TouchedList;

        public void Execute()
        {
            for (int v = 0; v < VertexCount; v++)
            {
                Displacement[v] = float3.zero;
                Touched[v] = 0;
                int o = VertexOffset[v];
                float3 l = RestLocal[v], n = RestNormal[v];
                VertexBuffer[o] = l.x; VertexBuffer[o + 1] = l.y; VertexBuffer[o + 2] = l.z;
                VertexBuffer[o + 3] = n.x; VertexBuffer[o + 4] = n.y; VertexBuffer[o + 5] = n.z;
                if (MeshStride[VertexMesh[v]] == 10)
                {
                    float4 t = RestTangent[v];
                    VertexBuffer[o + 6] = t.x; VertexBuffer[o + 7] = t.y; VertexBuffer[o + 8] = t.z; VertexBuffer[o + 9] = t.w;
                }
            }
            TouchedList.Clear();
        }

        public NativeArray<float> VertexBuffer;
    }

    // ------------------------------------------------------------------ mesh copy

    /// <summary>Packs the attributes other than position, normal and tangent of one source mesh, in their own formats,
    /// into one interleaved stream (the clone's stream 1). Attr: (source stream, source offset, size in bytes, target
    /// offset).</summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct PackJob : IJob
    {
        public int VertexCount, AttributeCount, TargetStride;
        public int4 SourceStride;
        [ReadOnly] public NativeArray<byte> Stream0, Stream1, Stream2, Stream3;
        [ReadOnly] public NativeArray<int4> Attributes;
        [WriteOnly] public NativeArray<byte> Target;

        public void Execute()
        {
            for (int a = 0; a < AttributeCount; a++)
            {
                int4 at = Attributes[a];
                int stride = at.x == 0 ? SourceStride.x : at.x == 1 ? SourceStride.y : at.x == 2 ? SourceStride.z : SourceStride.w;
                for (int v = 0; v < VertexCount; v++)
                {
                    int s = v * stride + at.y, t = v * TargetStride + at.w;
                    for (int b = 0; b < at.z; b++)
                    {
                        byte value = at.x == 0 ? Stream0[s + b] : at.x == 1 ? Stream1[s + b] : at.x == 2 ? Stream2[s + b] : Stream3[s + b];
                        Target[t + b] = value;
                    }
                }
            }
        }
    }
}
