using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace HumanCrane.EditorTools
{
    /// <summary>
    /// Human Crane → Art → Use Toon Shader / Remove Toon Shader / Toon Style Settings.
    ///
    /// Gives every lit object in the open scene(s) and in Assets/HumanCrane/Prefabs the Unity Toon Shader (Toon/Toon):
    /// - project .mat files are converted in place (colour, texture, emission kept). The original file is copied to
    ///   Assets/HumanCrane/Materials/ToonBackup~ first (Unity ignores folders ending in "~");
    /// - materials inside model files (the low-poly props' palette) get a toon copy in Assets/HumanCrane/Materials/Toon
    ///   and the model is remapped to it, so every copy of that model, also ones placed later, is toon;
    /// - read-only materials (from packages) get a toon copy, and the scene's objects are switched to it;
    /// - unlit and see-through materials (guides, ghost zones, text) stay as they are;
    /// - materials that scripts make at runtime turn toon through ToonStyleSettings.useToon (VisualUtil.CreateLitMaterial).
    /// Ink outlines only go on materials whose objects are scaled about evenly (characters, props, sockets): the shader
    /// pushes the outline out in the object's own units, so on stretched walls, floors and beams it would come out uneven.
    /// Remove Toon Shader puts the original materials back. Running Use again re-applies the settings.
    /// </summary>
    public static class ToonShaderInstaller
    {
        const string SettingsFolder = "Assets/HumanCrane/Resources";
        const string SettingsPath = SettingsFolder + "/" + ToonStyleSettings.ResourcesName + ".asset";
        const string ToonFolder = "Assets/HumanCrane/Materials/Toon";
        const string BackupFolder = "Assets/HumanCrane/Materials/ToonBackup~";
        const string PrefabFolder = "Assets/HumanCrane/Prefabs";

        const float MaxAxisRatio = 1.35f;  // evenly scaled = largest axis at most 1.35 × the smallest
        const float MaxScaleSpread = 2.5f; // one outline width has to suit every object sharing the material
        const float EvenShare = 0.8f;      // share of a material's visible objects that must be evenly scaled

        enum Kind { InPlace, ModelRemap, Copy }

        class Target
        {
            public Kind Kind;
            public Material Source;   // InPlace: the asset itself; otherwise the material the copy is made from
            public string CopyPath;   // ModelRemap / Copy: where the toon copy goes
            public string Signature;
            public Material Copy;
            public readonly List<Material> Embedded = new List<Material>();             // ModelRemap: materials inside models
            public readonly List<(Renderer renderer, int slot)> Swaps = new List<(Renderer, int)>(); // scene slots → copy
            public readonly List<float> Scales = new List<float>();
            public int Visible, Even;
            public float OutlineWidth;
        }

        // ================================================================== menus

        [MenuItem("Human Crane/Art/Use Toon Shader", priority = 60)]
        static void Install()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("Human Crane", "Leave Play Mode first.", "OK");
                return;
            }
            Shader toon = Shader.Find(ToonStyle.ShaderName);
            if (toon == null)
            {
                EditorUtility.DisplayDialog("Human Crane", "Couldn't find the Unity Toon Shader (\"" + ToonStyle.ShaderName +
                                                           "\"). Install the com.unity.toonshader package first.", "OK");
                return;
            }

            ToonStyleSettings settings = LoadOrCreateSettings();
            settings.useToon = true;
            settings.toonShader = toon;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            ToonStyle.ReloadSettings();

            // 1. Which materials do the scene's (and the Player / Rope prefabs') meshes use, and at what scales?
            var targets = new Dictionary<string, Target>();
            var skipped = new SortedDictionary<string, string>();
            foreach (Renderer r in SceneRenderers()) Collect(r, true, targets, skipped);
            foreach (Renderer r in PrefabRenderers()) Collect(r, false, targets, skipped);
            if (targets.Count == 0)
            {
                EditorUtility.DisplayDialog("Human Crane", "Found no lit materials to convert in the open scene." +
                                                           SkippedText(skipped), "OK");
                return;
            }

            // 2. Convert. Back-ups copy the files on disk, so save pending changes first.
            AssetDatabase.SaveAssets();
            foreach (Target t in targets.Values)
            {
                t.OutlineWidth = OutlineWidth(t, settings);
                if (t.Kind == Kind.InPlace)
                {
                    BackUp(t.Source);
                    ToonStyle.Configure(t.Source, toon, ToonStyle.Capture(t.Source), t.OutlineWidth);
                    EditorUtility.SetDirty(t.Source);
                    continue;
                }
                t.Copy = AssetDatabase.LoadAssetAtPath<Material>(t.CopyPath);
                if (t.Copy == null)
                {
                    EnsureFolder(ToonFolder);
                    t.Copy = new Material(toon);
                    AssetDatabase.CreateAsset(t.Copy, t.CopyPath);
                    // Remember the original, so Remove can switch objects back to it.
                    AssetImporter importer = AssetImporter.GetAtPath(t.CopyPath);
                    importer.userData = GlobalObjectId.GetGlobalObjectIdSlow(t.Source).ToString();
                    AssetDatabase.WriteImportSettingsIfDirty(t.CopyPath);
                }
                ToonStyle.Configure(t.Copy, toon, ToonStyle.Capture(t.Source), t.OutlineWidth);
                EditorUtility.SetDirty(t.Copy);
            }
            AssetDatabase.SaveAssets();

            // 3. Objects that use a read-only or model material directly (not through their prefab/model): switch the
            //    slot to the toon material. Done before the remap, which removes the model's own materials.
            int switched = 0;
            foreach (Target t in targets.Values)
            {
                foreach ((Renderer renderer, int slot) in t.Swaps)
                {
                    if (SetSlot(renderer, slot, Result(t))) switched++;
                }
            }

            // 4. Models: remap their materials to the toon copies (reimports them).
            var report = targets.Values.Select(t => (name: DisplayName(t), outline: t.OutlineWidth > 0f)).OrderBy(x => x.name).ToList();
            var models = new Dictionary<string, ModelImporter>();
            foreach (Target t in targets.Values)
            {
                foreach (Material embedded in t.Embedded)
                {
                    string modelPath = AssetDatabase.GetAssetPath(embedded);
                    var importer = (ModelImporter)AssetImporter.GetAtPath(modelPath);
                    importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), embedded.name), Result(t));
                    models[modelPath] = importer;
                }
            }
            Reimport(models.Values);
            AssetDatabase.SaveAssets();

            var text = new StringBuilder("Toon shader on.\n\nMaterials now toon:\n");
            foreach ((string name, bool outline) in report) text.Append("• ").Append(name).Append(outline ? "  (outline)" : "").Append('\n');
            text.Append(SkippedText(skipped));
            text.Append("\nMade at runtime (worker, crate boards, walkie-talkie): toon too, with an outline on the worker.\n");
            if (models.Count > 0) text.Append($"Remapped {models.Count} model(s) to their toon copies.\n");
            if (switched > 0) text.Append($"Switched {switched} material slot(s) on objects. Save the scene (Ctrl+S).\n");
            text.Append("\nTo change the look, edit Assets/HumanCrane/Resources/ToonStyleSettings and run Use Toon Shader again. " +
                        "Human Crane → Art → Remove Toon Shader puts the original materials back (Ctrl+Z doesn't).");
            EditorUtility.DisplayDialog("Human Crane", text.ToString(), "OK");
            Selection.activeObject = settings;
        }

        [MenuItem("Human Crane/Art/Remove Toon Shader", priority = 61)]
        static void Remove()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("Human Crane", "Leave Play Mode first.", "OK");
                return;
            }
            AssetDatabase.SaveAssets();

            // 1. Converted .mat files: put the original files back (same GUID, so every reference stays).
            int restored = 0;
            if (Directory.Exists(BackupFolder))
            {
                foreach (string backup in Directory.GetFiles(BackupFolder, "*.mat"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(Path.GetFileNameWithoutExtension(backup));
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        File.Copy(backup, path, true);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                        restored++;
                    }
                    File.Delete(backup);
                }
                if (!Directory.EnumerateFileSystemEntries(BackupFolder).Any()) Directory.Delete(BackupFolder);
            }

            // 2. Models: drop the remaps to the toon copies (their own materials come back).
            var models = new List<ModelImporter>();
            foreach (string guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets" }))
            {
                if (!(AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(guid)) is ModelImporter importer)) continue;
                bool changed = false;
                foreach (KeyValuePair<AssetImporter.SourceAssetIdentifier, Object> remap in importer.GetExternalObjectMap().ToList())
                {
                    if (!(remap.Value is Material material) || !IsToonCopy(material)) continue;
                    importer.RemoveRemap(remap.Key);
                    changed = true;
                }
                if (changed) models.Add(importer);
            }
            Reimport(models);

            // 3. Objects switched to a toon copy: back to the original material.
            int switchedBack = 0, unresolved = 0;
            var originals = new Dictionary<Material, Material>();
            foreach (Renderer r in SceneRenderers().Concat(PrefabRenderers()).ToList())
            {
                Material[] materials = r.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    Material copy = materials[slot];
                    if (copy == null || !IsToonCopy(copy)) continue;
                    if (!originals.TryGetValue(copy, out Material original)) originals[copy] = original = OriginalOf(copy);
                    if (original != null && SetSlot(r, slot, original)) switchedBack++;
                    else unresolved++;
                }
            }

            // 4. Delete the copies; switch runtime materials back to URP Lit.
            if (AssetDatabase.IsValidFolder(ToonFolder)) AssetDatabase.DeleteAsset(ToonFolder);
            var settings = AssetDatabase.LoadAssetAtPath<ToonStyleSettings>(SettingsPath);
            if (settings != null)
            {
                settings.useToon = false;
                EditorUtility.SetDirty(settings);
            }
            AssetDatabase.SaveAssets();
            ToonStyle.ReloadSettings();

            string message = $"Toon shader off.\n\n• {restored} material file(s) restored\n• {models.Count} model(s) un-remapped\n" +
                             $"• {switchedBack} scene material slot(s) switched back\n";
            if (unresolved > 0) message += $"• {unresolved} slot(s) whose original material couldn't be found: check them for missing (pink) materials\n";
            message += "\nRuntime materials are URP Lit again. Your toon settings are kept for next time.";
            if (switchedBack > 0) message += "\n\nSave the scene (Ctrl+S).";
            EditorUtility.DisplayDialog("Human Crane", message, "OK");
        }

        [MenuItem("Human Crane/Art/Toon Style Settings", priority = 62)]
        static void SelectSettings()
        {
            ToonStyleSettings settings = AssetDatabase.LoadAssetAtPath<ToonStyleSettings>(SettingsPath);
            if (settings == null)
            {
                settings = LoadOrCreateSettings();
                settings.useToon = false; // stays off until Use Toon Shader
                settings.toonShader = Shader.Find(ToonStyle.ShaderName);
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssetIfDirty(settings);
            }
            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
        }

        // ================================================================== collecting

        static void Collect(Renderer renderer, bool inScene, Dictionary<string, Target> targets, SortedDictionary<string, string> skipped)
        {
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) return; // not lines, particles, sprites
            Material[] materials = renderer.sharedMaterials;
            bool visible = IsVisible(renderer);
            Vector3 scale = ToonStyle.WorldScaleOf(renderer);
            float largest = Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
            float smallest = Mathf.Min(scale.x, Mathf.Min(scale.y, scale.z));
            bool even = smallest > 1e-4f && largest <= smallest * MaxAxisRatio;

            for (int slot = 0; slot < materials.Length; slot++)
            {
                if (materials[slot] == null) continue;
                Target target = TargetFor(materials[slot], renderer, slot, inScene, targets, skipped);
                if (target == null || !visible) continue;
                target.Visible++;
                if (!even) continue;
                target.Even++;
                target.Scales.Add(Mathf.Pow(scale.x * scale.y * scale.z, 1f / 3f));
            }
        }

        static Target TargetFor(Material material, Renderer renderer, int slot, bool inScene,
            Dictionary<string, Target> targets, SortedDictionary<string, string> skipped)
        {
            string path = AssetDatabase.GetAssetPath(material);
            bool toon = ToonStyle.IsToon(material);

            // Already converted by this tool: re-apply the settings.
            if (path.StartsWith(ToonFolder + "/") || (toon && HasBackup(path))) return InPlace(targets, path, material);
            if (toon)
            {
                skipped[material.name] = "already a toon material of your own";
                return null;
            }
            string reason = WhyNotConvert(material);
            if (reason != null)
            {
                skipped[material.name] = reason;
                return null;
            }
            if (path.StartsWith("Assets/") && path.EndsWith(".mat")) return InPlace(targets, path, material);

            // Material inside a model file, read-only (package) or stored in the scene: make a toon copy.
            bool inModel = path.StartsWith("Assets/") && AssetImporter.GetAtPath(path) is ModelImporter;
            bool inherited = IsInherited(renderer, slot);
            if (!inModel && inherited)
            {
                skipped[material.name] = "read-only material that comes with a prefab or model (left as is)";
                return null;
            }

            // Same-named materials share one copy (e.g. the palette inside every low-poly prop) unless they look different.
            string signature = SignatureOf(material);
            string copyPath = $"{ToonFolder}/{FileName(material.name)}_Toon.mat";
            if (targets.TryGetValue(copyPath, out Target existing) &&
                (existing.Signature ?? (existing.Signature = SignatureOf(existing.Source))) != signature)
            {
                string file = string.IsNullOrEmpty(path) ? renderer.gameObject.scene.name : Path.GetFileNameWithoutExtension(path);
                copyPath = $"{ToonFolder}/{FileName(file)}_{FileName(material.name)}_Toon.mat";
            }
            if (!targets.TryGetValue(copyPath, out Target target))
            {
                // A copy made on an earlier run is simply re-applied.
                var earlier = AssetDatabase.LoadAssetAtPath<Material>(copyPath);
                target = earlier != null
                    ? new Target { Kind = Kind.InPlace, Source = earlier }
                    : new Target { Kind = inModel ? Kind.ModelRemap : Kind.Copy, Source = material, CopyPath = copyPath };
                target.Signature = signature;
                targets[copyPath] = target;
            }
            if (inModel && !target.Embedded.Contains(material)) target.Embedded.Add(material); // remap the model
            if (!inherited) target.Swaps.Add((renderer, slot)); // set on the object itself: switch the slot
            return target;
        }

        static string SignatureOf(Material material)
        {
            ToonStyle.Source source = ToonStyle.Capture(material);
            return $"{(source.Texture != null ? source.Texture.name : "-")}|{source.Color}";
        }

        /// <summary>The toon material a target ends up as.</summary>
        static Material Result(Target t) => t.Kind == Kind.InPlace ? t.Source : t.Copy;

        static string DisplayName(Target t) =>
            Path.GetFileNameWithoutExtension(t.Kind == Kind.InPlace ? AssetDatabase.GetAssetPath(t.Source) : t.CopyPath);

        static Target InPlace(Dictionary<string, Target> targets, string path, Material material)
        {
            if (!targets.TryGetValue(path, out Target target))
            {
                target = new Target { Kind = Kind.InPlace, Source = material };
                targets[path] = target;
            }
            return target;
        }

        /// <summary>Null if the material can become toon, else why not.</summary>
        static string WhyNotConvert(Material material)
        {
            string shader = material.shader != null ? material.shader.name : "";
            if (shader.Contains("Unlit")) return "unlit (flat colour already)";
            if (material.renderQueue > (int)RenderQueue.GeometryLast ||
                (material.HasProperty("_Surface") && material.GetFloat("_Surface") > 0.5f)) return "see-through";
            bool lit = shader.StartsWith("Universal Render Pipeline/") || shader.StartsWith("Standard") ||
                       shader.StartsWith("Legacy Shaders/") || shader.StartsWith("Mobile/") || shader == "Autodesk Interactive";
            string[] special = { "Particles", "Terrain", "Decal", "Sprite", "2D", "Nature", "Speed", "Skybox" };
            if (!lit || special.Any(s => shader.Contains(s))) return $"special shader ({shader})";
            return null;
        }

        /// <summary>True if the slot's material comes from the prefab/model (not set on this object itself).</summary>
        static bool IsInherited(Renderer renderer, int slot)
        {
            if (!PrefabUtility.IsPartOfPrefabInstance(renderer)) return false;
            Object source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
            if (source == null) return false;
            string property = "m_Materials.Array.data[" + slot + "]";
            PropertyModification[] modifications = PrefabUtility.GetPropertyModifications(renderer);
            if (modifications != null)
            {
                foreach (PropertyModification m in modifications)
                {
                    if (m.target == source && m.propertyPath == property) return false;
                }
            }
            return true;
        }

        static float OutlineWidth(Target t, ToonStyleSettings settings)
        {
            if (!settings.outlines || t.Visible == 0 || t.Even < EvenShare * t.Visible) return 0f;
            t.Scales.Sort();
            if (t.Scales[t.Scales.Count - 1] > t.Scales[0] * MaxScaleSpread) return 0f;
            return ToonStyle.OutlineWidthFor(t.Scales[t.Scales.Count / 2]);
        }

        static string SkippedText(SortedDictionary<string, string> skipped)
        {
            if (skipped.Count == 0) return "";
            var text = new StringBuilder("\nLeft as they are:\n");
            foreach (KeyValuePair<string, string> pair in skipped) text.Append("• ").Append(pair.Key).Append(": ").Append(pair.Value).Append('\n');
            return text.ToString();
        }

        // ================================================================== helpers

        static IEnumerable<Renderer> SceneRenderers()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true)) yield return r;
                }
            }
        }

        static IEnumerable<Renderer> PrefabRenderers()
        {
            if (!AssetDatabase.IsValidFolder(PrefabFolder)) yield break;
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabFolder }))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (prefab == null) continue;
                foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true)) yield return r;
            }
        }

        static bool IsVisible(Renderer renderer)
        {
            if (!renderer.enabled) return false;
            for (Transform t = renderer.transform; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf) return false;
            }
            return true;
        }

        static bool SetSlot(Renderer renderer, int slot, Material material)
        {
            if (renderer == null || material == null) return false;
            Material[] materials = renderer.sharedMaterials;
            if (slot >= materials.Length) return false;
            materials[slot] = material;
            renderer.sharedMaterials = materials;
            if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            EditorUtility.SetDirty(renderer); // prefab assets are written by the next SaveAssets
            Scene scene = renderer.gameObject.scene;
            if (scene.IsValid()) EditorSceneManager.MarkSceneDirty(scene);
            return true;
        }

        static void Reimport(IEnumerable<ModelImporter> importers)
        {
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (ModelImporter importer in importers) importer.SaveAndReimport();
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
        }

        static void BackUp(Material material)
        {
            string path = AssetDatabase.GetAssetPath(material);
            if (path.StartsWith(ToonFolder + "/")) return; // our own copy
            string backup = BackupPath(path);
            if (File.Exists(backup)) return;             // keep the very first original
            Directory.CreateDirectory(BackupFolder);
            File.Copy(path, backup);
        }

        static bool HasBackup(string path) => !string.IsNullOrEmpty(path) && File.Exists(BackupPath(path));

        static string BackupPath(string assetPath) => BackupFolder + "/" + AssetDatabase.AssetPathToGUID(assetPath) + ".mat";

        static bool IsToonCopy(Material material) => AssetDatabase.GetAssetPath(material).StartsWith(ToonFolder + "/");

        static Material OriginalOf(Material copy)
        {
            AssetImporter importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(copy));
            if (importer == null || !GlobalObjectId.TryParse(importer.userData, out GlobalObjectId id)) return null;
            return GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as Material;
        }

        static ToonStyleSettings LoadOrCreateSettings()
        {
            var settings = AssetDatabase.LoadAssetAtPath<ToonStyleSettings>(SettingsPath);
            if (settings != null) return settings;
            EnsureFolder(SettingsFolder);
            settings = ScriptableObject.CreateInstance<ToonStyleSettings>();
            AssetDatabase.CreateAsset(settings, SettingsPath);
            return settings;
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        static string FileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }
    }
}
