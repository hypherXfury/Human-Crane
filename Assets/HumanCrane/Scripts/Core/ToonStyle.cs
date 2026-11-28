using UnityEngine;
using UnityEngine.Rendering;

namespace HumanCrane
{
    /// <summary>
    /// Sets up Unity Toon Shader ("Toon/Toon") materials the way the shader's own inspector would, from a material's
    /// plain colour/texture, and keeps script tints working on them: a toon material has separate colours for its lit
    /// side and its two shadow sides, so a tint has to change all three.
    /// Used by Human Crane → Art → Use Toon Shader (scene materials) and by VisualUtil (materials made at runtime).
    /// </summary>
    public static class ToonStyle
    {
        public const string ShaderName = "Toon/Toon";
        const string OutlinePass = "SRPDefaultUnlit"; // the toon shader's outline pass (LightMode tag)

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int ShadeColorId = Shader.PropertyToID("_1st_ShadeColor");
        static readonly int DeepShadeColorId = Shader.PropertyToID("_2nd_ShadeColor");
        static readonly int EmissiveColorId = Shader.PropertyToID("_Emissive_Color");

        static ToonStyleSettings settings;
        static bool settingsLoaded;
        static ToonStyleSettings defaults;

        /// <summary>What a toon material is made from (taken from the material it replaces).</summary>
        public struct Source
        {
            public Color Color;
            public Texture Texture;
            public Vector2 TextureScale;
            public Vector2 TextureOffset;
            public Color Emission;      // black = none
            public Texture EmissionMap; // null = plain emission colour
            public float AlphaCutoff;   // < 0 = no alpha cut-out
            public int Cull;            // UnityEngine.Rendering.CullMode

            public static Source FromColor(Color color)
            {
                return new Source
                {
                    Color = color, TextureScale = Vector2.one, Emission = Color.black, AlphaCutoff = -1f,
                    Cull = (int)CullMode.Back,
                };
            }
        }

        /// <summary>The settings asset (Resources/ToonStyleSettings), or null if the toon style was never set up.</summary>
        public static ToonStyleSettings Settings
        {
            get
            {
                if (!settingsLoaded)
                {
                    settings = Resources.Load<ToonStyleSettings>(ToonStyleSettings.ResourcesName);
                    settingsLoaded = true;
                }
                return settings;
            }
        }

        /// <summary>Forget the cached settings (the editor menu calls this after creating or changing the asset).</summary>
        public static void ReloadSettings()
        {
            settings = null;
            settingsLoaded = false;
        }

        /// <summary>True when the toon style is switched on and the toon shader can run on this machine.</summary>
        public static bool Active
        {
            get
            {
                ToonStyleSettings s = Settings;
                return s != null && s.useToon && s.toonShader != null && s.toonShader.isSupported;
            }
        }

        static ToonStyleSettings Values
        {
            get
            {
                if (Settings != null) return Settings;
                if (defaults == null)
                {
                    defaults = ScriptableObject.CreateInstance<ToonStyleSettings>();
                    defaults.hideFlags = HideFlags.HideAndDontSave;
                }
                return defaults;
            }
        }

        public static bool IsToon(Material material)
        {
            return material != null && material.HasProperty(ShadeColorId) && material.HasProperty(EmissiveColorId);
        }

        // ================================================================== creating / converting

        /// <summary>A new toon material in this colour (used for materials made at runtime). Needs <see cref="Active"/>.</summary>
        /// <param name="outlineScale">World scale of the object it goes on, for the ink outline; 0 = no outline.</param>
        public static Material CreateMaterial(Color color, float outlineScale)
        {
            ToonStyleSettings s = Settings;
            var material = new Material(s.toonShader);
            float outline = outlineScale > 0f && s.outlines ? OutlineWidthFor(outlineScale) : 0f;
            Configure(material, s.toonShader, Source.FromColor(color), outline);
            return material;
        }

        /// <summary>Reads colour, texture, emission, cut-out and culling from a URP Lit / Simple Lit / built-in / toon material.</summary>
        public static Source Capture(Material material)
        {
            Source source = Source.FromColor(Color.white);
            if (material == null) return source;
            bool toon = IsToon(material);

            if (material.HasProperty(BaseColorId)) source.Color = material.GetColor(BaseColorId);
            else if (material.HasProperty(ColorId)) source.Color = material.GetColor(ColorId);

            // URP keeps its texture in _BaseMap (_MainTex is a hidden copy); the toon shader draws from _MainTex.
            string[] textureSlots = toon ? new[] { "_MainTex", "_BaseMap" } : new[] { "_BaseMap", "_MainTex" };
            foreach (string slot in textureSlots)
            {
                if (!material.HasProperty(slot)) continue;
                Texture texture = material.GetTexture(slot);
                if (texture == null) continue;
                source.Texture = texture;
                source.TextureScale = material.GetTextureScale(slot);
                source.TextureOffset = material.GetTextureOffset(slot);
                break;
            }

            if (toon)
            {
                source.Emission = material.GetColor(EmissiveColorId);
                source.EmissionMap = material.HasProperty("_Emissive_Tex") ? material.GetTexture("_Emissive_Tex") : null;
                if (material.HasProperty("_ClippingMode") && Mathf.RoundToInt(material.GetFloat("_ClippingMode")) == 2)
                {
                    source.AlphaCutoff = 0.5f - material.GetFloat("_Clipping_Level");
                }
                if (material.HasProperty("_CullMode")) source.Cull = Mathf.RoundToInt(material.GetFloat("_CullMode"));
                return source;
            }

            if (material.IsKeywordEnabled("_EMISSION") && material.HasProperty("_EmissionColor"))
            {
                source.Emission = material.GetColor("_EmissionColor");
                source.EmissionMap = material.HasProperty("_EmissionMap") ? material.GetTexture("_EmissionMap") : null;
            }
            bool alphaClip = material.HasProperty("_AlphaClip")
                ? material.GetFloat("_AlphaClip") > 0.5f
                : material.IsKeywordEnabled("_ALPHATEST_ON");
            if (alphaClip) source.AlphaCutoff = material.HasProperty("_Cutoff") ? material.GetFloat("_Cutoff") : 0.5f;
            if (material.HasProperty("_Cull")) source.Cull = Mathf.RoundToInt(material.GetFloat("_Cull"));
            return source;
        }

