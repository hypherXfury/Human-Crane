using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HumanCrane.EditorTools
{
    /// <summary>
    /// Human Crane → Art → Use Low Poly Rigging Props / Remove Low Poly Rigging Props.
    ///
    /// Puts the low-poly rigging pack (Assets/lowpoly_rigging_assets/fbx) into the open scene in place of the placeholders:
    /// - every Rope Winch: SM_Winch on the ground, cable toward the nearest pulley, a small rope socket at the fairlead;
    /// - every Rope Pulley: SM_Pulley_Double (2-rope pulleys) or SM_Pulley_Single, sheaves on the rope's path point;
    /// - every Balanced Crate load: SM_Crate scaled to the old cube (lifting sling hidden), damage shown on top of it;
    /// - Rope System: SM_Hook seated on load sockets at rope ends.
    /// The placeholders' renderers are switched off (not deleted) and colliders, Network Objects and gameplay
    /// components are left alone, so nothing about the physics or networking changes. Everything is undoable
    /// (Ctrl+Z) and Remove puts the placeholders back. Save the scene afterwards.
    /// </summary>
    public static class LowPolyPropsInstaller
    {
        const string Winch = "SM_Winch";
        const string PulleySingle = "SM_Pulley_Single";
        const string PulleyDouble = "SM_Pulley_Double";
        const string Crate = "SM_Crate";
        const string Hook = "SM_Hook";
        const float WinchDrumRadius = 0.16f;
        const float SheaveRopeRadius = 0.136f;
        const float SocketMarkerSize = 0.16f;

        [MenuItem("Human Crane/Art/Use Low Poly Rigging Props", priority = 40)]
        static void Install()
        {
            Dictionary<string, GameObject> models = FindModels();
            var missing = new List<string>();
            foreach (string name in new[] { Winch, PulleySingle, PulleyDouble, Crate, Hook })
            {
                if (!models.ContainsKey(name)) missing.Add(name + ".fbx");
            }
            if (missing.Count > 0)
            {
                EditorUtility.DisplayDialog("Human Crane", "Couldn't find " + string.Join(", ", missing) +
                                                           " in the project (expected in Assets/lowpoly_rigging_assets/fbx).", "OK");
                return;
            }

            Scene scene = SceneManager.GetActiveScene();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Use low poly rigging props");

            int winches = 0, pulleys = 0, crates = 0;
            foreach (RopeWinch winch in Object.FindObjectsByType<RopeWinch>(FindObjectsInactive.Include))
            {
                if (winch.gameObject.scene != scene || winch.GetComponent<RiggingProp>() != null) continue;
                InstallWinch(winch, models[Winch]);
                winches++;
            }
            foreach (RopePulley pulley in Object.FindObjectsByType<RopePulley>(FindObjectsInactive.Include))
            {
                if (pulley.gameObject.scene != scene || pulley.GetComponent<RiggingProp>() != null) continue;
                InstallPulley(pulley, pulley.MaxRopes >= 2 ? models[PulleyDouble] : models[PulleySingle]);
                pulleys++;
            }
            var skippedLoads = new List<string>();
            foreach (Load load in Object.FindObjectsByType<Load>(FindObjectsInactive.Include))
            {
                if (load.gameObject.scene != scene) continue;
                LoadDamageVisuals visuals = load.GetComponent<LoadDamageVisuals>();
                if (visuals != null && visuals.Model != null) continue; // already done
                // Crates by archetype or by name (a crate left on another archetype still gets the crate model).
                if (!load.LooksLikeCrate)
                {
                    skippedLoads.Add($"{load.name} ({load.Type}, not a crate)");
                    continue;
                }
                if (InstallCrate(load, models[Crate])) crates++;
                else skippedLoads.Add($"{load.name} (no mesh to replace)");
            }

            bool hook = false;
            RopeSystem ropes = Object.FindAnyObjectByType<RopeSystem>(FindObjectsInactive.Include);
            if (ropes != null && ropes.gameObject.scene == scene)
            {
                var so = new SerializedObject(ropes);
                so.FindProperty("socketHookModel").objectReferenceValue = models[Hook];
                so.ApplyModifiedProperties();
                hook = true;
            }

            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorUtility.DisplayDialog("Human Crane",
                $"Low-poly rigging props placed in \"{scene.name}\":\n\n" +
                $"• {winches} winch(es) → SM_Winch\n• {pulleys} pulley(s) → SM_Pulley_Double / Single\n" +
                $"• {crates} crate(s) → SM_Crate\n• rope hooks on load sockets: {(hook ? "on" : "no Rope System found")}\n" +
                (skippedLoads.Count > 0 ? "• loads left as they are: " + string.Join(", ", skippedLoads) + "\n" : "") + "\n" +
                "Placeholders are only hidden. Ctrl+Z undoes this; Human Crane → Art → Remove Low Poly Rigging Props " +
                "puts them back.\n\nSave the scene (Ctrl+S).", "OK");
        }

        [MenuItem("Human Crane/Art/Remove Low Poly Rigging Props", priority = 41)]
        static void Remove()
        {
            Scene scene = SceneManager.GetActiveScene();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Remove low poly rigging props");
            int removed = 0;

            foreach (RiggingProp prop in Object.FindObjectsByType<RiggingProp>(FindObjectsInactive.Include))
            {
                if (prop.gameObject.scene != scene) continue;
                foreach (Renderer r in prop.ReplacedRenderers)
                {
                    if (r == null) continue;
                    Undo.RecordObject(r, "Show placeholder");
                    r.enabled = true;
                }
                RopeAttachPoint point = prop.GetComponent<RopeAttachPoint>();
                if (point != null && prop.Kind == RiggingProp.PropKind.Winch)
                {
                    var so = new SerializedObject(point);
                    so.FindProperty("indicator").objectReferenceValue = prop.OriginalIndicator;
                    so.ApplyModifiedProperties();
                }
                foreach (GameObject created in prop.CreatedObjects)
                {
                    if (created != null) Undo.DestroyObjectImmediate(created);
                }
                Undo.DestroyObjectImmediate(prop);
                removed++;
            }

            foreach (LoadDamageVisuals visuals in Object.FindObjectsByType<LoadDamageVisuals>(FindObjectsInactive.Include))
            {
                if (visuals.gameObject.scene != scene || visuals.Model == null) continue;
                if (visuals.ReplacedRenderer != null)
                {
                    Undo.RecordObject(visuals.ReplacedRenderer, "Show placeholder");
                    visuals.ReplacedRenderer.enabled = true;
                }
                Undo.DestroyObjectImmediate(visuals.Model.gameObject);
                var so = new SerializedObject(visuals);
                so.FindProperty("style").enumValueIndex = (int)LoadDamageVisuals.Style.Automatic;
                so.FindProperty("model").objectReferenceValue = null;
                so.FindProperty("replacedRenderer").objectReferenceValue = null;
                so.ApplyModifiedProperties();
                removed++;
            }

            RopeSystem ropes = Object.FindAnyObjectByType<RopeSystem>(FindObjectsInactive.Include);
            if (ropes != null && ropes.gameObject.scene == scene)
            {
                var so = new SerializedObject(ropes);
                so.FindProperty("socketHookModel").objectReferenceValue = null;
                so.ApplyModifiedProperties();
            }

            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorUtility.DisplayDialog("Human Crane", $"Put {removed} placeholder(s) back. Save the scene (Ctrl+S).", "OK");
        }

        // ------------------------------------------------------------------ winch

        static void InstallWinch(RopeWinch winch, GameObject asset)
        {
            GameObject go = winch.gameObject;
            Renderer placeholder = go.GetComponent<MeshRenderer>();
            Bounds bounds = PlaceholderBounds(go, placeholder);

            GameObject instance = Spawn(asset, go.transform, "LowPoly Winch");
            Transform model = instance.transform;
            model.SetPositionAndRotation(new Vector3(go.transform.position.x, bounds.min.y, go.transform.position.z), Quaternion.identity);

            Transform drum = FindPart(model, "_Drum");
            Transform pinion = FindPart(model, "_Pinion");
            Transform cable = FindPart(model, "_CableStub");

            // Turn the winch so its cable leaves toward the nearest pulley (else keep the placeholder's heading).
            Vector3 cableDirection = cable != null ? Flat(cable.position - model.position) : Vector3.forward;
            RopePulley nearest = NearestPulley(go.transform.position, 30f);
            Vector3 wanted = nearest != null ? Flat(nearest.PathPoint - go.transform.position) : Flat(go.transform.forward);
            if (cableDirection.sqrMagnitude > 1e-4f && wanted.sqrMagnitude > 1e-4f)
            {
                model.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(cableDirection, wanted, Vector3.up), Vector3.up);
            }

            // Small rope socket at the fairlead: highlights when aimed at, shows the rope's colour when tied.
            GameObject marker = null;
            RopeAttachPoint point = go.GetComponent<RopeAttachPoint>();
            Renderer originalIndicator = null;
            if (point != null && cable != null)
            {
                marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                marker.name = "Rope Socket";
                Object.DestroyImmediate(marker.GetComponent<Collider>());
                Undo.RegisterCreatedObjectUndo(marker, "Rope socket");
                Undo.SetTransformParent(marker.transform, go.transform, "Rope socket");
                marker.transform.SetPositionAndRotation(cable.position, Quaternion.identity);
                SetWorldScale(marker.transform, Vector3.one * SocketMarkerSize);
                if (placeholder != null) marker.GetComponent<Renderer>().sharedMaterial = placeholder.sharedMaterial;

                var so = new SerializedObject(point);
                SerializedProperty indicator = so.FindProperty("indicator");
                originalIndicator = indicator.objectReferenceValue as Renderer;
                indicator.objectReferenceValue = marker.GetComponent<Renderer>();
                so.ApplyModifiedProperties();
            }

            Hide(placeholder);
            var prop = Undo.AddComponent<RiggingProp>(go);
            prop.Configure(RiggingProp.PropKind.Winch, model, new[] { drum, pinion }, cable, null, WinchDrumRadius,
                placeholder != null ? new[] { placeholder } : new Renderer[0],
                marker != null ? new[] { instance, marker } : new[] { instance }, originalIndicator);
            EditorUtility.SetDirty(prop);
        }

        // ------------------------------------------------------------------ pulley

        static void InstallPulley(RopePulley pulley, GameObject asset)
        {
            GameObject go = pulley.gameObject;
            Vector3 wheel = pulley.PathPoint;
            var so = new SerializedObject(pulley);
            var indicator = so.FindProperty("indicator").objectReferenceValue as Renderer;
            if (indicator == null) indicator = go.GetComponentInChildren<Renderer>();

            // Every placeholder mesh on the pulley (wheel sphere, hanger bar) goes; the wheel comes back as the aim highlight.
            var replaced = new List<Renderer>();
            foreach (MeshRenderer r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.enabled) replaced.Add(r);
            }

            GameObject instance = Spawn(asset, go.transform, "LowPoly Pulley");
            Transform model = instance.transform;
            model.rotation = Quaternion.identity;

            var sheaves = new List<Transform>();
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t != model && t.name.Contains("_Sheave")) sheaves.Add(t);
            }
            sheaves.Sort((a, b) => string.CompareOrdinal(a.name, b.name));

            // Face the sheaves toward where players stand to use the pulley (the block turns with the rope in play).
            Vector3 use = Flat(pulley.InteractPosition - wheel);
            if (sheaves.Count > 0 && use.sqrMagnitude > 1e-4f)
            {
                Vector3 axle = sheaves[0].TransformDirection(ThinnestAxis(sheaves[0]));
                Vector3 roll = Flat(Vector3.Cross(Vector3.up, axle));
                if (roll.sqrMagnitude > 1e-4f) model.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(roll, use, Vector3.up), Vector3.up);
            }

            // Hang it so the sheaves' axle sits on the rope's path point.
            Vector3 sheaveCenter = Vector3.zero;
            foreach (Transform s in sheaves) sheaveCenter += s.position;
            sheaveCenter = sheaves.Count > 0 ? sheaveCenter / sheaves.Count : model.position;
            model.position += wheel - sheaveCenter;

            foreach (Renderer r in replaced) Hide(r);
            var prop = Undo.AddComponent<RiggingProp>(go);
            prop.Configure(RiggingProp.PropKind.Pulley, model, sheaves.ToArray(), null, indicator, SheaveRopeRadius,
                replaced.ToArray(), new[] { instance }, null);
            EditorUtility.SetDirty(prop);
        }

        // ------------------------------------------------------------------ crate

        static bool InstallCrate(Load load, GameObject asset)
        {
            GameObject go = load.gameObject;
            Renderer source = null;
            float bestVolume = 0f;
            foreach (MeshRenderer r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.GetComponent<RopeAttachPoint>() != null) continue;
                Vector3 s = r.bounds.size;
                if (s.x * s.y * s.z > bestVolume)
                {
                    bestVolume = s.x * s.y * s.z;
                    source = r;
                }
            }
            if (source == null) return false;
            Bounds box = LoadDamageVisuals.LocalBoundsOf(go.transform, source);

            GameObject instance = Spawn(asset, go.transform, "LowPoly Crate");
            Transform model = instance.transform;
            model.localRotation = Quaternion.identity;

            // Hide the lifting sling: rope sockets, not the sling, are where ropes go in this game.
            foreach (Transform t in model.GetComponentsInChildren<Transform>(true))
            {
                if (t == model || !t.name.Contains("Sling")) continue;
                Undo.RecordObject(t.gameObject, "Hide sling");
                t.gameObject.SetActive(false);
            }

            // Same size as the old cube (the collider), bottom on its bottom.
            MeshFilter body = model.GetComponent<MeshFilter>();
            Bounds mesh = body != null && body.sharedMesh != null ? body.sharedMesh.bounds : new Bounds(new Vector3(0f, 0.5f, 0f), Vector3.one);
            float scale = Mathf.Min(box.size.x / mesh.size.x, Mathf.Min(box.size.y / mesh.size.y, box.size.z / mesh.size.z));
            Vector3 parentScale = go.transform.lossyScale;
            model.localScale = new Vector3(scale / parentScale.x, scale / parentScale.y, scale / parentScale.z);
            model.localPosition = box.center - new Vector3(mesh.center.x, mesh.center.y, mesh.center.z) * scale;

            Hide(source);
            LoadDamageVisuals visuals = go.GetComponent<LoadDamageVisuals>();
            if (visuals == null) visuals = Undo.AddComponent<LoadDamageVisuals>(go);
            var so = new SerializedObject(visuals);
            so.FindProperty("style").enumValueIndex = (int)LoadDamageVisuals.Style.Model;
            so.FindProperty("model").objectReferenceValue = model;
            so.FindProperty("replacedRenderer").objectReferenceValue = source;
            so.ApplyModifiedProperties();
            return true;
        }

        // ------------------------------------------------------------------ helpers

        static Dictionary<string, GameObject> FindModels()
        {
            var result = new Dictionary<string, GameObject>();
            foreach (string file in Directory.GetFiles(Application.dataPath, "SM_*.fbx", SearchOption.AllDirectories))
            {
                string path = "Assets" + file.Substring(Application.dataPath.Length).Replace('\\', '/');
                string name = Path.GetFileNameWithoutExtension(file);
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset != null && (!result.ContainsKey(name) || path.Contains("lowpoly_rigging_assets"))) result[name] = asset;
            }
            return result;
        }

        static GameObject Spawn(GameObject asset, Transform parent, string name)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset, parent.gameObject.scene);
            Undo.RegisterCreatedObjectUndo(instance, name);
            Undo.SetTransformParent(instance.transform, parent, name);
            instance.name = name;
            SetWorldScale(instance.transform, Vector3.one);
            foreach (Collider c in instance.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            return instance;
        }

        /// <summary>Cancels the parent's scale (placeholders are scaled primitives) so the model keeps its real size.</summary>
        static void SetWorldScale(Transform t, Vector3 worldScale)
        {
            Vector3 parent = t.parent != null ? t.parent.lossyScale : Vector3.one;
            t.localScale = new Vector3(worldScale.x / parent.x, worldScale.y / parent.y, worldScale.z / parent.z);
        }

        static void Hide(Renderer r)
        {
            if (r == null) return;
            Undo.RecordObject(r, "Hide placeholder");
            r.enabled = false;
        }

        static Bounds PlaceholderBounds(GameObject go, Renderer placeholder)
        {
            if (placeholder != null) return placeholder.bounds;
            Collider c = go.GetComponent<Collider>();
            return c != null ? c.bounds : new Bounds(go.transform.position, Vector3.one);
        }

        static Transform FindPart(Transform root, string suffix)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t != root && t.name.EndsWith(suffix)) return t;
            }
            return null;
        }

        static RopePulley NearestPulley(Vector3 position, float maxDistance)
        {
            RopePulley best = null;
            float bestDistance = maxDistance;
            foreach (RopePulley pulley in Object.FindObjectsByType<RopePulley>(FindObjectsInactive.Include))
            {
                float d = Vector3.Distance(Flat(pulley.PathPoint), Flat(position));
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = pulley;
                }
            }
            return best;
        }

        static Vector3 ThinnestAxis(Transform t)
        {
            MeshFilter filter = t.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return Vector3.forward;
            Vector3 size = filter.sharedMesh.bounds.size;
            if (size.x <= size.y && size.x <= size.z) return Vector3.right;
            return size.y <= size.z ? Vector3.up : Vector3.forward;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}
