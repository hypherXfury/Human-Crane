using UnityEngine;

namespace HumanCrane
{
    /// <summary>High-contrast colors used for each player and their ropes (GDD 5.1 / 9).</summary>
    public static class PlayerColors
    {
        static readonly Color[] colors =
        {
            new Color(1.00f, 0.55f, 0.10f), // P1 orange
            new Color(0.20f, 0.60f, 1.00f), // P2 blue
            new Color(0.30f, 0.85f, 0.30f), // P3 green
            new Color(0.85f, 0.35f, 0.95f), // P4 purple
        };

        public static int Count => colors.Length;

        public static Color Get(int index)
        {
            return index >= 0 && index < colors.Length ? colors[index] : new Color(0.9f, 0.9f, 0.9f);
        }
    }

    /// <summary>Small helpers so scripts can tint URP (Lit/Unlit), toon and built-in materials alike.</summary>
    public static class VisualUtil
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        public static void SetColor(Material material, Color color)
        {
            if (material == null) return;
            if (material.HasProperty(BaseColorId)) material.SetColor(BaseColorId, color);
            if (material.HasProperty(ColorId)) material.SetColor(ColorId, color);
            ToonStyle.SetShadeColors(material, color); // toon materials have their own shadow-side colours
        }

        public static void SetEmission(Material material, Color color)
        {
            if (ToonStyle.SetEmission(material, color)) return;
            if (material == null || !material.HasProperty(EmissionColorId)) return;
            material.EnableKeyword("_EMISSION");
            material.SetColor(EmissionColorId, color);
        }

        /// <summary>Creates an unlit material at runtime (used when no material was assigned in the inspector).</summary>
        public static Material CreateUnlitMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            var material = new Material(shader);
            SetColor(material, color);
            return material;
        }

        /// <summary>
        /// Creates a lit material at runtime: a toon material while the toon style is on (Human Crane → Art → Use Toon
        /// Shader), otherwise URP Lit (or unlit if that's missing).
        /// </summary>
        /// <param name="outlineScale">Toon style only: world scale of the object, for an ink outline; 0 = no outline.</param>
        public static Material CreateLitMaterial(Color color, float outlineScale = 0f)
        {
            if (ToonStyle.Active) return ToonStyle.CreateMaterial(color, outlineScale);
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return CreateUnlitMaterial(color);
            var material = new Material(shader);
            SetColor(material, color);
            return material;
        }

        static Mesh cubeMesh;

        /// <summary>Unity's built-in cube mesh, for small procedural props (no collider involved).</summary>
        public static Mesh CubeMesh
        {
            get
            {
                if (cubeMesh == null)
                {
                    GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cubeMesh = temp.GetComponent<MeshFilter>().sharedMesh;
                    Object.DestroyImmediate(temp); // immediate: its collider must never reach the physics scene
                }
                return cubeMesh;
            }
        }

        /// <summary>Returns a per-renderer material instance (safe to tint without touching the shared asset).</summary>
        public static Material InstanceMaterial(Renderer renderer)
        {
            return renderer != null ? renderer.material : null;
        }

        public static Color WithAlpha(Color c, float a)
        {
            c.a = a;
            return c;
        }
    }
}