        /// <summary>
        /// Makes <paramref name="material"/> an opaque toon material: lit side = colour × texture, shadow sides = the same
        /// tinted by the settings, hard cel edges, rim light, optional ink outline and emission.
        /// </summary>
        /// <param name="outlineWidth">The shader's outline width value (see <see cref="OutlineWidthFor"/>); 0 = no outline.</param>
        public static void Configure(Material material, Shader toonShader, Source source, float outlineWidth)
        {
            ToonStyleSettings s = Values;
            if (material.shader != toonShader) material.shader = toonShader;
            material.shaderKeywords = new string[0]; // drop the old shader's keywords

            bool cutout = source.AlphaCutoff >= 0f;

            // Mode: three-colour toon, opaque, no stencil (what the toon inspector sets for a new material).
            Set(material, "_utsTechnique", 0f);
            Set(material, "_TransparentEnabled", 0f);
            Set(material, "_AutoRenderQueue", 1f);
            Set(material, "_StencilMode", 0f);
            Set(material, "_StencilComp", (float)CompareFunction.Disabled);
            Set(material, "_StencilOpPass", (float)StencilOp.Keep);
            Set(material, "_StencilOpFail", (float)StencilOp.Keep);
            Set(material, "_CullMode", source.Cull);
            Set(material, "_ZWriteMode", 1f);
            Set(material, "_ZOverDrawMode", 0f);
            Set(material, "_ClippingMode", cutout ? 2f : 0f);
            Set(material, "_IsBaseMapAlphaAsClippingMask", cutout ? 1f : 0f);
            Set(material, "_Clipping_Level", cutout ? 0.5f - source.AlphaCutoff : 0f);
            Set(material, "_Inverse_Clipping", 0f);
            Set(material, "_Tweak_transparency", 0f);

            // Colour + texture. Both shadow sides reuse the texture, tinted.
            foreach (string slot in new[] { "_MainTex", "_BaseMap" })
            {
                if (!material.HasProperty(slot)) continue;
                material.SetTexture(slot, source.Texture);
                material.SetTextureScale(slot, source.TextureScale);
                material.SetTextureOffset(slot, source.TextureOffset);
            }
            material.SetColor(BaseColorId, source.Color);
            if (material.HasProperty(ColorId)) material.SetColor(ColorId, source.Color);
            SetShadeColors(material, source.Color);
            Set(material, "_Use_BaseAs1st", 1f);
            Set(material, "_Use_1stAs2nd", 1f);
            Set(material, "_Is_LightColor_Base", 1f);
            Set(material, "_Is_LightColor_1st_Shade", 1f);
            Set(material, "_Is_LightColor_2nd_Shade", 1f);
            Set(material, "_Is_NormalMapToBase", 0f);

            // Cel steps. Received shadows count as shadow side.
            Set(material, "_BaseColor_Step", s.shadeStep);
            Set(material, "_BaseShade_Feather", s.edgeSoftness);
            Set(material, "_ShadeColor_Step", s.deepShadeStep);
            Set(material, "_1st2nd_Shades_Feather", s.edgeSoftness);
            Set(material, "_1st_ShadeColor_Step", s.shadeStep);
            Set(material, "_1st_ShadeColor_Feather", s.edgeSoftness);
            Set(material, "_2nd_ShadeColor_Step", s.deepShadeStep);
            Set(material, "_2nd_ShadeColor_Feather", s.edgeSoftness);
            Set(material, "_Set_SystemShadowsToBase", 1f);
            Set(material, "_Tweak_SystemShadowsLevel", 0f);
            Set(material, "_GI_Intensity", s.ambient);

            // No specular spot, no matcap: flat colours.
            if (material.HasProperty("_HighColor")) material.SetColor("_HighColor", Color.black);
            Set(material, "_HighColor_Power", 0f);
            Set(material, "_MatCap", 0f);
            Set(material, "_AngelRing", 0f);

            // Hard rim light on the sunny side.
            Set(material, "_RimLight", s.rimLight ? 1f : 0f);
            if (material.HasProperty("_RimLightColor")) material.SetColor("_RimLightColor", s.rimColor);
            Set(material, "_Is_LightColor_RimLight", 1f);
            Set(material, "_RimLight_Power", s.rimWidth);
            Set(material, "_RimLight_InsideMask", 0.6f);
            Set(material, "_RimLight_FeatherOff", 1f);
            Set(material, "_LightDirection_MaskOn", 1f);
            Set(material, "_Tweak_LightDirection_MaskLevel", 0f);
            Set(material, "_Add_Antipodean_RimLight", 0f);

            // Emission (glowing sockets etc.).
            material.SetColor(EmissiveColorId, source.Emission);
            if (material.HasProperty("_Emissive_Tex")) material.SetTexture("_Emissive_Tex", source.EmissionMap);
            Set(material, "_EMISSIVE", 0f);

            // Ink outline: an inflated copy of the mesh drawn inside-out behind it.
            Set(material, "_OUTLINE", 0f); // push along normals
            Set(material, "_Outline_Width", outlineWidth);
            if (material.HasProperty("_Outline_Color")) material.SetColor("_Outline_Color", s.outlineColor);
            Set(material, "_Is_BlendBaseColor", 0f);
            Set(material, "_Is_LightColor_Outline", 0f); // plain colour (URP gives this pass no light colour)
            Set(material, "_Nearest_Distance", 0.5f);
            Set(material, "_Farthest_Distance", Mathf.Max(2f, s.outlineFadeDistance));
            Set(material, "_Offset_Z", 0f);
            Set(material, "_Is_OutlineTex", 0f);
            Set(material, "_Is_BakedNormal", 0f);
            Set(material, "_SPRDefaultUnlitColorMask", 15f);
            Set(material, "_SRPDefaultUnlitColMode", (float)CullMode.Front);

            material.EnableKeyword(cutout ? "_IS_CLIPPING_TRANSMODE" : "_IS_CLIPPING_OFF");
            material.EnableKeyword(cutout ? "_IS_OUTLINE_CLIPPING_YES" : "_IS_OUTLINE_CLIPPING_NO");
            material.EnableKeyword("_OUTLINE_NML");
            material.EnableKeyword("_EMISSIVE_SIMPLE");

            material.SetShaderPassEnabled(OutlinePass, outlineWidth > 0f);
            material.SetShaderPassEnabled("ShadowCaster", true);
            material.SetShaderPassEnabled("DepthOnly", true);

            material.SetOverrideTag("RenderType", cutout ? "TransparentCutout" : "Opaque");
            material.SetOverrideTag("IgnoreProjection", "False");
            material.renderQueue = cutout ? (int)RenderQueue.AlphaTest : -1;
        }

