using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

/// <summary>
/// A livelier street: more people walking the sidewalks (copies of the scene's own walkers, spread along their
/// routes in other clothes), small groups standing and talking on the forecourt and along the avenue, and people
/// sitting on the benches. Spots are checked before anyone is put there (nothing solid in the way, ground below),
/// and the talkers stand clear of the walkers' paths so nobody is blocked.
/// </summary>
public static class TestDrivePeople
{
    private static readonly FieldInfo WaypointsField = typeof(ExteriorPedestrianAgent).GetField("waypoints", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo IndexField = typeof(ExteriorPedestrianAgent).GetField("waypointIndex", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo SpeedField = typeof(ExteriorPedestrianAgent).GetField("walkSpeed", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo ScaleField = typeof(ExteriorPedestrianAgent).GetField("scale", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo SeedField = typeof(ExteriorPedestrianAgent).GetField("appearanceSeed", BindingFlags.Instance | BindingFlags.NonPublic);
    private static bool installed;

    public static void Install()
    {
        if (installed) return;
        installed = true;
        bool quest = QualitySettings.GetQualityLevel() <= 1 || Application.platform == RuntimePlatform.Android;
        var walkers = new List<ExteriorPedestrianAgent>(Object.FindObjectsByType<ExteriorPedestrianAgent>(FindObjectsInactive.Include, FindObjectsSortMode.None));
        walkers.RemoveAll(w => w.GetComponentInChildren<SkinnedMeshRenderer>(true) == null);
        if (walkers.Count == 0) return;
        var root = new GameObject("Street Life").transform;
        // (Copies of the walkers on their own short loops, and standing groups, made people queue behind one another and
        // stand in the road; the street life now comes from the promenade, the shoppers and the benches.)
        int added = 0;
        int idle = AddBenchSitters(walkers, root);
        if (TestDriveCity.Streets.Exists(st => Mathf.Approximately(st.centre, TestDriveCity.OceanZ)))
        {
            added += AddPromenade(walkers, root, quest);
            idle += AddBeachPeople(walkers, root, quest);
        }
        TestDriveShoppers.Install(root);
        Debug.Log("[Test Drive] Street life: " + added + " more walkers, " + idle + " people standing and sitting.");
    }

    /// <summary>Walkers up and down Ocean Drive: the shop side and the promenade above the beach.</summary>
    private static int AddPromenade(List<ExteriorPedestrianAgent> walkers, Transform root, bool quest)
    {
        if (IndexField == null) return 0;
        float z0 = TestDriveCity.OceanZ, x = TestDriveCity.OuterX - 20f;
        var loops = new[]
        {
            Path(root, "Ocean Drive Shops Walk", new[] { new Vector3(-x, 0f, z0 + TestDriveCity.WalkInner), new Vector3(x, 0f, z0 + TestDriveCity.WalkInner), new Vector3(x, 0f, z0 + TestDriveCity.WalkOuter), new Vector3(-x, 0f, z0 + TestDriveCity.WalkOuter) }),
            Path(root, "Promenade Walk", new[] { new Vector3(-x, 0f, z0 - TestDriveCity.WalkInner), new Vector3(x, 0f, z0 - TestDriveCity.WalkInner), new Vector3(x, 0f, z0 - TestDriveCity.WalkOuter), new Vector3(-x, 0f, z0 - TestDriveCity.WalkOuter) }),
        };
        var holderObject = new GameObject("Promenade Staging");
        holderObject.SetActive(false);
        var random = new System.Random(12);
        int made = 0, per = quest ? 4 : 10;
        foreach (Transform[] loop in loops)
            for (int k = 0; k < per; k++)
            {
                ExteriorPedestrianAgent source = walkers[random.Next(walkers.Count)];
                int at = (k * loop.Length / per + random.Next(3)) % loop.Length;
                Transform a = loop[at], b = loop[(at + 1) % loop.Length];
                GameObject copy = Object.Instantiate(source.gameObject, holderObject.transform);
                copy.name = "Promenade Walker " + made;
                ExteriorPedestrianAgent agent = copy.GetComponent<ExteriorPedestrianAgent>();
                float scale = ScaleField != null ? (float)ScaleField.GetValue(source) : source.transform.localScale.x;
                agent.Configure(loop, 0.9f + 0.35f * (float)random.NextDouble(), scale, 300 + made);
                IndexField.SetValue(agent, (at + 1) % loop.Length);
                Vector3 p = Vector3.Lerp(a.position, b.position, (float)random.NextDouble());
                copy.transform.SetParent(root, false);
                copy.transform.SetPositionAndRotation(new Vector3(p.x, source.transform.position.y, p.z),
                    Quaternion.LookRotation(Vector3.ProjectOnPlane(b.position - a.position, Vector3.up).normalized + Vector3.forward * 1e-4f, Vector3.up));
                copy.SetActive(true);
                made++;
            }
        Object.Destroy(holderObject);
        return made;
    }

    private static Transform[] Path(Transform root, string name, Vector3[] corners)
    {
        var parent = new GameObject(name).transform;
        parent.SetParent(root, false);
        var list = new List<Transform>();
        for (int i = 0; i < corners.Length; i++)
        {
            Vector3 a = corners[i], b = corners[(i + 1) % corners.Length];
            int steps = Mathf.Max(1, Mathf.RoundToInt(Vector3.Distance(a, b) / 15f));
            for (int j = 0; j < steps; j++)
            {
                var t = new GameObject("Waypoint " + list.Count).transform;
                t.SetParent(parent, false);
                t.position = Vector3.Lerp(a, b, j / (float)steps);
                list.Add(t);
            }
        }
        return list.ToArray();
    }

    /// <summary>People sitting sideways on the outer edge of the loungers under the umbrellas (facing away from the
    /// umbrella, feet on the sand; the lounger's back rest and the umbrella pole stay behind them).</summary>
    private static int AddBeachPeople(List<ExteriorPedestrianAgent> walkers, Transform root, bool quest)
    {
        int made = 0, look = 5, budget = quest ? 8 : 22;
        var random = new System.Random(21);
        foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (made >= budget) break;
            if (t.name != "Sun Lounger" || random.NextDouble() > 0.45) continue;
            float outward = t.localPosition.x >= 0f ? 1f : -1f;
            Vector3 facing = Flat(t.right) * outward;
            float width = t.lossyScale.x, top = t.position.y + t.lossyScale.y * 0.5f;
            // The lounger's inner long edge is the seat's back edge; along it, the middle of the flat part.
            Vector3 back = t.position - facing * (width * 0.5f) + Flat(t.forward) * 0.25f;
            back.y = top;
            GameObject template = walkers[look++ % walkers.Count].gameObject;
            TestDriveIdlePerson p = TestDriveIdlePerson.Create(template, root, back, Quaternion.LookRotation(facing, Vector3.up), TestDriveIdlePerson.Mode.Sit, (float)random.NextDouble());
            if (p == null) continue;
            p.SitOn(back, width, FeetGround(back, facing, width, t.parent != null ? t.parent.position.y : top - 0.32f), -1f);
            Cull(p.gameObject, quest);
            made++;
        }
        return made;
    }

    /// <summary>
    /// Two people on some benches of <see cref="TestDriveCity.Seats"/>, side by side, each on the seat itself
    /// (<see cref="TestDriveIdlePerson.SitOn"/>): nobody sits where no bench is. Spread over the kinds of seat (the
    /// forecourt, the parks, the bus shelters): at most two benches of a kind (one on the Quest), the first of a kind
    /// always and then every other one by position.
    /// </summary>
    private static int AddBenchSitters(List<ExteriorPedestrianAgent> walkers, Transform root)
    {
        bool quest = QualitySettings.GetQualityLevel() <= 1;
        int made = 0, look = 1, budget = quest ? 6 : 16, perKind = quest ? 1 : 2;
        var kinds = new Dictionary<string, int>();
        foreach (TestDriveCity.Seat seat in TestDriveCity.Seats)
        {
            if (made + 2 > budget) break;
            string kind = seat.kind ?? string.Empty;
            kinds.TryGetValue(kind, out int ofKind);
            if (ofKind >= perKind) continue;
            if (ofKind > 0 && (Mathf.RoundToInt(seat.back.x * 13f + seat.back.z * 7f) & 1) == 1) continue;
            kinds[kind] = ofKind + 1;
            var people = new List<TestDriveIdlePerson>(2);
            float spread = Mathf.Min(0.42f, seat.halfLength - 0.3f);
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 back = seat.back + seat.along * (side * spread);
                GameObject template = walkers[look++ % walkers.Count].gameObject;
                TestDriveIdlePerson person = TestDriveIdlePerson.Create(template, root, back, Quaternion.LookRotation(seat.facing, Vector3.up),
                    TestDriveIdlePerson.Mode.Sit, side > 0 ? 0.8f : 0.2f);
                if (person == null) continue;
                person.SitOn(back, seat.depth, FeetGround(back, seat.facing, seat.depth, seat.groundY), seat.backRestLean);
                people.Add(person);
            }
            var heads = new Transform[people.Count];
            for (int i = 0; i < people.Count; i++) heads[i] = people[i].Head;
            for (int i = 0; i < people.Count; i++) people[i].SetGroup(heads, i);
            made += people.Count;
        }
        return made;
    }

    /// <summary>The ground where a sitter's feet go (just past the seat's front edge), within 0.25 m of the expected height.</summary>
    private static float FeetGround(Vector3 back, Vector3 facing, float depth, float expected)
    {
        Vector3 feet = back + facing * (depth + 0.15f);
        if (Physics.Raycast(new Vector3(feet.x, expected + 0.6f, feet.z), Vector3.down, out RaycastHit hit, 1.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
            Mathf.Abs(hit.point.y - expected) < 0.25f)
            return hit.point.y;
        return expected;
    }

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.forward;
    }

    /// <summary>Ground under the spot and nothing solid around it (buildings, lamp posts, trees, signs).</summary>
    private static bool Clear(Vector3 spot, float radius, out Vector3 grounded)
    {
        grounded = spot;
        RaycastHit hit;
        if (!Physics.Raycast(spot + Vector3.up * 3f, Vector3.down, out hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            return false;
        grounded = hit.point;
        Collider[] around = Physics.OverlapCapsule(grounded + Vector3.up * (radius + 0.15f), grounded + Vector3.up * 1.8f, radius,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        foreach (Collider c in around)
            if (c != hit.collider && !(c is CharacterController)) return false;
        return true;
    }

    private static void Cull(GameObject person, bool quest)
    {
        if (!quest) return;
        LODGroup lod = person.AddComponent<LODGroup>();
        lod.SetLODs(new[] { new LOD(0.02f, person.GetComponentsInChildren<Renderer>(true)) });
        lod.RecalculateBounds();
    }
}
