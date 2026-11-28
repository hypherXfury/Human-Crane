using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The game's toon look (Unity Toon Shader, "Toon/Toon"). The asset lives at
    /// Assets/HumanCrane/Resources/ToonStyleSettings.asset and is created by Human Crane → Art → Use Toon Shader.
    /// To change the look: edit the values here, then run Use Toon Shader again (it updates the scene's materials).
    /// Materials made at runtime (worker body, crate boards, walkie-talkie) read these values when they are created.
    /// </summary>
    public class ToonStyleSettings : ScriptableObject
    {
        public const string ResourcesName = "ToonStyleSettings";

        [Tooltip("On = objects use the toon shader. Set by Human Crane → Art → Use / Remove Toon Shader.")]
        public bool useToon = true;
        [Tooltip("The Unity Toon Shader (Toon/Toon). Referenced here so player builds include it.")]
        public Shader toonShader;

        [Header("Shading")]
        [Tooltip("Shadow-side colour, multiplied with each object's own colour. A cool grey-blue gives the classic cel look.")]
        [ColorUsage(false)] public Color shadeTint = new Color(0.70f, 0.70f, 0.82f);
        [Tooltip("Colour of the deepest shadow (surfaces facing well away from the sun), multiplied with the object's colour.")]
        [ColorUsage(false)] public Color deepShadeTint = new Color(0.50f, 0.48f, 0.64f);
        [Tooltip("Where light turns into shadow. 0.5 = where a surface turns away from the sun; higher = more of it in shadow.")]
        [Range(0.05f, 0.95f)] public float shadeStep = 0.5f;
        [Tooltip("Where the deep shadow starts (0 = never).")]
        [Range(0f, 0.9f)] public float deepShadeStep = 0.2f;
        [Tooltip("Softness of the light/shadow edges. Small = hard cel edge.")]
        [Range(0.001f, 0.3f)] public float edgeSoftness = 0.02f;
        [Tooltip("Sky/ambient light added on top of everything. 0 = pure flat cel colours.")]
        [Range(0f, 1f)] public float ambient = 0f;

        [Header("Rim light")]
        [Tooltip("A thin bright rim on the sunny side of objects.")]
        public bool rimLight = true;
        [ColorUsage(false)] public Color rimColor = new Color(0.45f, 0.43f, 0.40f);
        [Tooltip("Rim width.")]
        [Range(0f, 1f)] public float rimWidth = 0.4f;

        [Header("Outlines")]
        [Tooltip("Ink outlines on characters and props. Stretched shapes (walls, floors, beams) never get one: the " +
                 "toon shader's outline would come out uneven on them.")]
        public bool outlines = true;
        [ColorUsage(false)] public Color outlineColor = new Color(0.10f, 0.08f, 0.07f);
        [Tooltip("Outline thickness in metres, close up.")]
        [Range(0.001f, 0.05f)] public float outlineWidth = 0.01f;
        [Tooltip("Outlines thin out with distance and are gone at this distance (metres).")]
        [Min(2f)] public float outlineFadeDistance = 80f;
    }
}