        /// <summary>The shader's outline width value that gives the settings' outline thickness on an object of this world scale.</summary>
        public static float OutlineWidthFor(float worldScale)
        {
            // The shader pushes the outline out by _Outline_Width / 1000 in the object's own units.
            return Values.outlineWidth * 1000f / Mathf.Max(0.01f, worldScale);
        }

        /// <summary>World scale of what a renderer draws (a skinned mesh is drawn in its root bone's space).</summary>
        public static Vector3 WorldScaleOf(Renderer renderer)
        {
            if (renderer == null) return Vector3.one;
            Transform t = renderer.transform;
            if (renderer is SkinnedMeshRenderer skinned && skinned.rootBone != null) t = skinned.rootBone;
            Vector3 s = t.lossyScale;
            return new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
        }

        // ================================================================== tinting

        /// <summary>Gives a toon material's shadow sides the tinted version of <paramref name="color"/> (no-op on other materials).</summary>
        public static void SetShadeColors(Material material, Color color)
        {
            if (material == null || !material.HasProperty(ShadeColorId)) return;
            ToonStyleSettings s = Values;
            material.SetColor(ShadeColorId, Multiply(color, s.shadeTint));
            if (material.HasProperty(DeepShadeColorId)) material.SetColor(DeepShadeColorId, Multiply(color, s.deepShadeTint));
        }

        /// <summary>Same for a per-renderer tint (MaterialPropertyBlock).</summary>
        public static void SetShadeColors(MaterialPropertyBlock block, Color color)
        {
            if (block == null) return;
            ToonStyleSettings s = Values;
            block.SetColor(ShadeColorId, Multiply(color, s.shadeTint));
            block.SetColor(DeepShadeColorId, Multiply(color, s.deepShadeTint));
        }

        /// <summary>Sets a toon material's emission. Returns false if the material isn't a toon material.</summary>
        public static bool SetEmission(Material material, Color color)
        {
            if (material == null || !material.HasProperty(EmissiveColorId)) return false;
            material.SetColor(EmissiveColorId, color);
            return true;
        }

        static Color Multiply(Color color, Color tint)
        {
            return new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a);
        }

        static void Set(Material material, string property, float value)
        {
            if (material.HasProperty(property)) material.SetFloat(property, value);
        }
    }
}
