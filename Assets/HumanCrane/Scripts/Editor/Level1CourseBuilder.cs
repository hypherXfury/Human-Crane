using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HumanCrane.EditorTools
{
    /// <summary>
    /// Builds the extended Challenge 1 course (stages 3-6) next to the hand-built stages 1-2, in the open scene.
    ///   Human Crane > Level 1 > Build Extended Course   (re-running it rebuilds the course from scratch)
    ///   Human Crane > Level 1 > Remove Extended Course  (restores the original short challenge)
    ///
    /// Stages (one crate, one route; fences stop the crate from skipping a stage):
    ///   1. Lift onto the Platform (existing)              2. Lift onto the upper tier (existing)
    ///   3. Lower Away: winch it off the tier's north edge into the North Yard
    ///   4. The Corridor: drag it through an L-shaped corridor (corner pulley + spike strips)
    ///   5. Over the Trench: lift it above the trench with the gantry winch, swing it across with a tag rope, lower it
    ///   6. The Tower: lift it with the jib winch and swing it onto the tower. Green zone on top = finish
    /// Every lift has a winch, so a single player can finish (slower); two players are faster.
    ///
    /// All coordinates are world space (the challenge root sits at the origin). Building saves the scene, then
    /// assigns Netcode IDs to the new NetworkObjects (they are derived from saved file IDs) and saves again.
    /// </summary>
    public static class Level1CourseBuilder
    {
        const string CourseRootName = "Course_Stages3to6";
        const string MaterialsFolder = "Assets/HumanCrane/Materials/";

        // Original values of the short challenge (restored by Remove).
        const string OriginalName = "Lift the Crate";
        const string OriginalObjective = "Rig ropes to the crate and lift it onto the platform.";
        static readonly Vector3 OriginalZonePosition = new Vector3(0f, 4.21f, 13.02f);
        static readonly Vector3 OriginalZoneScale = new Vector3(1.7f, 0.9714286f, 1.5542858f);

        static Material concrete, steel, socket, wood, hazard, guide;

        // ================================================================== menu

        [MenuItem("Human Crane/Level 1/Build Extended Course", priority = 1)]
        public static void BuildMenu()
        {
            if (!CanEdit()) return;
            Challenge challenge = FindChallenge();
            if (challenge == null) return;
            if (!EditorUtility.DisplayDialog("Build extended Level 1",
                    "This adds stages 3-6 to \"" + challenge.name + "\", moves its delivery zone to the new tower, " +
                    "updates the challenge rules (4 ropes, 16 m rope, 30 min limit) and SAVES the scene.\n\n" +
                    "Running it again rebuilds the course from scratch.", "Build and save", "Cancel"))
            {
                return;
            }

            Build(challenge);
        }

        [MenuItem("Human Crane/Level 1/Remove Extended Course", priority = 2)]
        public static void RemoveMenu()
        {
            if (!CanEdit()) return;
            Challenge challenge = FindChallenge();
            if (challenge == null) return;
            if (!EditorUtility.DisplayDialog("Remove extended Level 1",
                    "Deletes stages 3-6, puts the delivery zone back on the upper tier, restores the original rules and SAVES the scene.",
                    "Remove and save", "Cancel"))
            {
                return;
            }

            Transform course = challenge.transform.Find(CourseRootName);
            if (course != null) Undo.DestroyObjectImmediate(course.gameObject);

            if (challenge.DeliveryZone != null)
            {
                Transform zone = challenge.DeliveryZone.transform;
                Undo.RecordObject(zone, "Restore delivery zone");
                zone.position = OriginalZonePosition;
                zone.rotation = Quaternion.identity;
                zone.localScale = OriginalZoneScale;
            }
            SetRules(challenge, OriginalName, OriginalObjective, 3, 12f, 150f, 420f);
            SaveScene(challenge.gameObject.scene);
            Debug.Log("[Level1CourseBuilder] Extended course removed; Challenge 1 is back to its original two stages.");
        }

        static bool CanEdit()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;
            EditorUtility.DisplayDialog("Human Crane", "Exit Play Mode first.", "OK");
            return false;
        }

        static Challenge FindChallenge()
        {
            Challenge fallback = null;
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    foreach (Challenge challenge in root.GetComponentsInChildren<Challenge>(true))
                    {
                        if (challenge.name == "Challenge_01_LiftTheCrate") return challenge;
                        if (fallback == null) fallback = challenge;
                    }
                }
            }
            if (fallback == null)
            {
                EditorUtility.DisplayDialog("Human Crane", "No Challenge found. Open the Prototype scene first.", "OK");
            }
            return fallback;
        }

        // ================================================================== build

        static void Build(Challenge challenge)
        {
            if (challenge.DeliveryZone == null || challenge.Load == null)
            {
                EditorUtility.DisplayDialog("Human Crane", "The challenge needs its Load and Delivery Zone assigned first.", "OK");
                return;
            }
            LoadMaterials();

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Build extended Level 1");

            Transform old = challenge.transform.Find(CourseRootName);
            if (old != null) Undo.DestroyObjectImmediate(old.gameObject);

            var rootObject = new GameObject(CourseRootName);
            rootObject.transform.SetParent(challenge.transform, false);
            Transform root = rootObject.transform;

            BuildGroundsAndFences(Group(root, "Grounds_And_Fences"));
            BuildStage3LowerAway(Group(root, "Stage3_LowerAway"));
            BuildStage4Corridor(Group(root, "Stage4_Corridor"));
            BuildStage5Trench(Group(root, "Stage5_Trench"));
            BuildStage6Tower(Group(root, "Stage6_Tower"));
            BuildCheckpoints(Group(root, "Checkpoints"));
            BuildGuides(Group(root, "Guide_Arrows"));
            Undo.RegisterCreatedObjectUndo(rootObject, "Build extended Level 1");

            // Finish line: the existing delivery zone moves onto the tower.
            Transform zone = challenge.DeliveryZone.transform;
            Undo.RecordObject(zone, "Move delivery zone");
            zone.position = new Vector3(-29.6f, 5.5f, -8.6f);
            zone.rotation = Quaternion.identity;
            zone.localScale = new Vector3(3f, 2f, 3f);
            var zoneBox = zone.GetComponent<BoxCollider>();
            if (zoneBox != null)
            {
                Undo.RecordObject(zoneBox, "Delivery zone box");
                zoneBox.center = Vector3.zero;
                zoneBox.size = Vector3.one;
            }

            SetRules(challenge, "Lift the Crate: Full Course",
                "Get the crate to the green zone on the far tower: platforms > north yard > corridor > trench > tower.",
                ropeBudget: 4, ropeLength: 16f, parTime: 900f, timeLimit: 1800f);

            Undo.CollapseUndoOperations(undoGroup);

            int duplicates = SaveScene(challenge.gameObject.scene);
            if (duplicates == 0)
            {
                Debug.Log("[Level1CourseBuilder] Extended Level 1 built and saved (stages 3-6, 7 checkpoints, Netcode IDs assigned).");
            }
            else
            {
                Debug.LogError($"[Level1CourseBuilder] Built, but {duplicates} NetworkObject ID problem(s) remain (see errors above). " +
                               "Save the scene again (Ctrl+S) and re-run the build.");
            }
        }

        static void SetRules(Challenge challenge, string challengeName, string objective, int ropeBudget, float ropeLength,
            float parTime, float timeLimit)
        {
            var so = new SerializedObject(challenge);
            so.FindProperty("challengeName").stringValue = challengeName;
            so.FindProperty("objective").stringValue = objective;
            so.FindProperty("ropeBudget").intValue = ropeBudget;
            so.FindProperty("ropeLength").floatValue = ropeLength;
            so.FindProperty("parTime").floatValue = parTime;
            so.FindProperty("timeLimit").floatValue = timeLimit;
            so.ApplyModifiedProperties(); // recorded for undo
        }

        // ------------------------------------------------------------------ world: new ground, fences, perimeter

        static void BuildGroundsAndFences(Transform parent)
        {
            // North Yard (north of the existing 30x30 ground) and the West Yard (corridor leg 2, trench, far side, tower).
            // West Yard slabs are 3 m thick so the trench has solid walls.
            BoxMinMax(parent, "Ground_NorthYard", new Vector3(-15f, -1f, 15f), new Vector3(15f, 0f, 23.8f), concrete);
            BoxMinMax(parent, "Ground_West_NearSide", new Vector3(-38f, -3f, 2f), new Vector3(-15f, 0f, 23.8f), concrete);
            BoxMinMax(parent, "Ground_West_FarSide", new Vector3(-38f, -3f, -16f), new Vector3(-15f, 0f, -1.5f), concrete);

            // Fence between the start yard and the North Yard: the crate may only reach the yard by being lowered
            // from the tier (stage 3). 0.9 m gate for players at x = 9.
            BoxMinMax(parent, "Fence_StartYard_North_A", new Vector3(-15f, 0f, 15f), new Vector3(9f, 1.1f, 15.3f), steel);
            BoxMinMax(parent, "Fence_StartYard_North_B", new Vector3(9.9f, 0f, 15f), new Vector3(15f, 1.1f, 15.3f), steel);

            // Fence between the start yard and the West Yard (also closes the trench's east end).
            // 0.9 m player gate onto the far side at z = -10.5 (the crate can't fit through).
            BoxMinMax(parent, "Fence_StartYard_West_A", new Vector3(-15.4f, -3f, -16.3f), new Vector3(-15f, 2f, -10.9f), steel);
            BoxMinMax(parent, "Fence_StartYard_West_B", new Vector3(-15.4f, -3f, -10f), new Vector3(-15f, 2f, 20f), steel);

            // Perimeter. The north wall doubles as the corridor's north wall.
            BoxMinMax(parent, "Wall_North", new Vector3(-38.3f, -3f, 23.5f), new Vector3(15.3f, 2f, 23.8f), concrete);
            BoxMinMax(parent, "Wall_NorthYard_East", new Vector3(15f, -1f, 15f), new Vector3(15.3f, 2f, 23.5f), steel);
            BoxMinMax(parent, "Wall_West", new Vector3(-38.3f, -3f, -16.3f), new Vector3(-38f, 2f, 23.5f), steel);
            BoxMinMax(parent, "Wall_South", new Vector3(-38f, -3f, -16.3f), new Vector3(-15.4f, 2f, -16f), steel);
        }

        // ------------------------------------------------------------------ stage 3: lower the crate off the tier

        static void BuildStage3LowerAway(Transform parent)
        {
            // Gantry standing in the North Yard; its pulley hangs 2.8 m beyond the tier's north edge (z = 14.7).
            Gantry(parent, "Gantry_Lower", new Vector3(-2.6f, 0f, 17.5f), new Vector3(2.6f, 0f, 17.5f), 7.3f);
            Pulley(parent, "Pulley_Lower", new Vector3(0f, 6.85f, 17.5f), new Vector3(1.6f, 4.6f, 14.2f), 3.7f);
            // Winch on the tier: reel in = drag the crate off the edge, pay out = lower it into the yard.
            Winch(parent, "Winch_Lower", new Vector3(-1.7f, 4.2f, 13.9f));
        }

        // ------------------------------------------------------------------ stage 4: L-shaped corridor

        static void BuildStage4Corridor(Transform parent)
        {
            // Leg 1 runs west (z 20..23.5, north wall = Wall_North), leg 2 runs south (x -23..-20).
            BoxMinMax(parent, "Corridor_Leg1_SouthWall", new Vector3(-20f, 0f, 19.7f), new Vector3(-4f, 2f, 20f), concrete);
            BoxMinMax(parent, "Corridor_Leg2_WestWall", new Vector3(-23.3f, 0f, 6f), new Vector3(-23f, 2f, 23.5f), concrete);
            BoxMinMax(parent, "Corridor_Leg2_EastWall", new Vector3(-20f, 0f, 6f), new Vector3(-19.7f, 2f, 19.7f), concrete);

            // Corner pulley in the outer corner: route the rope over it to pull the crate around the bend
            // from leg 2, then take the rope off it (E again) and pull straight down leg 2.
            Pulley(parent, "Pulley_Corner", new Vector3(-22.3f, 1.0f, 22.8f), new Vector3(-20.3f, 1.2f, 18.6f), 0f, hook: false);
            Box(parent, "Pulley_Corner_Bracket", new Vector3(-22.3f, 1.0f, 23.15f), new Vector3(0.1f, 0.1f, 0.7f), steel, collider: false);

            // Spike strips on alternating sides of leg 2: damage only, steer around them (2 m clear lane).
            SpikeStrip(parent, "SpikeStrip_A", new Vector3(-23f, 0f, 13.5f), new Vector3(-22f, 0f, 16.5f));
            SpikeStrip(parent, "SpikeStrip_B", new Vector3(-21f, 0f, 8.5f), new Vector3(-20f, 0f, 11.5f));
        }

        // ------------------------------------------------------------------ stage 5: over the trench

        static void BuildStage5Trench(Transform parent)
        {
            // Trench: z -1.5..2 (3.5 m wide), 2 m deep. Falling in resets the crate to its checkpoint.
            BoxMinMax(parent, "Trench_Floor", new Vector3(-38f, -3f, -1.5f), new Vector3(-15.4f, -2f, 2f), hazard);
            HazardZone(parent, "Trench_ResetVolume", new Vector3(-38f, -2f, -1.5f), new Vector3(-15.4f, -0.6f, 2f));

            // Steps out of the trench (west end) for players who fall in.
            BoxMinMax(parent, "Trench_Step_1", new Vector3(-37.9f, -2f, -1.5f), new Vector3(-36.3f, -1.5f, -0.3f), concrete);
            BoxMinMax(parent, "Trench_Step_2", new Vector3(-37.9f, -2f, -0.3f), new Vector3(-36.3f, -1.0f, 0.9f), concrete);
            BoxMinMax(parent, "Trench_Step_3", new Vector3(-37.9f, -2f, 0.9f), new Vector3(-36.3f, -0.5f, 2f), concrete);

            // Gantry over the trench (posts stand in the trench), pulley above the middle of the trench.
            Gantry(parent, "Gantry_Trench", new Vector3(-25.2f, -2f, 0.25f), new Vector3(-17.8f, -2f, 0.25f), 7.3f);
            Pulley(parent, "Pulley_Trench", new Vector3(-21.5f, 6.85f, 0.25f), new Vector3(-19.2f, 1.0f, 2.7f), 0f);
            Winch(parent, "Winch_Trench", new Vector3(-18f, 0.5f, 4.3f));
            // Far-side tie-off: tie the tag rope here to hold the crate over the far side while you lower it (solo).
            Anchor(parent, "Anchor_Trench_FarSide", new Vector3(-19f, 0.45f, -7f));

            // Zig-zag footbridge for players (0.9 m planks; the 1.4 m crate can't follow).
            BoxMinMax(parent, "Footbridge_1", new Vector3(-30.45f, -0.15f, 0.15f), new Vector3(-29.55f, 0.01f, 2.3f), wood);
            BoxMinMax(parent, "Footbridge_2", new Vector3(-32.5f, -0.15f, -0.3f), new Vector3(-29.55f, 0.01f, 0.6f), wood);
            BoxMinMax(parent, "Footbridge_3", new Vector3(-32.5f, -0.15f, -1.8f), new Vector3(-31.6f, 0.01f, 0.15f), wood);
            BoxMinMax(parent, "Footbridge_Support_A", new Vector3(-30.1f, -2f, 0.0f), new Vector3(-29.9f, -0.15f, 0.2f), steel);
            BoxMinMax(parent, "Footbridge_Support_B", new Vector3(-32.15f, -2f, 0.0f), new Vector3(-31.95f, -0.15f, 0.2f), steel);
        }

        // ------------------------------------------------------------------ stage 6: the tower

        static void BuildStage6Tower(Transform parent)
        {
            BoxMinMax(parent, "Tower", new Vector3(-32f, 0f, -12f), new Vector3(-26f, 4.5f, -6f), concrete);

            // Player access: free-standing 1 m ramp (south of the tower) + plank bridge across a 1.6 m gap.
            // The crate can't be dragged up the ramp and is too short to bridge the gap.
            Vector3 low = new Vector3(-16.4f, 0f, -14.1f);
            Vector3 high = new Vector3(-26.0f, 4.5f, -14.1f);
            Ramp(parent, "Tower_Ramp", low, high, 1.0f, steel);
            BoxMinMax(parent, "Tower_RampBridge", new Vector3(-27.2f, 4.31f, -14.6f), new Vector3(-26.0f, 4.51f, -11.5f), wood);

            // Jib crane on the tower: post (north-east corner) + two arms, pulley 1 m beyond the tower's east face.
            Box(parent, "Jib_Post", new Vector3(-26.6f, 7.025f, -6.8f), new Vector3(0.3f, 5.05f, 0.3f), steel);
            Box(parent, "Jib_Arm_A", new Vector3(-26.6f, 9.4f, -7.9f), new Vector3(0.25f, 0.25f, 2.45f), steel);
            Box(parent, "Jib_Arm_B", new Vector3(-25.65f, 9.4f, -9.0f), new Vector3(2.15f, 0.25f, 0.25f), steel);
            Pulley(parent, "Pulley_Tower", new Vector3(-25.0f, 9.0f, -9.0f), new Vector3(-27.0f, 5.5f, -10.4f), 4.5f);
            Winch(parent, "Winch_Tower", new Vector3(-28.0f, 5.0f, -11.3f));
            // Tower-top tie-off: hold the crate over the tower while you pay out the winch (solo).
            Anchor(parent, "Anchor_Tower", new Vector3(-31.6f, 4.95f, -9.0f));
        }

        // ------------------------------------------------------------------ checkpoints (one per stage)

        static void BuildCheckpoints(Transform parent)
        {
            // Respawn point first, then the volume the crate must rest in. Volumes never overlap.
            Checkpoint(parent, "Checkpoint_1_Platform", new Vector3(-2.6f, 3.3f, 7.2f), new Vector3(-5f, 2.5f, 6f), new Vector3(5f, 3.95f, 8.6f));
            Checkpoint(parent, "Checkpoint_2_Tier", new Vector3(0f, 4.5f, 11.8f), new Vector3(-2.5f, 3.9f, 8.7f), new Vector3(2.5f, 5.3f, 14.7f));
            Checkpoint(parent, "Checkpoint_3_NorthYard", new Vector3(0f, 0.8f, 18.2f), new Vector3(-3.5f, 0f, 15.4f), new Vector3(3.5f, 2f, 21.5f));
            Checkpoint(parent, "Checkpoint_4_CorridorCorner", new Vector3(-21.5f, 0.8f, 21.75f), new Vector3(-23f, 0f, 20f), new Vector3(-20f, 2f, 23.5f));
            Checkpoint(parent, "Checkpoint_5_TrenchNearSide", new Vector3(-21.5f, 0.8f, 4.3f), new Vector3(-25f, 0f, 2.2f), new Vector3(-18.6f, 2f, 6f));
            Checkpoint(parent, "Checkpoint_6_TrenchFarSide", new Vector3(-21.5f, 0.8f, -4f), new Vector3(-27f, 0f, -8f), new Vector3(-16f, 2f, -1.6f));
        }

        // ------------------------------------------------------------------ floor arrows showing the route

        static void BuildGuides(Transform parent)
        {
            // Crate route
            Chevron(parent, new Vector3(0f, 3.7f, 13.7f), 0f); // on the upper tier: stage 3 goes over the north edge
            Chevron(parent, new Vector3(-1.0f, 0f, 19.4f), -45f);
            Chevron(parent, new Vector3(-2.8f, 0f, 21.2f), -70f);
            Chevron(parent, new Vector3(-8f, 0f, 21.75f), -90f);
            Chevron(parent, new Vector3(-13f, 0f, 21.75f), -90f);
            Chevron(parent, new Vector3(-18f, 0f, 21.75f), -90f);
            Chevron(parent, new Vector3(-21.5f, 0f, 19f), 180f);
            Chevron(parent, new Vector3(-21.5f, 0f, 12.5f), 180f);
            Chevron(parent, new Vector3(-21.5f, 0f, 7.2f), 180f);
            Chevron(parent, new Vector3(-22.3f, 0f, -5.6f), -150f);
            Chevron(parent, new Vector3(-23.6f, 0f, -7.4f), -150f);
            // Player paths: footbridge and tower ramp
            Chevron(parent, new Vector3(-25.5f, 0f, 3.8f), -90f);
            Chevron(parent, new Vector3(-28.3f, 0f, 3.8f), -90f);
            Chevron(parent, new Vector3(-18.2f, 0f, -11.4f), 153f);
            Chevron(parent, new Vector3(-15.95f, 0f, -14.1f), -90f); // foot of the tower ramp
        }

        // ================================================================== building blocks

        static Transform Group(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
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

        static GameObject Box(Transform parent, string name, Vector3 center, Vector3 size, Material material, bool collider = true)
        {
            return Primitive(PrimitiveType.Cube, parent, name, center, Quaternion.identity, size, material, collider);
        }

        static GameObject BoxMinMax(Transform parent, string name, Vector3 min, Vector3 max, Material material, bool collider = true)
        {
            return Box(parent, name, (min + max) * 0.5f, max - min, material, collider);
        }

        /// <summary>Two posts (from <paramref name="a"/>/<paramref name="b"/> up to <paramref name="topY"/>) and a beam between them.</summary>
        static void Gantry(Transform parent, string name, Vector3 a, Vector3 b, float topY)
        {
            float height = topY - a.y;
            Box(parent, name + "_PostA", new Vector3(a.x, a.y + height * 0.5f, a.z), new Vector3(0.3f, height, 0.3f), steel);
            Box(parent, name + "_PostB", new Vector3(b.x, b.y + height * 0.5f, b.z), new Vector3(0.3f, height, 0.3f), steel);
            Vector3 span = new Vector3(b.x - a.x, 0f, b.z - a.z);
            Vector3 size = Mathf.Abs(span.x) >= Mathf.Abs(span.z)
                ? new Vector3(Mathf.Abs(span.x) + 0.3f, 0.3f, 0.3f)
                : new Vector3(0.3f, 0.3f, Mathf.Abs(span.z) + 0.3f);
            Box(parent, name + "_Beam", new Vector3((a.x + b.x) * 0.5f, topY, (a.z + b.z) * 0.5f), size, steel);
        }

        /// <summary>
        /// Pulley (NetworkObject + RopePulley) whose wheel is at <paramref name="wheelPosition"/>, operated from
        /// <paramref name="usePosition"/> (marked with a light-blue post standing on <paramref name="useFloorY"/>).
        /// </summary>
        static void Pulley(Transform parent, string name, Vector3 wheelPosition, Vector3 usePosition, float useFloorY, bool hook = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = wheelPosition;
            go.AddComponent<NetworkObject>();
            var pulley = go.AddComponent<RopePulley>();

            GameObject wheel = Primitive(PrimitiveType.Sphere, go.transform, "Wheel", wheelPosition, Quaternion.identity,
                Vector3.one * 0.45f, socket, collider: false);
            if (hook)
            {
                Box(go.transform, "Hook", wheelPosition + new Vector3(0f, 0.3f, 0f), new Vector3(0.08f, 0.3f, 0.08f), steel, collider: false);
            }

            var use = new GameObject(name + "_Use");
            use.transform.SetParent(parent, false);
            use.transform.position = usePosition;
            float postHeight = Mathf.Max(0.2f, usePosition.y - useFloorY);
            Box(use.transform, "Marker_Post", new Vector3(usePosition.x, useFloorY + postHeight * 0.5f, usePosition.z),
                new Vector3(0.1f, postHeight, 0.1f), steel, collider: false);
            Primitive(PrimitiveType.Sphere, use.transform, "Marker_Cap", usePosition, Quaternion.identity, Vector3.one * 0.24f, guide, collider: false);

            var so = new SerializedObject(pulley);
            so.FindProperty("wheel").objectReferenceValue = null; // the pulley's own position is the wheel
            so.FindProperty("interactPoint").objectReferenceValue = use.transform;
            so.FindProperty("indicator").objectReferenceValue = wheel.GetComponent<MeshRenderer>();
            so.FindProperty("maxRopes").intValue = 2;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>Same setup as the existing winches: cylinder + NetworkObject + RopeWinch (adds RopeAttachPoint).</summary>
        static void Winch(Transform parent, string name, Vector3 position)
        {
            GameObject go = Primitive(PrimitiveType.Cylinder, parent, name, position, Quaternion.identity,
                new Vector3(0.8f, 0.5f, 0.8f), socket, collider: true);
            go.AddComponent<NetworkObject>();
            go.AddComponent<RopeWinch>();
        }

        /// <summary>Same setup as the existing anchors: cylinder + NetworkObject + RopeAttachPoint.</summary>
        static void Anchor(Transform parent, string name, Vector3 position)
        {
            GameObject go = Primitive(PrimitiveType.Cylinder, parent, name, position, Quaternion.identity,
                new Vector3(0.4f, 0.45f, 0.4f), socket, collider: true);
            go.AddComponent<NetworkObject>();
            go.AddComponent<RopeAttachPoint>();
        }

        static void Checkpoint(Transform parent, string name, Vector3 respawn, Vector3 volumeMin, Vector3 volumeMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = respawn; // LoadCheckpoint respawns the crate at its own transform
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.center = (volumeMin + volumeMax) * 0.5f - respawn;
            box.size = volumeMax - volumeMin;
            go.AddComponent<LoadCheckpoint>();
        }

        /// <summary>Invisible trigger that resets the crate to its checkpoint.</summary>
        static void HazardZone(Transform parent, string name, Vector3 min, Vector3 max)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = (min + max) * 0.5f;
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = max - min;
            var hazardVolume = go.AddComponent<HazardVolume>();
            var so = new SerializedObject(hazardVolume);
            so.FindProperty("resetLoadOnEnter").boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>Flat red strip with studs; damages the crate while it slides over it (no reset).</summary>
        static void SpikeStrip(Transform parent, string name, Vector3 min, Vector3 max)
        {
            Vector3 center = (min + max) * 0.5f;
            float width = max.x - min.x;
            float depth = max.z - min.z;

            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(center.x, 0.175f, center.z);
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(width, 0.35f, depth);
            var hazardVolume = go.AddComponent<HazardVolume>();
            var so = new SerializedObject(hazardVolume);
            so.FindProperty("damageOnEnter").floatValue = 10f;
            so.FindProperty("damagePerSecond").floatValue = 8f;
            so.FindProperty("resetLoadOnEnter").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();

            Box(go.transform, "Strip", new Vector3(center.x, 0.02f, center.z), new Vector3(width, 0.04f, depth), hazard, collider: false);
            for (float z = min.z + 0.3f; z < max.z - 0.1f; z += 0.6f)
            {
                for (float x = min.x + 0.25f; x < max.x - 0.1f; x += 0.5f)
                {
                    Primitive(PrimitiveType.Cube, go.transform, "Stud", new Vector3(x, 0.08f, z), Quaternion.Euler(45f, 0f, 45f),
                        Vector3.one * 0.11f, hazard, collider: false);
                }
            }
        }

        /// <summary>Slab whose top surface runs from <paramref name="low"/> to <paramref name="high"/> (both on the same z).</summary>
        static void Ramp(Transform parent, string name, Vector3 low, Vector3 high, float width, Material material)
        {
            const float thickness = 0.3f;
            Vector3 along = high - low;
            float length = along.magnitude;
            float angle = Mathf.Atan2(along.y, Mathf.Abs(along.x)) * Mathf.Rad2Deg;
            // Rising toward -x means a negative roll (local +x end is the low end).
            Quaternion rotation = Quaternion.Euler(0f, 0f, along.x < 0f ? -angle : angle);
            Vector3 up = rotation * Vector3.up;
            Vector3 center = (low + high) * 0.5f - up * (thickness * 0.5f);
            Primitive(PrimitiveType.Cube, parent, name, center, rotation, new Vector3(length + 0.2f, thickness, width), material, collider: true);
        }

        /// <summary>Double floor arrow ("^^") pointing along <paramref name="yaw"/> (0 = +z, -90 = -x/west, 180 = south).</summary>
        static void Chevron(Transform parent, Vector3 position, float yaw)
        {
            var go = new GameObject("Arrow");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(position + new Vector3(0f, 0.016f, 0f), Quaternion.Euler(0f, yaw, 0f));
            for (int i = 0; i < 2; i++)
            {
                float back = -0.4f * i;
                Bar(go.transform, new Vector3(-0.175f, 0f, 0.075f + back), 45f);
                Bar(go.transform, new Vector3(0.175f, 0f, 0.075f + back), -45f);
            }
        }

        static void Bar(Transform arrow, Vector3 localPosition, float localYaw)
        {
            GameObject bar = Primitive(PrimitiveType.Cube, arrow, "Bar", arrow.position, arrow.rotation, new Vector3(0.14f, 0.03f, 0.5f), guide, collider: false);
            bar.transform.localPosition = localPosition;
            bar.transform.localRotation = Quaternion.Euler(0f, localYaw, 0f);
        }

        // ================================================================== materials

        static void LoadMaterials()
        {
            concrete = LoadOrCreate("M_Concrete", new Color(0.75f, 0.75f, 0.75f), unlit: false);
            steel = LoadOrCreate("M_Steel", new Color(0.3f, 0.3f, 0.32f), unlit: false);
            socket = LoadOrCreate("M_Socket", new Color(1f, 0.85f, 0.1f), unlit: true);
            wood = LoadOrCreate("M_Crate", new Color(0.65f, 0.42f, 0.2f), unlit: false);
            hazard = LoadOrCreate("M_Hazard", new Color(0.85f, 0.15f, 0.08f), unlit: false);
            guide = LoadOrCreate("M_Guide", new Color(0.35f, 0.85f, 1f), unlit: true);
        }

        static Material LoadOrCreate(string name, Color color, bool unlit)
        {
            string path = MaterialsFolder + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;

            Shader shader = Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find(unlit ? "Unlit/Color" : "Standard");
            material = new Material(shader);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            AssetDatabase.CreateAsset(material, path);
            AssetDatabase.SaveAssets();
            return material;
        }

        // ================================================================== save + Netcode IDs

        /// <summary>
        /// In-scene NetworkObject IDs come from the saved file IDs, so: save, let every NetworkObject regenerate its
        /// ID (Netcode's OnValidate), save again. Returns the number of missing / duplicate IDs (0 = good).
        /// </summary>
        static int SaveScene(Scene scene)
        {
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
                        Debug.LogError($"[Level1CourseBuilder] {networkObject.name} has no Netcode ID.", networkObject);
                    }
                    else if (seen.TryGetValue(id, out NetworkObject other))
                    {
                        problems++;
                        Debug.LogError($"[Level1CourseBuilder] {networkObject.name} and {other.name} share Netcode ID {id}.", networkObject);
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
