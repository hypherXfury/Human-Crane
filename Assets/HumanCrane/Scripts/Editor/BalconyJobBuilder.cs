using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HumanCrane.EditorTools
{
    /// <summary>
    /// Human Crane → Balcony Job → Build Graybox Scene (new GDD, "First playable: the Balcony Job").
    ///
    /// Makes Assets/Scenes/BalconyJob.unity from the Prototype scene's systems (NetworkManager, UI, camera, light,
    /// GameSystem) and replaces its course with:
    /// - a suburban street: a house with a second-floor balcony (two green delivery zones), a flatbed truck with the
    ///   crate and the glass cabinet on it, a parked car (protected) in the swing path one way and a garden fence
    ///   (protected) the other way;
    /// - the human crane: a post on a turntable (Pivot), a beam on top (8.5 m up, 6 m out front, 4.8 m back with a
    ///   walkway for the Counterweight), a winch drum at the foot (Winch), a ladder, and one rope down to a hook block
    ///   (clip in there to be the Hook);
    /// - the loads: the crate (moved over from the Prototype's course) and a fragile glass cabinet, each with an orange
    ///   hook ring on top;
    /// - the job: lift 1 the crate to the balcony's left zone, lift 2 the glass cabinet to its right zone; 3 tip-overs
    ///   and the crew is fired; only fragile loads break; the clock starts when the crew climbs on.
    /// The Prototype scene itself is not changed. Running it again rebuilds the Balcony Job scene from scratch.
    /// All positions are constants below. Netcode IDs are assigned and the scene is saved.
    /// </summary>
    public static class BalconyJobBuilder
    {
        const string SourceScenePath = "Assets/Scenes/Protoype.unity";
        const string ScenePath = "Assets/Scenes/BalconyJob.unity";
        const string MaterialsFolder = "Assets/HumanCrane/Materials/Graybox";
        const string JobRootName = "Job_BalconyJob";

        // Layout (world space, the crane's post at the origin, +Z = toward the house)
        const float PivotHeight = 8.5f;             // beam pivot (top of the post): lifts the crate over the balcony rail
        const float TipArm = 6f;                    // beam tip, out front
        const float BackArm = 4.8f;                 // beam back end
        static readonly Vector3 CrateSpot = new Vector3(-4.24f, 0f, -4.24f); // on the truck bed, under the tip at yaw 225
        static readonly Vector3 CabinetSpot = new Vector3(-2.65f, 0f, -5.15f); // the bed's far end, under the tip at yaw ~207
        const float TruckBedTop = 1f;
        const float BalconyFloor = 3.25f;
        const float BalconyHalfWidth = 3.2f;       // 6.4 m wide: room for both loads side by side

        static Material grass, asphalt, pavement, wall, roof, trim, glass, truckPaint, carPaint, tyre, rigYellow, rigSteel, wood, ring, concrete;
        static Material darkWood, cabinetGlass, brass, china;

        // ================================================================== menu

        [MenuItem("Human Crane/Balcony Job/Build Graybox Scene", priority = 80)]
        static void BuildMenu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("Human Crane", "Exit Play Mode first.", "OK");
                return;
            }
            if (!File.Exists(SourceScenePath))
            {
                EditorUtility.DisplayDialog("Human Crane", $"Couldn't find {SourceScenePath} (its NetworkManager, UI and systems are copied).", "OK");
                return;
            }
            bool exists = File.Exists(ScenePath);
            if (!EditorUtility.DisplayDialog("Build the Balcony Job",
                    $"This {(exists ? "REBUILDS" : "creates")} {ScenePath} from the Prototype scene's systems, with a graybox " +
                    "suburban street, the human crane and the crate, then opens and saves it.\n\n" +
                    "The Prototype scene is not changed." + (exists ? "\n\nThe current Balcony Job scene is replaced." : ""),
                    exists ? "Rebuild" : "Build", "Cancel"))
            {
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Build();
        }

        [MenuItem("Human Crane/Balcony Job/Open Scene", priority = 81)]
        static void OpenMenu()
        {
            if (!File.Exists(ScenePath))
            {
                EditorUtility.DisplayDialog("Human Crane", "Build it first: Human Crane → Balcony Job → Build Graybox Scene.", "OK");
                return;
            }
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        /// <summary>Re-applies the graybox materials' settings (e.g. the cabinet glass) without rebuilding the scene.</summary>
        [MenuItem("Human Crane/Balcony Job/Refresh Graybox Materials", priority = 82)]
        static void RefreshMaterialsMenu()
        {
            LoadMaterials();
            AssetDatabase.SaveAssets();
            Debug.Log("[BalconyJobBuilder] Graybox materials refreshed (the glass cabinet's glass is a flat, see-through tint).");
        }

        // ================================================================== build

        static void Build()
        {
            if (File.Exists(ScenePath)) AssetDatabase.DeleteAsset(ScenePath);
            if (!AssetDatabase.CopyAsset(SourceScenePath, ScenePath))
            {
                EditorUtility.DisplayDialog("Human Crane", $"Couldn't copy {SourceScenePath} to {ScenePath}.", "OK");
                return;
            }
            Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            LoadMaterials();

            // 1. Keep the crate and the delivery zone from the old course; the course itself goes.
            Challenge oldChallenge = FindFirst<Challenge>(scene);
            Load crate = oldChallenge != null && oldChallenge.Load != null ? oldChallenge.Load : FindFirst<Load>(scene);
            DeliveryZone zone = oldChallenge != null ? oldChallenge.DeliveryZone : null;
            // Prefab instances can't be taken apart: unpack them first.
            if (oldChallenge != null) Unpack(oldChallenge.gameObject);
            if (crate != null) Unpack(crate.gameObject);

            var jobObject = new GameObject(JobRootName);
            SceneManager.MoveGameObjectToScene(jobObject, scene);
            Transform job = jobObject.transform;
            if (crate != null) crate.transform.SetParent(job, true);
            if (zone != null) zone.transform.SetParent(job, true);
            foreach (Challenge challenge in FindAll<Challenge>(scene))
            {
                if (challenge.gameObject != jobObject) Object.DestroyImmediate(challenge.gameObject);
            }

            // 2. The street.
            BuildStreet(Group(job, "Street"));
            BuildHouse(Group(job, "House"));
            BuildTruck(Group(job, "Truck"));
            Protect(BuildCar(Group(job, "Parked Car (protected)")), "the client's car", 150);
            Protect(BuildFence(Group(job, "Garden Fence (protected)")), "the garden fence", 75);

            // 3. The crane and its hook block (scene roots: they are NetworkObjects).
            RigHook hook = BuildHookBlock(scene);
            CraneRig rig = BuildRig(scene, hook);

            // 4. The loads on the truck bed, with their hook rings. Their delivery zones on the balcony.
            string crateNote = crate != null ? "crate from the Prototype course" : "new crate";
            if (crate == null) crate = BuildCrate(job);
            PlaceCrate(crate);
            Load cabinet = BuildGlassCabinet(job);
            zone = PlaceZone(job, zone, "Delivery Zone: crate (balcony, left)", new Vector3(-1.6f, BalconyFloor + 0.9f, 6.0f));
            DeliveryZone cabinetZone = PlaceZone(job, null, "Delivery Zone: glass cabinet (balcony, right)",
                new Vector3(1.6f, BalconyFloor + 0.9f, 6.0f));

            // 5. The job's rules, spawn points, and the systems pointed at it.
            Transform[] spawns = BuildSpawns(Group(job, "Spawn Points"));
            Challenge jobChallenge = jobObject.AddComponent<Challenge>();
            var so = new SerializedObject(jobChallenge);
            so.FindProperty("challengeName").stringValue = "The Balcony Job (graybox)";
            so.FindProperty("objective").stringValue =
                "Be the crane: lift the crate and then the glass cabinet off the truck onto the balcony.";
            so.FindProperty("load").objectReferenceValue = crate;
            so.FindProperty("deliveryZone").objectReferenceValue = zone;
            SerializedProperty lifts = so.FindProperty("lifts");
            lifts.arraySize = 2;
            SetLift(lifts.GetArrayElementAtIndex(0), "the crate", crate, zone,
                "Lift the crate off the truck, over the railing, into the LEFT green zone on the balcony.");
            SetLift(lifts.GetArrayElementAtIndex(1), "the glass cabinet", cabinet, cabinetZone,
                "FRAGILE. Gently into the RIGHT green zone, beside the crate. Don't let it swing into anything.");
            SerializedProperty spawnList = so.FindProperty("spawnPoints");
            spawnList.arraySize = spawns.Length;
            for (int i = 0; i < spawns.Length; i++) spawnList.GetArrayElementAtIndex(i).objectReferenceValue = spawns[i];
            so.FindProperty("ropeBudget").intValue = 1;
            so.FindProperty("ropeLength").floatValue = 8f;
            so.FindProperty("parTime").floatValue = 360f;
            so.FindProperty("timeLimit").floatValue = 600f; // GDD: a job is 8-12 minutes
            so.FindProperty("resetTimePenalty").floatValue = 15f;
            so.FindProperty("killHeight").floatValue = -10f;
            so.FindProperty("onlyFragileLoadsBreak").boolValue = true;
            so.FindProperty("clockStartsWhenCrewClimbsOn").boolValue = true;
            so.FindProperty("maxTipOvers").intValue = 3;
            so.FindProperty("showTutorialHints").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();

            ChallengeManager manager = FindFirst<ChallengeManager>(scene);
            if (manager != null)
            {
                var managerSo = new SerializedObject(manager);
                SerializedProperty list = managerSo.FindProperty("challenges");
                list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = jobChallenge;
                managerSo.ApplyModifiedPropertiesWithoutUndo();
            }

            Camera camera = Camera.main != null ? Camera.main : FindFirst<Camera>(scene);
            if (camera != null)
            {
                camera.transform.position = new Vector3(14f, 10f, -16f);
                camera.transform.LookAt(new Vector3(-1f, 4f, 0f));
            }

            int problems = SaveScene(scene);
            string message =
                $"Built and saved {ScenePath}.\n\n" +
                "• Street: house with a second-floor balcony (two green zones), flatbed truck, parked car and garden fence " +
                "(both protected)\n" +
                "• Crane: post + turntable (PIVOT), beam 8.5 m up with a walkway (COUNTERWEIGHT, via the ladder), winch drum (WINCH), " +
                "rope + hook block (HOOK)\n" +
                $"• Loads: {crateNote} (lift 1) and a fragile glass cabinet (lift 2), each with an orange hook ring\n" +
                "• Job: 10 min, 3 tip-overs and you're fired, the clock starts when the crew climbs on\n\n" +
                "Next:\n" +
                "1. Human Crane → Character → Build Worker Animator Controllers (adds the Hang state).\n" +
                "2. If you use the toon look: Human Crane → Art → Use Toon Shader again (new graybox materials).\n" +
                "3. Press Play and host. Walk to the rig and press E at a part.";
            if (problems > 0) message += $"\n\n{problems} Netcode ID problem(s) remain: save the scene (Ctrl+S) and build again.";
            Debug.Log("[BalconyJobBuilder] " + message.Replace("\n", " "));
            EditorUtility.DisplayDialog("Human Crane", message, "OK");
        }

        // ================================================================== street, house, vehicles

        static void BuildStreet(Transform parent)
        {
            BoxMinMax(parent, "Ground", new Vector3(-34f, -1f, -22f), new Vector3(34f, 0f, 26f), grass);
            BoxMinMax(parent, "Road", new Vector3(-34f, 0f, -20f), new Vector3(34f, 0.02f, -11f), asphalt);
            BoxMinMax(parent, "Pavement", new Vector3(-34f, 0f, -11f), new Vector3(34f, 0.04f, -8.5f), pavement);
            BoxMinMax(parent, "Driveway", new Vector3(-9.5f, 0f, -8.5f), new Vector3(-1.2f, 0.03f, -0.5f), pavement);
            BoxMinMax(parent, "Path to the door", new Vector3(-4.6f, 0f, 2.2f), new Vector3(-2.6f, 0.03f, 7.2f), pavement);
            // Road markings
            for (float x = -30f; x < 32f; x += 6f)
            {
                BoxMinMax(parent, "Road Line", new Vector3(x, 0.02f, -15.6f), new Vector3(x + 3f, 0.03f, -15.4f), trim, collider: false);
            }
            // Low hedge along the pavement (gap at the driveway), trees and a street lamp.
            BoxMinMax(parent, "Hedge West", new Vector3(-24f, 0f, -8.3f), new Vector3(-9.8f, 0.8f, -7.7f), grass);
            BoxMinMax(parent, "Hedge East", new Vector3(4f, 0f, -8.3f), new Vector3(24f, 0.8f, -7.7f), grass);
            Tree(parent, new Vector3(11f, 0f, -3f));
            Tree(parent, new Vector3(-15f, 0f, 3f));
            Tree(parent, new Vector3(13f, 0f, 5f));
            Box(parent, "Street Lamp", new Vector3(5f, 2.5f, -9.4f), new Vector3(0.14f, 5f, 0.14f), rigSteel);
            Box(parent, "Street Lamp Head", new Vector3(5f, 5f, -9.9f), new Vector3(0.3f, 0.14f, 1f), rigSteel, collider: false);
        }

        static void Tree(Transform parent, Vector3 foot)
        {
            Primitive(PrimitiveType.Cylinder, parent, "Tree Trunk", foot + Vector3.up * 1.2f, Quaternion.identity,
                new Vector3(0.35f, 1.2f, 0.35f), wood, collider: true);
            Primitive(PrimitiveType.Sphere, parent, "Tree Crown", foot + Vector3.up * 3.3f, Quaternion.identity,
                new Vector3(3f, 2.8f, 3f), grass, collider: false);
        }

        static void BuildHouse(Transform parent)
        {
            // Solid two-storey block, front (with the balcony) facing the crane at z = 7.2.
            BoxMinMax(parent, "House", new Vector3(-7f, 0f, 7.2f), new Vector3(7f, 6.4f, 17.2f), wall);
            BoxMinMax(parent, "Roof", new Vector3(-7.3f, 6.4f, 6.9f), new Vector3(7.3f, 6.7f, 17.5f), roof);
            BoxMinMax(parent, "Roof Parapet", new Vector3(-7.3f, 6.7f, 6.9f), new Vector3(7.3f, 7.05f, 7.15f), roof);
            BoxMinMax(parent, "Chimney", new Vector3(4.2f, 6.7f, 13f), new Vector3(5f, 8f, 13.8f), roof);
            BoxMinMax(parent, "Floor Band", new Vector3(-7.05f, 3.05f, 7.1f), new Vector3(7.05f, 3.25f, 7.2f), trim, collider: false);

            // Ground floor: door and windows. Upper floor: balcony door and windows.
            BoxMinMax(parent, "Front Door", new Vector3(-4.2f, 0f, 7.08f), new Vector3(-3f, 2.2f, 7.2f), wood, collider: false);
            Window(parent, new Vector3(0.5f, 0.9f, 7.1f), new Vector3(2.7f, 2.3f, 7.2f));
            Window(parent, new Vector3(3.6f, 0.9f, 7.1f), new Vector3(5.8f, 2.3f, 7.2f));
            Window(parent, new Vector3(-6.4f, 0.9f, 7.1f), new Vector3(-4.8f, 2.3f, 7.2f));
            Window(parent, new Vector3(-1.1f, BalconyFloor, 7.1f), new Vector3(1.1f, 5.6f, 7.2f)); // balcony door
            Window(parent, new Vector3(-5.8f, 4f, 7.1f), new Vector3(-3.6f, 5.5f, 7.2f));
            Window(parent, new Vector3(3.6f, 4f, 7.1f), new Vector3(5.8f, 5.5f, 7.2f));

            // Second-floor balcony: 6.4 m wide (the crate and the cabinet side by side), 2.4 m deep, 0.75 m railing
            // (every load has to be lifted over it).
            const float b = BalconyHalfWidth;
            BoxMinMax(parent, "Balcony Floor", new Vector3(-b, 3f, 4.8f), new Vector3(b, BalconyFloor, 7.2f), concrete);
            BoxMinMax(parent, "Balcony Rail Front", new Vector3(-b, BalconyFloor, 4.8f), new Vector3(b, BalconyFloor + 0.75f, 4.92f), trim);
            BoxMinMax(parent, "Balcony Rail West", new Vector3(-b, BalconyFloor, 4.8f), new Vector3(-b + 0.12f, BalconyFloor + 0.75f, 7.2f), trim);
            BoxMinMax(parent, "Balcony Rail East", new Vector3(b - 0.12f, BalconyFloor, 4.8f), new Vector3(b, BalconyFloor + 0.75f, 7.2f), trim);
            BoxMinMax(parent, "Balcony Bracket West", new Vector3(-b + 0.2f, 2.3f, 6.6f), new Vector3(-b + 0.4f, 3f, 7.2f), trim, collider: false);
            BoxMinMax(parent, "Balcony Bracket East", new Vector3(b - 0.4f, 2.3f, 6.6f), new Vector3(b - 0.2f, 3f, 7.2f), trim, collider: false);
        }

        static void Window(Transform parent, Vector3 min, Vector3 max)
        {
            BoxMinMax(parent, "Window Frame", min - new Vector3(0.08f, 0.08f, 0f), max + new Vector3(0.08f, 0.08f, 0f), trim, collider: false);
            BoxMinMax(parent, "Window", min - new Vector3(0f, 0f, 0.02f), max, glass, collider: false);
        }

        static void BuildTruck(Transform parent)
        {
            // Flatbed along X on the driveway; the crate stands on the bed under the beam tip (yaw 225).
            BoxMinMax(parent, "Chassis", new Vector3(-6.6f, 0.45f, -5.5f), new Vector3(-2.2f, 0.75f, -3.5f), rigSteel);
            BoxMinMax(parent, "Bed", new Vector3(-6.4f, 0.75f, -5.7f), new Vector3(-2.1f, TruckBedTop, -3.3f), wood);
            BoxMinMax(parent, "Cab", new Vector3(-8.3f, 0.45f, -5.6f), new Vector3(-6.5f, 2.6f, -3.4f), truckPaint);
            BoxMinMax(parent, "Windscreen", new Vector3(-8.34f, 1.6f, -5.4f), new Vector3(-8.3f, 2.4f, -3.6f), glass, collider: false);
            foreach (float x in new[] { -7.6f, -5.6f, -3.1f })
            {
                foreach (float z in new[] { -5.62f, -3.38f })
                {
                    Primitive(PrimitiveType.Cylinder, parent, "Wheel", new Vector3(x, 0.42f, z), Quaternion.Euler(90f, 0f, 0f),
                        new Vector3(0.84f, 0.14f, 0.84f), tyre, collider: false);
                }
            }
        }

        static Transform BuildCar(Transform parent)
        {
            // In the swing path between the truck and the house (the short way round). Protected (GDD): don't drop
            // anything on it.
            BoxMinMax(parent, "Car Body", new Vector3(-7.75f, 0.35f, 0f), new Vector3(-5.85f, 1.05f, 4.2f), carPaint);
            BoxMinMax(parent, "Car Cabin", new Vector3(-7.6f, 1.05f, 0.9f), new Vector3(-6f, 1.65f, 3f), glass);
            foreach (float z in new[] { 0.8f, 3.4f })
            {
                foreach (float x in new[] { -7.78f, -5.82f })
                {
                    Primitive(PrimitiveType.Cylinder, parent, "Wheel", new Vector3(x, 0.35f, z), Quaternion.Euler(0f, 0f, 90f),
                        new Vector3(0.7f, 0.1f, 0.7f), tyre, collider: false);
                }
            }
            return parent;
        }

        static Transform BuildFence(Transform parent)
        {
            // A white picket fence across the swing path the long way round (east of the crane), 1 m high.
            const float x0 = 3.4f, x1 = 9.2f, z = 1.2f;
            GameObject solid = BoxMinMax(parent, "Fence (collider)", new Vector3(x0, 0f, z - 0.06f), new Vector3(x1, 1f, z + 0.06f), trim);
            solid.GetComponent<MeshRenderer>().enabled = false; // one collider for the whole fence; the pickets show it
            BoxMinMax(parent, "Rail Low", new Vector3(x0, 0.32f, z - 0.05f), new Vector3(x1, 0.4f, z + 0.01f), trim, collider: false);
            BoxMinMax(parent, "Rail High", new Vector3(x0, 0.72f, z - 0.05f), new Vector3(x1, 0.8f, z + 0.01f), trim, collider: false);
            for (float x = x0 + 0.05f; x < x1; x += 0.22f)
            {
                BoxMinMax(parent, "Picket", new Vector3(x, 0f, z), new Vector3(x + 0.09f, 0.98f, z + 0.03f), trim, collider: false);
            }
            for (float x = x0; x <= x1 + 0.01f; x += 1.45f)
            {
                BoxMinMax(parent, "Post", new Vector3(x - 0.05f, 0f, z - 0.06f), new Vector3(x + 0.05f, 1.05f, z + 0.06f), trim, collider: false);
            }
            // A flower bed behind it (what the fence protects).
            BoxMinMax(parent, "Flower Bed", new Vector3(x0 + 0.3f, 0f, z + 0.3f), new Vector3(x1 - 0.3f, 0.18f, z + 1.4f), roof, collider: false);
            return parent;
        }

        static void Protect(Transform root, string displayName, int penalty)
        {
            ProtectedObject protectedObject = root.gameObject.AddComponent<ProtectedObject>();
            var so = new SerializedObject(protectedObject);
            so.FindProperty("displayName").stringValue = displayName;
            so.FindProperty("penalty").intValue = penalty;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void SetLift(SerializedProperty lift, string liftName, Load load, DeliveryZone zone, string objective)
        {
            lift.FindPropertyRelative("liftName").stringValue = liftName;
            lift.FindPropertyRelative("objective").stringValue = objective;
            lift.FindPropertyRelative("load").objectReferenceValue = load;
            lift.FindPropertyRelative("zone").objectReferenceValue = zone;
        }

        static Transform[] BuildSpawns(Transform parent)
        {
            var positions = new[]
            {
                new Vector3(1.2f, 0.05f, -3.2f), new Vector3(2.8f, 0.05f, -3.2f),
                new Vector3(1.2f, 0.05f, -4.8f), new Vector3(2.8f, 0.05f, -4.8f),
            };
            var result = new Transform[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var go = new GameObject("Spawn P" + (i + 1));
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(positions[i], Quaternion.Euler(0f, -30f, 0f)); // facing the crane
                result[i] = go.transform;
            }
            return result;
        }

        // ================================================================== the crane

        static CraneRig BuildRig(Scene scene, RigHook hook)
        {
            var rigObject = new GameObject("CraneRig");
            SceneManager.MoveGameObjectToScene(rigObject, scene);
            Transform rigRoot = rigObject.transform;
            rigObject.AddComponent<NetworkObject>();

            var colliders = new List<Collider>();

            // Static: a pad in the lawn and the base ring the turntable sits on.
            Primitive(PrimitiveType.Cylinder, rigRoot, "Pad", new Vector3(0f, 0.02f, 0f), Quaternion.identity,
                new Vector3(4.8f, 0.02f, 4.8f), concrete, collider: true);
            Primitive(PrimitiveType.Cylinder, rigRoot, "Base Ring", new Vector3(0f, 0.1f, 0f), Quaternion.identity,
                new Vector3(3.3f, 0.06f, 3.3f), rigSteel, collider: true);

            // Turntable (turns with the Pivot): deck, post, ladder, drum, stations.
            Transform turntable = Group(rigRoot, "Turntable");
            turntable.localPosition = new Vector3(0f, 0.16f, 0f);
            RotationOnly(turntable.gameObject.AddComponent<NetworkTransform>(), x: false, y: true);

            const float deckTop = 0.12f; // local
            colliders.Add(LocalPrimitive(PrimitiveType.Cylinder, turntable, "Deck", new Vector3(0f, 0.06f, 0f), Quaternion.identity,
                new Vector3(3.1f, 0.06f, 3.1f), rigYellow, true));
            float postHeight = PivotHeight - 0.16f - deckTop;
            colliders.Add(LocalBox(turntable, "Post", new Vector3(0f, deckTop + postHeight * 0.5f, 0f), new Vector3(0.44f, postHeight, 0.44f), rigSteel, true));

            // Ladder up the back of the post (the Counterweight climbs it).
            LocalBox(turntable, "Ladder Rail L", new Vector3(-0.2f, deckTop + postHeight * 0.5f, -0.34f), new Vector3(0.05f, postHeight, 0.05f), rigYellow, false);
            LocalBox(turntable, "Ladder Rail R", new Vector3(0.2f, deckTop + postHeight * 0.5f, -0.34f), new Vector3(0.05f, postHeight, 0.05f), rigYellow, false);
            for (float y = deckTop + 0.35f; y < deckTop + postHeight - 0.2f; y += 0.32f)
            {
                LocalBox(turntable, "Ladder Rung", new Vector3(0f, y, -0.34f), new Vector3(0.4f, 0.04f, 0.04f), rigYellow, false);
            }

            // Pivot handles on the post, Winch drum on a frame.
            LocalBox(turntable, "Pivot Handle", new Vector3(0.26f, deckTop + 1.15f, 0f), new Vector3(0.08f, 0.06f, 0.55f), rigYellow, false);
            Transform drum = LocalPrimitive(PrimitiveType.Cylinder, turntable, "Winch Drum", new Vector3(-0.8f, deckTop + 0.5f, 0.45f),
                Quaternion.Euler(0f, 0f, 90f), new Vector3(0.6f, 0.35f, 0.6f), wood, true).transform;
            colliders.Add(drum.GetComponent<Collider>());
            LocalBox(turntable, "Drum Frame A", new Vector3(-1.22f, deckTop + 0.3f, 0.45f), new Vector3(0.06f, 0.6f, 0.5f), rigSteel, false);
            LocalBox(turntable, "Drum Frame B", new Vector3(-0.38f, deckTop + 0.3f, 0.45f), new Vector3(0.06f, 0.6f, 0.5f), rigSteel, false);
            LocalBox(turntable, "Crank", new Vector3(-1.3f, deckTop + 0.5f, 0.6f), new Vector3(0.05f, 0.05f, 0.3f), rigYellow, false);

            Transform cwStation = Marker(turntable, "Station Counterweight (ladder)", new Vector3(0f, deckTop, -0.75f));
            Transform pivotStation = Marker(turntable, "Station Pivot", new Vector3(0.62f, deckTop, 0f));
            Transform winchStation = Marker(turntable, "Station Winch", new Vector3(-0.8f, deckTop, 1.15f));

            // Beam on top of the post (tilts with the balance).
            Transform beamPivot = Group(turntable, "Beam Pivot");
            beamPivot.localPosition = new Vector3(0f, PivotHeight - 0.16f, 0f);
            RotationOnly(beamPivot.gameObject.AddComponent<NetworkTransform>(), x: true, y: false);

            LocalBox(beamPivot, "Head", Vector3.zero, new Vector3(0.62f, 0.5f, 0.72f), rigYellow, false);
            float beamLength = TipArm + BackArm;
            colliders.Add(LocalBox(beamPivot, "Beam", new Vector3(0f, 0f, (TipArm - BackArm) * 0.5f), new Vector3(0.34f, 0.32f, beamLength), rigSteel, true));
            const float walkwayTop = 0.21f;
            colliders.Add(LocalBox(beamPivot, "Walkway", new Vector3(0f, walkwayTop - 0.025f, -(BackArm + 0.5f) * 0.5f),
                new Vector3(0.62f, 0.05f, BackArm - 0.5f), wood, true));
            LocalBox(beamPivot, "Back Stop", new Vector3(0f, walkwayTop + 0.15f, -BackArm + 0.03f), new Vector3(0.62f, 0.3f, 0.06f), rigYellow, false);
            LocalPrimitive(PrimitiveType.Cylinder, beamPivot, "Tip Sheave", new Vector3(0f, -0.14f, TipArm - 0.08f),
                Quaternion.Euler(0f, 0f, 90f), new Vector3(0.3f, 0.06f, 0.3f), rigYellow, false);
            Transform tip = Marker(beamPivot, "Tip (rope)", new Vector3(0f, -0.24f, TipArm - 0.08f));

            CraneRig rig = rigObject.AddComponent<CraneRig>();
            var so = new SerializedObject(rig);
            so.FindProperty("turntable").objectReferenceValue = turntable;
            so.FindProperty("beamPivot").objectReferenceValue = beamPivot;
            so.FindProperty("tip").objectReferenceValue = tip;
            so.FindProperty("winchDrum").objectReferenceValue = drum;
            so.FindProperty("counterweightStation").objectReferenceValue = cwStation;
            so.FindProperty("pivotStation").objectReferenceValue = pivotStation;
            so.FindProperty("winchStation").objectReferenceValue = winchStation;
            so.FindProperty("hookBlock").objectReferenceValue = hook;
            so.FindProperty("walkwayHeight").floatValue = walkwayTop;
            so.FindProperty("backArmMax").floatValue = BackArm - 0.2f;
            so.FindProperty("startYaw").floatValue = 180f;
            SerializedProperty list = so.FindProperty("rigColliders");
            list.arraySize = colliders.Count;
            for (int i = 0; i < colliders.Count; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = colliders[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            // Show the rig at its start pose in the editor too.
            turntable.localRotation = Quaternion.Euler(0f, 180f, 0f);
            return rig;
        }

        static RigHook BuildHookBlock(Scene scene)
        {
            var go = new GameObject("Crane Hook");
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.position = new Vector3(0f, 0.3f, -TipArm + 0.08f); // under the tip at the start yaw (180)
            go.AddComponent<NetworkObject>();
            var body = go.AddComponent<Rigidbody>();
            body.mass = 12f;
            body.linearDamping = 0.05f;
            body.angularDamping = 0.6f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(0.32f, 0.44f, 0.22f);

            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();
            RigHook hook = go.AddComponent<RigHook>();

            // Look: the low-poly hook block if the pack is in the project, else a yellow block with a hook.
            GameObject model = FindModel("SM_HookBlock");
            if (model != null)
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
                instance.transform.SetParent(go.transform, false);
                foreach (Collider c in instance.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                Bounds bounds = RendererBounds(instance);
                float size = Mathf.Max(0.01f, bounds.size.y);
                instance.transform.localScale = Vector3.one * (0.6f / size);
                bounds = RendererBounds(instance);
                instance.transform.position += go.transform.position - bounds.center;
            }
            else
            {
                LocalBox(go.transform, "Block", new Vector3(0f, 0.06f, 0f), new Vector3(0.3f, 0.32f, 0.2f), rigYellow, false);
                LocalBox(go.transform, "Hook", new Vector3(0f, -0.16f, 0f), new Vector3(0.06f, 0.18f, 0.06f), rigSteel, false);
                LocalBox(go.transform, "Hook Lip", new Vector3(0.05f, -0.24f, 0f), new Vector3(0.12f, 0.05f, 0.06f), rigSteel, false);
            }
            return hook;
        }

        // ================================================================== the crate and the zone

        static Load BuildCrate(Transform parent)
        {
            GameObject go = Primitive(PrimitiveType.Cube, parent, "Crate", CrateSpot + Vector3.up * (TruckBedTop + 0.7f), Quaternion.identity,
                Vector3.one * 1.4f, wood, collider: true);
            go.AddComponent<NetworkObject>();
            var body = go.AddComponent<Rigidbody>();
            body.mass = 120f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();
            return go.AddComponent<Load>();
        }

        static void PlaceCrate(Load crate)
        {
            // The old course's rope sockets are not used by the crane.
            foreach (RopeAttachPoint socket in crate.GetComponentsInChildren<RopeAttachPoint>(true))
            {
                if (socket == null) continue; // went with a parent socket
                if (socket.gameObject != crate.gameObject) Object.DestroyImmediate(socket.gameObject);
                else Object.DestroyImmediate(socket);
            }
            foreach (RigAttachPoint old in crate.GetComponentsInChildren<RigAttachPoint>(true))
            {
                if (old != null) Object.DestroyImmediate(old.gameObject);
            }

            // Bottom on the truck bed, centred under the beam tip, square to the truck. (A hanging load keeps its turn,
            // so it arrives square to the balcony railing too.)
            crate.transform.rotation = Quaternion.identity;
            Bounds bounds = ColliderBounds(crate.gameObject);
            Vector3 target = new Vector3(CrateSpot.x, TruckBedTop + 0.02f, CrateSpot.z);
            crate.transform.position += target - new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            bounds = ColliderBounds(crate.gameObject);

            // Orange hook ring on top (GDD: the orange ring on each load is its attachment point). Built unparented,
            // then attached keeping its size (the crate may be a scaled cube).
            var ringObject = new GameObject("Hook Ring");
            ringObject.transform.SetPositionAndRotation(new Vector3(bounds.center.x, bounds.max.y + 0.03f, bounds.center.z), crate.transform.rotation);
            ringObject.AddComponent<RigAttachPoint>();
            Primitive(PrimitiveType.Cylinder, ringObject.transform, "Ring", ringObject.transform.position, ringObject.transform.rotation,
                new Vector3(0.38f, 0.02f, 0.38f), ring, collider: false);
            Primitive(PrimitiveType.Cube, ringObject.transform, "Loop", ringObject.transform.position + Vector3.up * 0.08f,
                ringObject.transform.rotation, new Vector3(0.28f, 0.14f, 0.05f), ring, collider: false);
            ringObject.transform.SetParent(crate.transform, true);
        }

        /// <summary>
        /// The fragile load (new GDD: "Fragile (glass cabinet): light, breaks on hard contact; slow, careful lifts").
        /// A dark wood display cabinet with glass doors, sides and shelves and the client's china inside, built from
        /// plain boxes. Its "Glass" parts crack where it is hit and shatter at 100% (LoadDamageVisuals, Assembled).
        /// </summary>
        static Load BuildGlassCabinet(Transform parent)
        {
            const float width = 1f, height = 1.6f, depth = 0.5f;
            var go = new GameObject("Glass Cabinet");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(new Vector3(CabinetSpot.x, TruckBedTop + 0.02f, CabinetSpot.z), Quaternion.identity);
            Transform root = go.transform;

            go.AddComponent<NetworkObject>();
            var collider = go.AddComponent<BoxCollider>();
            collider.size = new Vector3(width, height, depth);
            collider.center = new Vector3(0f, height * 0.5f, 0f);
            var body = go.AddComponent<Rigidbody>();
            body.mass = 45f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();

            // Frame: plinth, top, back, corner posts and the door stile (dark wood).
            LocalBox(root, "Plinth", new Vector3(0f, 0.06f, 0f), new Vector3(width, 0.12f, depth), darkWood, false);
            LocalBox(root, "Top", new Vector3(0f, height - 0.04f, 0f), new Vector3(width, 0.08f, depth), darkWood, false);
            LocalBox(root, "Back Panel", new Vector3(0f, 0.82f, -depth * 0.5f + 0.015f), new Vector3(width - 0.08f, 1.4f, 0.03f), darkWood, false);
            for (int i = 0; i < 4; i++)
            {
                float sx = i % 2 == 0 ? -1f : 1f;
                float sz = i < 2 ? -1f : 1f;
                LocalBox(root, "Corner Post", new Vector3(sx * (width * 0.5f - 0.03f), 0.82f, sz * (depth * 0.5f - 0.03f)),
                    new Vector3(0.06f, 1.4f, 0.06f), darkWood, false);
            }
            LocalBox(root, "Door Stile", new Vector3(0f, 0.82f, depth * 0.5f - 0.012f), new Vector3(0.035f, 1.4f, 0.024f), darkWood, false);

            // Glass (every part named "Glass ..." cracks and shatters): two doors, two sides, two shelves.
            LocalBox(root, "Glass Door Left", new Vector3(-0.235f, 0.82f, depth * 0.5f - 0.012f), new Vector3(0.42f, 1.36f, 0.01f), cabinetGlass, false);
            LocalBox(root, "Glass Door Right", new Vector3(0.235f, 0.82f, depth * 0.5f - 0.012f), new Vector3(0.42f, 1.36f, 0.01f), cabinetGlass, false);
            LocalBox(root, "Glass Side Left", new Vector3(-width * 0.5f + 0.012f, 0.82f, 0f), new Vector3(0.01f, 1.36f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Glass Side Right", new Vector3(width * 0.5f - 0.012f, 0.82f, 0f), new Vector3(0.01f, 1.36f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Glass Shelf Low", new Vector3(0f, 0.6f, 0f), new Vector3(width - 0.1f, 0.015f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Glass Shelf High", new Vector3(0f, 1.08f, 0f), new Vector3(width - 0.1f, 0.015f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Handle", new Vector3(0.06f, 0.85f, depth * 0.5f + 0.008f), new Vector3(0.02f, 0.14f, 0.02f), brass, false);

            // The client's best china.
            LocalPrimitive(PrimitiveType.Cylinder, root, "Vase", new Vector3(-0.24f, 0.72f, 0f), Quaternion.identity,
                new Vector3(0.12f, 0.11f, 0.12f), china, false);
            LocalPrimitive(PrimitiveType.Cylinder, root, "Teapot", new Vector3(0.22f, 1.17f, 0.03f), Quaternion.identity,
                new Vector3(0.16f, 0.08f, 0.16f), china, false);
            LocalPrimitive(PrimitiveType.Cube, root, "Plate", new Vector3(0.2f, 0.76f, -0.17f), Quaternion.Euler(-12f, 0f, 0f),
                new Vector3(0.26f, 0.26f, 0.015f), china, false);
            LocalPrimitive(PrimitiveType.Cube, root, "Plate", new Vector3(-0.22f, 1.24f, -0.17f), Quaternion.Euler(-12f, 0f, 0f),
                new Vector3(0.24f, 0.24f, 0.015f), china, false);

            // Orange hook ring on top (built unparented, then attached keeping its size).
            var ringObject = new GameObject("Hook Ring");
            ringObject.transform.SetPositionAndRotation(root.TransformPoint(new Vector3(0f, height + 0.03f, 0f)), root.rotation);
            ringObject.AddComponent<RigAttachPoint>();
            Primitive(PrimitiveType.Cylinder, ringObject.transform, "Ring", ringObject.transform.position, ringObject.transform.rotation,
                new Vector3(0.3f, 0.02f, 0.3f), ring, collider: false);
            Primitive(PrimitiveType.Cube, ringObject.transform, "Loop", ringObject.transform.position + Vector3.up * 0.07f,
                ringObject.transform.rotation, new Vector3(0.22f, 0.12f, 0.05f), ring, collider: false);
            ringObject.transform.SetParent(root, true);

            Load load = go.AddComponent<Load>();
            var so = new SerializedObject(load);
            so.FindProperty("displayName").stringValue = "Glass Cabinet";
            so.FindProperty("archetype").enumValueIndex = (int)Load.Archetype.Fragile;
            so.FindProperty("useCustomCenterOfMass").boolValue = true;
            so.FindProperty("customCenterOfMass").vector3Value = new Vector3(0f, 0.55f, 0f); // heavy base: hangs upright
            so.FindProperty("maxDamage").floatValue = 100f;
            so.FindProperty("safeImpactSpeed").floatValue = 1.6f;
            so.FindProperty("damagePerImpactSpeed").floatValue = 22f;
            so.FindProperty("fragile").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            LoadDamageVisuals visuals = go.AddComponent<LoadDamageVisuals>();
            var visualsSo = new SerializedObject(visuals);
            visualsSo.FindProperty("style").enumValueIndex = (int)LoadDamageVisuals.Style.Assembled;
            visualsSo.ApplyModifiedPropertiesWithoutUndo();
            return load;
        }

        static DeliveryZone PlaceZone(Transform parent, DeliveryZone zone, string zoneName, Vector3 center)
        {
            if (zone == null)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(parent, false);
                var ghost = AssetDatabase.LoadAssetAtPath<Material>("Assets/HumanCrane/Materials/M_Ghost.mat");
                if (ghost != null) go.GetComponent<MeshRenderer>().sharedMaterial = ghost;
                zone = go.AddComponent<DeliveryZone>();
            }
            Transform t = zone.transform;
            t.name = zoneName;
            // Half the balcony each (the tip reaches about 5.7 m out at either side).
            t.SetPositionAndRotation(center, Quaternion.identity);
            t.localScale = new Vector3(2.9f, 1.8f, 2.2f);
            var box = zone.GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
                box.center = Vector3.zero;
                box.size = Vector3.one;
            }
            return zone;
        }

        // ================================================================== building blocks

        static void RotationOnly(NetworkTransform networkTransform, bool x, bool y)
        {
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncPositionX = networkTransform.SyncPositionY = networkTransform.SyncPositionZ = false;
            networkTransform.SyncRotAngleX = x;
            networkTransform.SyncRotAngleY = y;
            networkTransform.SyncRotAngleZ = false;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            networkTransform.InLocalSpace = true;
            networkTransform.Interpolate = true;
        }

        static Transform Group(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        static Transform Marker(Transform parent, string name, Vector3 localPosition)
        {
            Transform t = Group(parent, name);
            t.localPosition = localPosition;
            return t;
        }

        static GameObject Primitive(PrimitiveType type, Transform parent, string name, Vector3 position, Quaternion rotation,
            Vector3 scale, Material material, bool collider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(position, rotation);
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        static Collider LocalPrimitive(PrimitiveType type, Transform parent, string name, Vector3 localPosition, Quaternion localRotation,
            Vector3 scale, Material material, bool collider)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = localRotation;
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            return collider ? go.GetComponent<Collider>() : null;
        }

        static Collider LocalBox(Transform parent, string name, Vector3 localCenter, Vector3 size, Material material, bool collider)
        {
            Collider c = LocalPrimitive(PrimitiveType.Cube, parent, name, localCenter, Quaternion.identity, size, material, collider);
            return c;
        }

        static GameObject Box(Transform parent, string name, Vector3 center, Vector3 size, Material material, bool collider = true)
        {
            return Primitive(PrimitiveType.Cube, parent, name, center, Quaternion.identity, size, material, collider);
        }

        static GameObject BoxMinMax(Transform parent, string name, Vector3 min, Vector3 max, Material material, bool collider = true)
        {
            return Box(parent, name, (min + max) * 0.5f, max - min, material, collider);
        }

        static void Unpack(GameObject go)
        {
            if (go == null || !PrefabUtility.IsPartOfPrefabInstance(go)) return;
            GameObject root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root != null) PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        }

        static Bounds RendererBounds(GameObject go)
        {
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.one * 0.1f);
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer r in renderers) bounds.Encapsulate(r.bounds);
            return bounds;
        }

        static Bounds ColliderBounds(GameObject go)
        {
            Physics.SyncTransforms();
            bool has = false;
            var bounds = new Bounds(go.transform.position, Vector3.zero);
            foreach (Collider c in go.GetComponentsInChildren<Collider>(true))
            {
                if (c.isTrigger || !c.enabled) continue;
                if (!has) bounds = c.bounds;
                else bounds.Encapsulate(c.bounds);
                has = true;
            }
            return has ? bounds : RendererBounds(go);
        }

        static GameObject FindModel(string name)
        {
            foreach (string guid in AssetDatabase.FindAssets(name + " t:Model", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) == name) return AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }
            return null;
        }

        static T FindFirst<T>(Scene scene) where T : Component
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                T found = root.GetComponentInChildren<T>(true);
                if (found != null) return found;
            }
            return null;
        }

        static List<T> FindAll<T>(Scene scene) where T : Component
        {
            var result = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects()) result.AddRange(root.GetComponentsInChildren<T>(true));
            return result;
        }

        // ================================================================== materials

        static void LoadMaterials()
        {
            if (!AssetDatabase.IsValidFolder(MaterialsFolder)) AssetDatabase.CreateFolder("Assets/HumanCrane/Materials", "Graybox");
            grass = LoadOrCreate("M_GB_Grass", new Color(0.42f, 0.62f, 0.32f));
            asphalt = LoadOrCreate("M_GB_Asphalt", new Color(0.2f, 0.2f, 0.22f));
            pavement = LoadOrCreate("M_GB_Pavement", new Color(0.68f, 0.66f, 0.62f));
            wall = LoadOrCreate("M_GB_Wall", new Color(0.9f, 0.82f, 0.68f));
            roof = LoadOrCreate("M_GB_Roof", new Color(0.55f, 0.26f, 0.2f));
            trim = LoadOrCreate("M_GB_Trim", new Color(0.96f, 0.96f, 0.94f));
            glass = LoadOrCreate("M_GB_Window", new Color(0.45f, 0.65f, 0.8f));
            truckPaint = LoadOrCreate("M_GB_Truck", new Color(0.2f, 0.42f, 0.8f));
            carPaint = LoadOrCreate("M_GB_Car", new Color(0.85f, 0.18f, 0.15f));
            tyre = LoadOrCreate("M_GB_Tyre", new Color(0.08f, 0.08f, 0.08f));
            rigYellow = LoadOrCreate("M_GB_RigYellow", new Color(0.95f, 0.72f, 0.08f));
            rigSteel = LoadOrCreate("M_GB_RigSteel", new Color(0.32f, 0.33f, 0.36f));
            wood = LoadOrCreate("M_GB_Wood", new Color(0.65f, 0.45f, 0.25f));
            ring = LoadOrCreate("M_GB_HookRing", new Color(1f, 0.48f, 0.08f));
            concrete = LoadOrCreate("M_GB_Concrete", new Color(0.72f, 0.72f, 0.7f));
            darkWood = LoadOrCreate("M_GB_DarkWood", new Color(0.36f, 0.22f, 0.13f));
            brass = LoadOrCreate("M_GB_Brass", new Color(0.85f, 0.68f, 0.3f));
            china = LoadOrCreate("M_GB_China", new Color(0.95f, 0.95f, 0.98f));
            cabinetGlass = LoadOrCreateGlass("M_GB_CabinetGlass", new Color(0.72f, 0.86f, 0.95f, 0.28f));
        }

        /// <summary>
        /// See-through glass: a flat, pale tint (URP Unlit, transparent). Unlit on purpose: shiny Lit glass kept the
        /// sun's highlight at full strength ("preserve specular"), and with the scene's bloom the panes flared into a
        /// white glare next to the crate. Rebuilt every time, so an older glossy version gets fixed too. (The toon
        /// installer leaves see-through materials as they are.)
        /// </summary>
        static Material LoadOrCreateGlass(string name, Color color)
        {
            string path = MaterialsFolder + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool created = material == null;

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Transparent");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (created) material = new Material(shader);
            else if (shader != null && material.shader != shader) material.shader = shader;

            material.shaderKeywords = new string[0]; // drop the old Lit glass's keywords (premultiply, specular...)
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0f);
            if (material.HasProperty("_SpecularHighlights")) material.SetFloat("_SpecularHighlights", 0f);
            if (material.HasProperty("_EnvironmentReflections")) material.SetFloat("_EnvironmentReflections", 0f);
            if (material.HasProperty("_BlendModePreserveSpecular")) material.SetFloat("_BlendModePreserveSpecular", 0f);
            if (material.HasProperty("_Surface"))
            {
                material.SetFloat("_Surface", 1f); // transparent
                if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f); // alpha
                material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (material.HasProperty("_SrcBlendAlpha")) material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
                if (material.HasProperty("_DstBlendAlpha")) material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_ZWrite", 0f);
                material.SetOverrideTag("RenderType", "Transparent");
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            if (created) AssetDatabase.CreateAsset(material, path);
            else EditorUtility.SetDirty(material);
            return material;
        }

        static Material LoadOrCreate(string name, Color color)
        {
            string path = MaterialsFolder + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            material = new Material(shader);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.25f);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        // ================================================================== save + Netcode IDs

        /// <summary>
        /// In-scene NetworkObject IDs come from the saved file IDs (and this is a new scene), so: save, let every
        /// NetworkObject regenerate its ID (Netcode's OnValidate), save again. Returns the number of missing / duplicate IDs.
        /// </summary>
        static int SaveScene(Scene scene)
        {
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);

            MethodInfo validate = typeof(NetworkObject).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var seen = new Dictionary<uint, NetworkObject>();
            int problems = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (NetworkObject networkObject in root.GetComponentsInChildren<NetworkObject>(true))
                {
                    if (validate != null) validate.Invoke(networkObject, null);
                    uint id = networkObject.PrefabIdHash;
                    if (id == 0)
                    {
                        problems++;
                        Debug.LogError($"[BalconyJobBuilder] {networkObject.name} has no Netcode ID.", networkObject);
                    }
                    else if (seen.TryGetValue(id, out NetworkObject other))
                    {
                        problems++;
                        Debug.LogError($"[BalconyJobBuilder] {networkObject.name} and {other.name} share Netcode ID {id}.", networkObject);
                    }
                    else
                    {
                        seen.Add(id, networkObject);
                    }
                }
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            return problems;
        }
    }
}
