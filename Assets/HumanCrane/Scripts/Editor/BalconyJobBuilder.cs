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
    /// Human Crane → Balcony Job → Build Graybox Scene (new GDD, "First playable: the Balcony Job"), reworked after the
    /// client's 12-03 feedback: "your friends ARE the crane", not a machine they ride.
    ///
    /// Makes Assets/Scenes/BalconyJob.unity from the Prototype scene's systems (NetworkManager, UI, camera, light,
    /// GameSystem) and replaces its course with:
    /// - the human crane as the client described it: a short wooden post in the lawn, one wooden beam on top (pivot
    ///   3.6 m up, 4.4 m out front, 3 m back with a plank to stand on and two sandbags under the end), one rope from a
    ///   hand winch drum on the post, over a small pulley at the tip, down to a small hook block. No steel tower, ladder,
    ///   turntable deck or robot arm: the crew's bodies are the parts. The Counterweight climbs the pegs and stands on
    ///   the back of the beam, the Pivot hugs the post, the Winch cranks the drum, the Hook hangs on the rope;
    /// - a street front: a house with a raised front balcony (a deck 0.8 m up behind a 0.4 m railing, two big, forgiving
    ///   green delivery zones), a flatbed truck with the crate and the glass cabinet on it, a parked car (protected)
    ///   under the short way round and a garden fence (protected) the long way round;
    /// - the loads: the crate (moved over from the Prototype's course, scaled to 0.9 m) and a fragile glass cabinet,
    ///   each with an orange hook ring on top;
    /// - the job: lift 1 the crate to the balcony's left zone, lift 2 the glass cabinet to its right zone; 3 tip-overs
    ///   and the crew is fired; only fragile loads break; the clock starts when the crew climbs on.
    /// Why the balcony is low: the Hook player hangs between the rope and the load, which uses up about 1.5-2 m of the
    /// lift, so a beam about 3 m up can't get a load over a second-floor railing (that would need a beam about 8 m up).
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
        const float PivotHeight = 3.6f;             // the pin the beam rocks on (top of the post)
        const float TipArm = 4.4f;                  // beam end, out front (the rope leaves the pulley at 4.32)
        const float RopeTip = 4.32f;
        const float BackArm = 3f;                   // beam end, at the back (the Counterweight walks up to 2.8)
        const float PostWidth = 0.3f;
        const float BeamWidth = 0.22f, BeamDepth = 0.26f;
        const float WalkwayTop = BeamDepth * 0.5f + 0.04f; // the plank on the back half (CraneRig.walkwayHeight)
        static readonly Vector3 CrateSpot = new Vector3(-3f, 0f, -2.8f);    // on the truck bed, 4.1 m from the post
        static readonly Vector3 CabinetSpot = new Vector3(-1.5f, 0f, -3.8f); // the bed's tailgate end, 4.1 m out
        const float CrateSize = 0.9f;
        const float TruckBedTop = 0.8f;
        const float BalconyFloor = 0.8f;
        const float BalconyRail = 0.4f;             // railing height above the deck: every load is lifted over it
        const float BalconyHalfWidth = 3.6f;
        const float BalconyFront = 3f, BalconyBack = 5.4f; // the house wall is at BalconyBack
        const float StepsHalfWidth = 0.7f;

        static Material grass, asphalt, pavement, wall, roof, trim, glass, truckPaint, carPaint, tyre, rigSteel, wood, ring, concrete;
        static Material darkWood, cabinetGlass, brass, china, postWood, ropeTan, dirt, sacking;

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
                    "street front, the human crane (wooden post, beam and one rope) and the crate, then opens and saves it.\n\n" +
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

            // 2. The street front.
            BuildStreet(Group(job, "Street"));
            BuildHouse(Group(job, "House + Balcony"));
            BuildTruck(Group(job, "Truck"));
            Protect(BuildCar(Group(job, "Parked Car (protected)")), "the client's car", 150);
            Protect(BuildFence(Group(job, "Garden Fence (protected)")), "the garden fence", 75);

            // 3. The crane and its hook block (scene roots: they are NetworkObjects).
            RigHook hook = BuildHookBlock(scene);
            CraneRig rig = BuildRig(scene, hook);

            // 4. The loads on the truck bed, with their hook rings. Their delivery zones on the balcony: big and
            //    forgiving (client feedback: the first job's zone was too hard to land in).
            string crateNote = crate != null ? "crate from the Prototype course" : "new crate";
            if (crate == null) crate = BuildCrate(job);
            PlaceCrate(crate);
            Load cabinet = BuildGlassCabinet(job);
            float zoneZ = (BalconyFront + 0.1f + BalconyBack - 0.4f) * 0.5f;
            zone = PlaceZone(job, zone, "Delivery Zone: crate (balcony, left)", new Vector3(-1.6f, BalconyFloor + 1f, zoneZ),
                new Vector3(2.9f, 2f, 1.9f), 2f, 1.2f);
            DeliveryZone cabinetZone = PlaceZone(job, null, "Delivery Zone: glass cabinet (balcony, right)",
                new Vector3(1.6f, BalconyFloor + 1f, zoneZ), new Vector3(2.6f, 2f, 1.8f), 2.5f, 0.9f);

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
                "Lift the crate off the truck, over the railing, into the LEFT green zone on the balcony. Mind the car.");
            SetLift(lifts.GetArrayElementAtIndex(1), "the glass cabinet", cabinet, cabinetZone,
                "FRAGILE. Gently into the RIGHT green zone, beside the crate. Don't let it swing into anything.");
            SerializedProperty spawnList = so.FindProperty("spawnPoints");
            spawnList.arraySize = spawns.Length;
            for (int i = 0; i < spawns.Length; i++) spawnList.GetArrayElementAtIndex(i).objectReferenceValue = spawns[i];
            so.FindProperty("ropeBudget").intValue = 1;
            so.FindProperty("ropeLength").floatValue = 5f;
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
                camera.transform.position = new Vector3(8f, 6f, -9f);
                camera.transform.LookAt(new Vector3(-0.5f, 1.5f, 0f));
            }
            TuneCamera(FindFirst<ThirdPersonCamera>(scene));

            int problems = SaveScene(scene);
            string message =
                $"Built and saved {ScenePath}.\n\n" +
                "• Crane (the client's concept): a short wooden post, a beam 3.6 m up (4.4 m out front, 3 m back with a plank " +
                "for the COUNTERWEIGHT, up the climbing pegs), the post to hug (PIVOT), a hand winch drum on the post (WINCH), " +
                "one rope to a small hook block (HOOK)\n" +
                "• Street: a house with a raised front balcony (two big green zones), a flatbed truck, a parked car and a " +
                "garden fence (both protected)\n" +
                $"• Loads: {crateNote} (lift 1) and a fragile glass cabinet (lift 2), each with an orange hook ring\n" +
                "• Job: 10 min, 3 tip-overs and you're fired, the clock starts when the crew climbs on\n\n" +
                "Next:\n" +
                "1. Human Crane → Character → Build Worker Animator Controllers (adds the Hang state).\n" +
                "2. If you use the toon look: Human Crane → Art → Use Toon Shader again (new graybox materials).\n" +
                "3. Press Play and host. Walk to the post and press E at a part. Solo: take the COUNTERWEIGHT (climbing " +
                "pegs); you also turn and winch, and E hooks the hook block onto the load.";
            if (problems > 0) message += $"\n\n{problems} Netcode ID problem(s) remain: save the scene (Ctrl+S) and build again.";
            Debug.Log("[BalconyJobBuilder] " + message.Replace("\n", " "));
            EditorUtility.DisplayDialog("Human Crane", message, "OK");
        }

        /// <summary>
        /// The camera component comes over from the Prototype scene with its saved numbers, so the rig views' new,
        /// closer defaults (a 3.6 m beam instead of an 8.5 m tower) are written here.
        /// </summary>
        static void TuneCamera(ThirdPersonCamera thirdPerson)
        {
            if (thirdPerson == null) return;
            var so = new SerializedObject(thirdPerson);
            SetFloat(so, "rigViewDistance", 11f);
            SetFloat(so, "rigViewMinDistance", 6f);
            SetFloat(so, "rigViewMaxDistance", 22f);
            SetFloat(so, "hookViewDistance", 5.5f);
            SetFloat(so, "hookViewMaxDistance", 12f);
            SetFloat(so, "spotterDistance", 8f);
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void SetFloat(SerializedObject so, string name, float value)
        {
            SerializedProperty property = so.FindProperty(name);
            if (property != null) property.floatValue = value;
        }

        // ================================================================== street, house, vehicles

        static void BuildStreet(Transform parent)
        {
            BoxMinMax(parent, "Ground", new Vector3(-34f, -1f, -22f), new Vector3(34f, 0f, 26f), grass);
            BoxMinMax(parent, "Road", new Vector3(-34f, 0f, -20f), new Vector3(34f, 0.02f, -11f), asphalt);
            BoxMinMax(parent, "Pavement", new Vector3(-34f, 0f, -11f), new Vector3(34f, 0.04f, -8.5f), pavement);
            BoxMinMax(parent, "Driveway", new Vector3(-6.8f, 0f, -8.5f), new Vector3(-0.6f, 0.03f, -1.6f), pavement);
            BoxMinMax(parent, "Parking Spot", new Vector3(-5.9f, 0f, -1.6f), new Vector3(-3.1f, 0.03f, 2.7f), pavement);
            BoxMinMax(parent, "Step Slab", new Vector3(-0.9f, 0f, 1.85f), new Vector3(0.9f, 0.03f, 2.2f), pavement);
            // Road markings
            for (float x = -30f; x < 32f; x += 6f)
            {
                BoxMinMax(parent, "Road Line", new Vector3(x, 0.02f, -15.6f), new Vector3(x + 3f, 0.03f, -15.4f), trim, collider: false);
            }
            // Low hedge along the pavement (gap at the driveway), trees and a street lamp.
            BoxMinMax(parent, "Hedge West", new Vector3(-24f, 0f, -8.3f), new Vector3(-7.1f, 0.8f, -7.7f), grass);
            BoxMinMax(parent, "Hedge East", new Vector3(0.6f, 0f, -8.3f), new Vector3(24f, 0.8f, -7.7f), grass);
            Tree(parent, new Vector3(11f, 0f, -3f));
            Tree(parent, new Vector3(-15f, 0f, 3f));
            Tree(parent, new Vector3(12f, 0f, 4f));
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
            // Solid two-storey block, front facing the crane at z = BalconyBack.
            const float front = BalconyBack;
            BoxMinMax(parent, "House", new Vector3(-7f, 0f, front), new Vector3(7f, 6f, 13f), wall);
            BoxMinMax(parent, "Roof", new Vector3(-7.3f, 6f, front - 0.3f), new Vector3(7.3f, 6.3f, 13.3f), roof);
            BoxMinMax(parent, "Roof Parapet", new Vector3(-7.3f, 6.3f, front - 0.3f), new Vector3(7.3f, 6.6f, front - 0.05f), roof);
            BoxMinMax(parent, "Chimney", new Vector3(4.2f, 6.3f, 10f), new Vector3(5f, 7.6f, 10.8f), roof);
            BoxMinMax(parent, "Floor Band", new Vector3(-7.05f, 3f, front - 0.1f), new Vector3(7.05f, 3.15f, front), trim, collider: false);

            // Doors and windows (the front door opens onto the balcony).
            BoxMinMax(parent, "Front Door", new Vector3(-0.6f, BalconyFloor, front - 0.1f), new Vector3(0.6f, 2.9f, front), wood, collider: false);
            Window(parent, new Vector3(-3.2f, 1.3f, front - 0.1f), new Vector3(-1.4f, 2.5f, front));
            Window(parent, new Vector3(1.4f, 1.3f, front - 0.1f), new Vector3(3.2f, 2.5f, front));
            Window(parent, new Vector3(-6.3f, 1f, front - 0.1f), new Vector3(-4.7f, 2.4f, front));
            Window(parent, new Vector3(4.7f, 1f, front - 0.1f), new Vector3(6.3f, 2.4f, front));
            Window(parent, new Vector3(-5f, 3.7f, front - 0.1f), new Vector3(-3f, 5.1f, front));
            Window(parent, new Vector3(-1f, 3.7f, front - 0.1f), new Vector3(1f, 5.1f, front));
            Window(parent, new Vector3(3f, 3.7f, front - 0.1f), new Vector3(5f, 5.1f, front));

            // The raised front balcony: a deck 0.8 m up, 7.2 m wide (the crate and the cabinet side by side), 2.4 m
            // deep, behind a 0.4 m railing (every load is lifted over it), with steps up in the middle of the front.
            const float b = BalconyHalfWidth, rail = BalconyFloor + BalconyRail, z0 = BalconyFront, z1 = BalconyBack;
            BoxMinMax(parent, "Balcony Base", new Vector3(-b, 0f, z0), new Vector3(b, BalconyFloor - 0.08f, z1), concrete);
            BoxMinMax(parent, "Balcony Deck", new Vector3(-b, BalconyFloor - 0.08f, z0), new Vector3(b, BalconyFloor, z1), wood);
            BoxMinMax(parent, "Balcony Rail Front West", new Vector3(-b, BalconyFloor, z0), new Vector3(-StepsHalfWidth, rail, z0 + 0.08f), trim);
            BoxMinMax(parent, "Balcony Rail Front East", new Vector3(StepsHalfWidth, BalconyFloor, z0), new Vector3(b, rail, z0 + 0.08f), trim);
            BoxMinMax(parent, "Balcony Rail West", new Vector3(-b, BalconyFloor, z0), new Vector3(-b + 0.08f, rail, z1), trim);
            BoxMinMax(parent, "Balcony Rail East", new Vector3(b - 0.08f, BalconyFloor, z0), new Vector3(b, rail, z1), trim);
            const float stepDepth = 0.27f, stepRise = BalconyFloor / 3f;
            for (int i = 0; i < 3; i++)
            {
                BoxMinMax(parent, "Balcony Step", new Vector3(-StepsHalfWidth, stepRise * i, z0 - stepDepth * (3 - i)),
                    new Vector3(StepsHalfWidth, stepRise * (i + 1), z0), concrete);
            }
        }

        static void Window(Transform parent, Vector3 min, Vector3 max)
        {
            BoxMinMax(parent, "Window Frame", min - new Vector3(0.08f, 0.08f, 0f), max + new Vector3(0.08f, 0.08f, 0f), trim, collider: false);
            BoxMinMax(parent, "Window", min - new Vector3(0f, 0f, 0.02f), max, glass, collider: false);
        }

        static void BuildTruck(Transform parent)
        {
            // A flatbed along X on the driveway, with a low bed (0.8 m): the crate and the cabinet stand on it about
            // 4.1 m from the post, under the beam tip's circle.
            BoxMinMax(parent, "Chassis", new Vector3(-6.4f, 0.35f, -4.2f), new Vector3(-0.9f, 0.6f, -2.3f), rigSteel);
            BoxMinMax(parent, "Bed", new Vector3(-4.6f, 0.6f, -4.4f), new Vector3(-0.8f, TruckBedTop, -2.1f), wood);
            BoxMinMax(parent, "Headboard", new Vector3(-4.6f, TruckBedTop, -4.4f), new Vector3(-4.5f, TruckBedTop + 0.6f, -2.1f), rigSteel);
            BoxMinMax(parent, "Cab", new Vector3(-6.4f, 0.35f, -4.35f), new Vector3(-4.65f, 2.3f, -2.15f), truckPaint);
            BoxMinMax(parent, "Windscreen", new Vector3(-6.44f, 1.4f, -4.15f), new Vector3(-6.4f, 2.1f, -2.35f), glass, collider: false);
            foreach (float x in new[] { -5.6f, -3.8f, -1.6f })
            {
                foreach (float z in new[] { -4.42f, -2.08f })
                {
                    Primitive(PrimitiveType.Cylinder, parent, "Wheel", new Vector3(x, 0.35f, z), Quaternion.Euler(90f, 0f, 0f),
                        new Vector3(0.7f, 0.12f, 0.7f), tyre, collider: false);
                }
            }
        }

        static Transform BuildCar(Transform parent)
        {
            // Parked beside the truck, right under the short way round from the truck to the balcony. Protected (GDD):
            // lift high enough to clear its roof, or go the long way round.
            BoxMinMax(parent, "Car Body", new Vector3(-5.4f, 0.3f, -1.4f), new Vector3(-3.6f, 0.9f, 2.2f), carPaint);
            BoxMinMax(parent, "Car Cabin", new Vector3(-5.25f, 0.9f, -0.6f), new Vector3(-3.75f, 1.4f, 1.4f), glass);
            foreach (float z in new[] { -0.8f, 1.6f })
            {
                foreach (float x in new[] { -5.43f, -3.57f })
                {
                    Primitive(PrimitiveType.Cylinder, parent, "Wheel", new Vector3(x, 0.3f, z), Quaternion.Euler(0f, 0f, 90f),
                        new Vector3(0.6f, 0.1f, 0.6f), tyre, collider: false);
                }
            }
            return parent;
        }

        static Transform BuildFence(Transform parent)
        {
            // A white picket fence across the long way round (east of the crane), 0.9 m high, with a flower bed behind.
            const float x = 4.3f, z0 = -2.6f, z1 = 2.6f, height = 0.9f;
            GameObject solid = BoxMinMax(parent, "Fence (collider)", new Vector3(x - 0.06f, 0f, z0), new Vector3(x + 0.06f, height, z1), trim);
            solid.GetComponent<MeshRenderer>().enabled = false; // one collider for the whole fence; the pickets show it
            BoxMinMax(parent, "Rail Low", new Vector3(x + 0.01f, 0.28f, z0), new Vector3(x + 0.06f, 0.35f, z1), trim, collider: false);
            BoxMinMax(parent, "Rail High", new Vector3(x + 0.01f, 0.64f, z0), new Vector3(x + 0.06f, 0.71f, z1), trim, collider: false);
            for (float z = z0 + 0.05f; z < z1; z += 0.2f)
            {
                BoxMinMax(parent, "Picket", new Vector3(x - 0.03f, 0f, z), new Vector3(x, height - 0.02f, z + 0.08f), trim, collider: false);
            }
            for (float z = z0; z <= z1 + 0.01f; z += 1.3f)
            {
                BoxMinMax(parent, "Post", new Vector3(x - 0.06f, 0f, z - 0.05f), new Vector3(x + 0.06f, height + 0.05f, z + 0.05f), trim, collider: false);
            }
            BoxMinMax(parent, "Flower Bed", new Vector3(x + 0.3f, 0f, z0 + 0.3f), new Vector3(x + 1.6f, 0.18f, z1 - 0.3f), roof, collider: false);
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
                new Vector3(2.2f, 0.05f, -2.4f), new Vector3(3.4f, 0.05f, -2.4f),
                new Vector3(2.2f, 0.05f, -3.6f), new Vector3(3.4f, 0.05f, -3.6f),
            };
            var result = new Transform[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var go = new GameObject("Spawn P" + (i + 1));
                go.transform.SetParent(parent, false);
                var toPost = new Vector3(-positions[i].x, 0f, -positions[i].z);
                go.transform.SetPositionAndRotation(positions[i], Quaternion.LookRotation(toPost)); // facing the crane
                result[i] = go.transform;
            }
            return result;
        }

        // ================================================================== the crane

        /// <summary>
        /// The human crane: everything a person can make in a back garden. The post turns (Pivot) and carries the
        /// pegs, the winch drum and the pin the beam rocks on; the beam tilts with the balance. Static: a dirt patch and
        /// the stones wedging the post in its hole.
        /// </summary>
        static CraneRig BuildRig(Scene scene, RigHook hook)
        {
            var rigObject = new GameObject("CraneRig");
            SceneManager.MoveGameObjectToScene(rigObject, scene);
            Transform rigRoot = rigObject.transform;
            rigObject.AddComponent<NetworkObject>();

            var colliders = new List<Collider>();

            // Static: a patch of dug-up lawn and the stones around the post's hole (riders stand among them).
            Primitive(PrimitiveType.Cylinder, rigRoot, "Dirt Patch", new Vector3(0f, 0.012f, 0f), Quaternion.identity,
                new Vector3(3.4f, 0.012f, 3.4f), dirt, collider: false);
            for (int i = 0; i < 6; i++)
            {
                float angle = i * 60f + 15f;
                Vector3 at = Quaternion.Euler(0f, angle, 0f) * new Vector3(0f, 0.06f, 0.33f);
                GameObject stone = Primitive(PrimitiveType.Cube, rigRoot, "Base Stone", at, Quaternion.Euler(8f * (i % 2), angle + 20f, 0f),
                    new Vector3(0.2f, 0.12f, 0.15f), concrete, collider: true);
                colliders.Add(stone.GetComponent<Collider>());
            }

            // The post (turns with the Pivot): pegs, hug grips, the winch drum, the saddle the beam rocks in.
            Transform turntable = Group(rigRoot, "Post (turns)");
            RotationOnly(turntable.gameObject.AddComponent<NetworkTransform>(), x: false, y: true);

            float postTop = PivotHeight - 0.2f; // a little under the beam, so it can rock
            const float half = PostWidth * 0.5f;
            colliders.Add(LocalBox(turntable, "Post", new Vector3(0f, postTop * 0.5f, 0f), new Vector3(PostWidth, postTop, PostWidth), postWood, true));

            // Climbing pegs up the back face (the Counterweight climbs them onto the beam).
            int peg = 0;
            for (float y = 0.45f; y < postTop - 0.1f; y += 0.36f, peg++)
            {
                LocalPrimitive(PrimitiveType.Cylinder, turntable, "Climbing Peg", new Vector3(peg % 2 == 0 ? -0.07f : 0.07f, y, -half - 0.1f),
                    Quaternion.Euler(90f, 0f, 0f), new Vector3(0.05f, 0.1f, 0.05f), darkWood, false);
            }

            // Rope wraps on the left face where the Pivot hugs the post.
            foreach (float y in new[] { 1.0f, 1.35f })
            {
                LocalBox(turntable, "Hug Grip", new Vector3(-half - 0.01f, y, 0f), new Vector3(0.03f, 0.06f, PostWidth + 0.02f), ropeTan, false);
            }

            // The hand winch on the right face: a drum on an axle, a crank on the outside.
            const float drumY = 1f, drumX = half + 0.15f;
            LocalPrimitive(PrimitiveType.Cylinder, turntable, "Winch Axle", new Vector3(drumX, drumY, 0f), Quaternion.Euler(0f, 0f, 90f),
                new Vector3(0.05f, 0.21f, 0.05f), rigSteel, false);
            Transform drum = LocalPrimitive(PrimitiveType.Cylinder, turntable, "Winch Drum", new Vector3(drumX, drumY, 0f),
                Quaternion.Euler(0f, 0f, 90f), new Vector3(0.26f, 0.11f, 0.26f), wood, true).transform;
            colliders.Add(drum.GetComponent<Collider>());
            foreach (float dx in new[] { -0.11f, 0.11f })
            {
                LocalPrimitive(PrimitiveType.Cylinder, turntable, "Drum Flange", new Vector3(drumX + dx, drumY, 0f), Quaternion.Euler(0f, 0f, 90f),
                    new Vector3(0.38f, 0.012f, 0.38f), darkWood, false);
            }
            LocalBox(turntable, "Drum Bracket", new Vector3(half + 0.02f, drumY, 0f), new Vector3(0.04f, 0.42f, 0.2f), darkWood, false);
            LocalBox(turntable, "Crank Arm", new Vector3(drumX + 0.19f, drumY - 0.09f, 0f), new Vector3(0.03f, 0.2f, 0.04f), rigSteel, false);
            LocalBox(turntable, "Crank Handle", new Vector3(drumX + 0.25f, drumY - 0.18f, 0f), new Vector3(0.1f, 0.03f, 0.03f), darkWood, false);

            // Saddle at the top: two cheek boards either side of the beam and the pin it rocks on.
            foreach (float side in new[] { -1f, 1f })
            {
                colliders.Add(LocalBox(turntable, "Saddle Cheek", new Vector3(side * (half + 0.015f), PivotHeight - 0.05f, 0f),
                    new Vector3(0.03f, 0.62f, 0.3f), postWood, true));
            }
            LocalPrimitive(PrimitiveType.Cylinder, turntable, "Beam Pin", new Vector3(0f, PivotHeight, 0f), Quaternion.Euler(0f, 0f, 90f),
                new Vector3(0.07f, 0.2f, 0.07f), rigSteel, false);

            Transform cwStation = Marker(turntable, "Station Counterweight (pegs)", new Vector3(0f, 0f, -0.7f));
            Transform pivotStation = Marker(turntable, "Station Pivot (hug the post)", new Vector3(-0.6f, 0f, 0f));
            Transform winchStation = Marker(turntable, "Station Winch", new Vector3(0.85f, 0f, 0f));

            // The beam on the pin (tilts with the balance).
            Transform beamPivot = Group(turntable, "Beam Pivot");
            beamPivot.localPosition = new Vector3(0f, PivotHeight, 0f);
            RotationOnly(beamPivot.gameObject.AddComponent<NetworkTransform>(), x: true, y: false);

            colliders.Add(LocalBox(beamPivot, "Beam", new Vector3(0f, 0f, (TipArm - BackArm) * 0.5f),
                new Vector3(BeamWidth, BeamDepth, TipArm + BackArm), postWood, true));
            // A plank nailed on top of the back half to stand on, a stop board at the end.
            const float plankStart = 0.3f;
            colliders.Add(LocalBox(beamPivot, "Plank", new Vector3(0f, WalkwayTop - 0.02f, -(plankStart + BackArm) * 0.5f),
                new Vector3(0.4f, 0.04f, BackArm - plankStart), wood, true));
            LocalBox(beamPivot, "Stop Board", new Vector3(0f, WalkwayTop + 0.1f, -BackArm + 0.03f), new Vector3(0.4f, 0.2f, 0.04f), darkWood, false);
            // Sandbags tied under the back end (CraneRig.sandbagMoment): the beam rests back-heavy when nobody's on it.
            foreach (float z in new[] { -2.45f, -2.8f })
            {
                LocalBox(beamPivot, "Sandbag Rope", new Vector3(0f, -BeamDepth * 0.5f - 0.15f, z), new Vector3(0.02f, 0.3f, 0.02f), ropeTan, false);
                LocalBox(beamPivot, "Sandbag", new Vector3(0f, -BeamDepth * 0.5f - 0.45f, z), new Vector3(0.3f, 0.32f, 0.24f), sacking, false);
            }
            // A small pulley under the tip: the rope leaves from its bottom.
            foreach (float side in new[] { -1f, 1f })
            {
                LocalBox(beamPivot, "Pulley Cheek", new Vector3(side * 0.05f, -BeamDepth * 0.5f - 0.07f, RopeTip), new Vector3(0.015f, 0.18f, 0.16f), rigSteel, false);
            }
            LocalPrimitive(PrimitiveType.Cylinder, beamPivot, "Tip Pulley", new Vector3(0f, -BeamDepth * 0.5f - 0.09f, RopeTip),
                Quaternion.Euler(0f, 0f, 90f), new Vector3(0.13f, 0.03f, 0.13f), darkWood, false);
            Transform tip = Marker(beamPivot, "Tip (rope)", new Vector3(0f, -BeamDepth * 0.5f - 0.16f, RopeTip));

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
            so.FindProperty("walkwayHeight").floatValue = WalkwayTop;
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
            go.transform.position = new Vector3(0f, 0.25f, -RopeTip); // under the tip at the start yaw (180), on the lawn
            go.AddComponent<NetworkObject>();
            var body = go.AddComponent<Rigidbody>();
            body.mass = 12f;
            body.linearDamping = 0.05f;
            body.angularDamping = 0.6f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(0.22f, 0.32f, 0.16f);

            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();
            RigHook hook = go.AddComponent<RigHook>();
            var hookSo = new SerializedObject(hook);
            hookSo.FindProperty("ropeOffset").vector3Value = new Vector3(0f, 0.16f, 0f);
            hookSo.FindProperty("slingOffset").vector3Value = new Vector3(0f, -0.16f, 0f);
            hookSo.ApplyModifiedPropertiesWithoutUndo();

            // Look: the low-poly hook block if the pack is in the project, else a small block with a hook.
            GameObject model = FindModel("SM_HookBlock");
            if (model != null)
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
                instance.transform.SetParent(go.transform, false);
                foreach (Collider c in instance.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                Bounds bounds = RendererBounds(instance);
                float size = Mathf.Max(0.01f, bounds.size.y);
                instance.transform.localScale = Vector3.one * (0.38f / size);
                bounds = RendererBounds(instance);
                instance.transform.position += go.transform.position - bounds.center;
            }
            else
            {
                LocalBox(go.transform, "Block", new Vector3(0f, 0.04f, 0f), new Vector3(0.2f, 0.22f, 0.14f), darkWood, false);
                LocalBox(go.transform, "Hook", new Vector3(0f, -0.11f, 0f), new Vector3(0.04f, 0.12f, 0.04f), rigSteel, false);
                LocalBox(go.transform, "Hook Lip", new Vector3(0.035f, -0.16f, 0f), new Vector3(0.08f, 0.035f, 0.04f), rigSteel, false);
            }
            return hook;
        }

        // ================================================================== the loads and the zones

        static Load BuildCrate(Transform parent)
        {
            GameObject go = Primitive(PrimitiveType.Cube, parent, "Crate", CrateSpot + Vector3.up * (TruckBedTop + CrateSize * 0.5f),
                Quaternion.identity, Vector3.one * CrateSize, wood, collider: true);
            go.AddComponent<NetworkObject>();
            var body = go.AddComponent<Rigidbody>();
            body.mass = 60f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();
            return go.AddComponent<Load>();
        }

        /// <summary>
        /// The crate: 0.9 m and 60 kg, so a person can carry it hanging below their hands; not fragile (it dents and
        /// costs points, but only the glass cabinet can break the job).
        /// </summary>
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

            // Scaled evenly to 0.9 m (even scale keeps the toon outlines right).
            crate.transform.rotation = Quaternion.identity;
            Bounds bounds = ColliderBounds(crate.gameObject);
            float size = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            if (size > 0.01f) crate.transform.localScale *= CrateSize / size;

            // Bottom on the truck bed, square to the truck. (A hanging load keeps its turn, so it arrives square to the
            // balcony railing too.)
            bounds = ColliderBounds(crate.gameObject);
            Vector3 target = new Vector3(CrateSpot.x, TruckBedTop + 0.02f, CrateSpot.z);
            crate.transform.position += target - new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            bounds = ColliderBounds(crate.gameObject);

            Rigidbody body = crate.GetComponent<Rigidbody>();
            if (body != null) body.mass = 60f;
            var so = new SerializedObject(crate);
            so.FindProperty("displayName").stringValue = "Crate";
            so.FindProperty("fragile").boolValue = false;
            so.FindProperty("maxDamage").floatValue = 100f;
            so.FindProperty("safeImpactSpeed").floatValue = 2.5f;
            so.FindProperty("damagePerImpactSpeed").floatValue = 8f;
            so.ApplyModifiedPropertiesWithoutUndo();

            // Orange hook ring on top (GDD: the orange ring on each load is its attachment point). Built unparented,
            // then attached keeping its size (the crate may be a scaled cube).
            var ringObject = new GameObject("Hook Ring");
            ringObject.transform.SetPositionAndRotation(new Vector3(bounds.center.x, bounds.max.y + 0.03f, bounds.center.z), crate.transform.rotation);
            ringObject.AddComponent<RigAttachPoint>();
            Primitive(PrimitiveType.Cylinder, ringObject.transform, "Ring", ringObject.transform.position, ringObject.transform.rotation,
                new Vector3(0.3f, 0.02f, 0.3f), ring, collider: false);
            Primitive(PrimitiveType.Cube, ringObject.transform, "Loop", ringObject.transform.position + Vector3.up * 0.07f,
                ringObject.transform.rotation, new Vector3(0.22f, 0.12f, 0.05f), ring, collider: false);
            ringObject.transform.SetParent(crate.transform, true);
        }

        /// <summary>
        /// The fragile load (new GDD: "Fragile (glass cabinet): light, breaks on hard contact; slow, careful lifts").
        /// A dark wood display cabinet with glass doors, sides and shelves and the client's china inside, built from
        /// plain boxes, 1.3 m tall (it has to clear the balcony railing hanging below a person). Its "Glass" parts crack
        /// where it is hit and shatter at 100% (LoadDamageVisuals, Assembled).
        /// </summary>
        static Load BuildGlassCabinet(Transform parent)
        {
            const float width = 0.9f, height = 1.3f, depth = 0.45f;
            const float bottom = 0.1f, inner = height - 0.18f, mid = bottom + inner * 0.5f;
            var go = new GameObject("Glass Cabinet");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(new Vector3(CabinetSpot.x, TruckBedTop + 0.02f, CabinetSpot.z), Quaternion.identity);
            Transform root = go.transform;

            go.AddComponent<NetworkObject>();
            var collider = go.AddComponent<BoxCollider>();
            collider.size = new Vector3(width, height, depth);
            collider.center = new Vector3(0f, height * 0.5f, 0f);
            var body = go.AddComponent<Rigidbody>();
            body.mass = 40f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            var networkTransform = go.AddComponent<NetworkTransform>();
            networkTransform.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
            go.AddComponent<NetworkRigidbody>();

            // Frame: plinth, top, back, corner posts and the door stile (dark wood).
            LocalBox(root, "Plinth", new Vector3(0f, bottom * 0.5f, 0f), new Vector3(width, bottom, depth), darkWood, false);
            LocalBox(root, "Top", new Vector3(0f, height - 0.04f, 0f), new Vector3(width, 0.08f, depth), darkWood, false);
            LocalBox(root, "Back Panel", new Vector3(0f, mid, -depth * 0.5f + 0.015f), new Vector3(width - 0.08f, inner, 0.03f), darkWood, false);
            for (int i = 0; i < 4; i++)
            {
                float sx = i % 2 == 0 ? -1f : 1f;
                float sz = i < 2 ? -1f : 1f;
                LocalBox(root, "Corner Post", new Vector3(sx * (width * 0.5f - 0.03f), mid, sz * (depth * 0.5f - 0.03f)),
                    new Vector3(0.06f, inner, 0.06f), darkWood, false);
            }
            LocalBox(root, "Door Stile", new Vector3(0f, mid, depth * 0.5f - 0.012f), new Vector3(0.035f, inner, 0.024f), darkWood, false);

            // Glass (every part named "Glass ..." cracks and shatters): two doors, two sides, two shelves.
            float door = width * 0.5f - 0.08f;
            LocalBox(root, "Glass Door Left", new Vector3(-(width * 0.25f - 0.015f), mid, depth * 0.5f - 0.012f), new Vector3(door, inner - 0.04f, 0.01f), cabinetGlass, false);
            LocalBox(root, "Glass Door Right", new Vector3(width * 0.25f - 0.015f, mid, depth * 0.5f - 0.012f), new Vector3(door, inner - 0.04f, 0.01f), cabinetGlass, false);
            LocalBox(root, "Glass Side Left", new Vector3(-width * 0.5f + 0.012f, mid, 0f), new Vector3(0.01f, inner - 0.04f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Glass Side Right", new Vector3(width * 0.5f - 0.012f, mid, 0f), new Vector3(0.01f, inner - 0.04f, depth - 0.1f), cabinetGlass, false);
            const float shelfLow = bottom + inner * 0.36f, shelfHigh = bottom + inner * 0.72f;
            LocalBox(root, "Glass Shelf Low", new Vector3(0f, shelfLow, 0f), new Vector3(width - 0.1f, 0.015f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Glass Shelf High", new Vector3(0f, shelfHigh, 0f), new Vector3(width - 0.1f, 0.015f, depth - 0.1f), cabinetGlass, false);
            LocalBox(root, "Handle", new Vector3(0.05f, mid, depth * 0.5f + 0.008f), new Vector3(0.02f, 0.12f, 0.02f), brass, false);

            // The client's best china.
            LocalPrimitive(PrimitiveType.Cylinder, root, "Vase", new Vector3(-0.2f, bottom + 0.11f, 0f), Quaternion.identity,
                new Vector3(0.11f, 0.11f, 0.11f), china, false);
            LocalPrimitive(PrimitiveType.Cylinder, root, "Teapot", new Vector3(0.2f, shelfLow + 0.08f, 0.03f), Quaternion.identity,
                new Vector3(0.15f, 0.07f, 0.15f), china, false);
            LocalPrimitive(PrimitiveType.Cube, root, "Plate", new Vector3(0.18f, shelfHigh + 0.12f, -0.14f), Quaternion.Euler(-12f, 0f, 0f),
                new Vector3(0.22f, 0.22f, 0.015f), china, false);
            LocalPrimitive(PrimitiveType.Cube, root, "Plate", new Vector3(-0.2f, shelfLow + 0.12f, -0.14f), Quaternion.Euler(-12f, 0f, 0f),
                new Vector3(0.22f, 0.22f, 0.015f), china, false);

            // Orange hook ring on top (built unparented, then attached keeping its size).
            var ringObject = new GameObject("Hook Ring");
            ringObject.transform.SetPositionAndRotation(root.TransformPoint(new Vector3(0f, height + 0.03f, 0f)), root.rotation);
            ringObject.AddComponent<RigAttachPoint>();
            Primitive(PrimitiveType.Cylinder, ringObject.transform, "Ring", ringObject.transform.position, ringObject.transform.rotation,
                new Vector3(0.28f, 0.02f, 0.28f), ring, collider: false);
            Primitive(PrimitiveType.Cube, ringObject.transform, "Loop", ringObject.transform.position + Vector3.up * 0.07f,
                ringObject.transform.rotation, new Vector3(0.2f, 0.12f, 0.05f), ring, collider: false);
            ringObject.transform.SetParent(root, true);

            Load load = go.AddComponent<Load>();
            var so = new SerializedObject(load);
            so.FindProperty("displayName").stringValue = "Glass Cabinet";
            so.FindProperty("archetype").enumValueIndex = (int)Load.Archetype.Fragile;
            so.FindProperty("useCustomCenterOfMass").boolValue = true;
            so.FindProperty("customCenterOfMass").vector3Value = new Vector3(0f, 0.45f, 0f); // heavy base: hangs upright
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

        /// <summary>
        /// A green delivery zone on the balcony. Forgiving: a load that swings a little while it is inside only slows
        /// the delivery count down instead of starting it over (client feedback: the crate hovered and never landed).
        /// </summary>
        static DeliveryZone PlaceZone(Transform parent, DeliveryZone zone, string zoneName, Vector3 center, Vector3 size,
            float holdTime, float settleSpeed)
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
            t.SetPositionAndRotation(center, Quaternion.identity);
            t.localScale = size;
            var box = zone.GetComponent<BoxCollider>();
            if (box != null)
            {
                box.isTrigger = true;
                box.center = Vector3.zero;
                box.size = Vector3.one;
            }
            var so = new SerializedObject(zone);
            so.FindProperty("requiredHoldTime").floatValue = holdTime;
            so.FindProperty("maxSettleSpeed").floatValue = settleSpeed;
            so.FindProperty("forgiving").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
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
            rigSteel = LoadOrCreate("M_GB_RigSteel", new Color(0.32f, 0.33f, 0.36f));
            wood = LoadOrCreate("M_GB_Wood", new Color(0.65f, 0.45f, 0.25f));
            ring = LoadOrCreate("M_GB_HookRing", new Color(1f, 0.48f, 0.08f));
            concrete = LoadOrCreate("M_GB_Concrete", new Color(0.72f, 0.72f, 0.7f));
            darkWood = LoadOrCreate("M_GB_DarkWood", new Color(0.36f, 0.22f, 0.13f));
            brass = LoadOrCreate("M_GB_Brass", new Color(0.85f, 0.68f, 0.3f));
            china = LoadOrCreate("M_GB_China", new Color(0.95f, 0.95f, 0.98f));
            cabinetGlass = LoadOrCreateGlass("M_GB_CabinetGlass", new Color(0.72f, 0.86f, 0.95f, 0.28f));
            postWood = LoadOrCreate("M_GB_PostWood", new Color(0.55f, 0.38f, 0.22f));
            ropeTan = LoadOrCreate("M_GB_Rope", new Color(0.78f, 0.68f, 0.48f));
            dirt = LoadOrCreate("M_GB_Dirt", new Color(0.45f, 0.34f, 0.24f));
            sacking = LoadOrCreate("M_GB_Sandbag", new Color(0.7f, 0.62f, 0.45f));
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
