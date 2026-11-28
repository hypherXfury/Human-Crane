using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The walkie-talkie every worker carries. Added to each player automatically by <see cref="VoiceChat"/>
    /// (no prefab setup) and built from primitive meshes without colliders.
    /// Hangs on the hip and is raised to the mouth while its owner transmits.
    /// LED: dim green = idle, red = transmitting, blinking amber = receiving a teammate's transmission.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class PlayerWalkieTalkie : MonoBehaviour
    {
        static readonly Vector3 HipPosition = new Vector3(0.36f, 0.95f, 0.04f);
        static readonly Vector3 MouthPosition = new Vector3(0.2f, 1.48f, 0.32f);
        static readonly Quaternion HipRotation = Quaternion.Euler(0f, 90f, 0f);
        static readonly Quaternion MouthRotation = Quaternion.Euler(-20f, -25f, 0f);

        static readonly Color IdleLed = new Color(0.1f, 0.45f, 0.15f);
        static readonly Color TransmitLed = new Color(1f, 0.1f, 0.05f);
        static readonly Color ReceiveLed = new Color(1f, 0.7f, 0.1f);

        PlayerController player;
        WorkerAnimator worker;
        Transform device;
        Material bodyMaterial;
        Material ledMaterial;
        float raise;
        Color lastLed = new Color(-1f, -1f, -1f, -1f);

        /// <summary>0 = on the hip, 1 = at the mouth (transmitting).</summary>
        public float Raise => raise;

        void Start()
        {
            player = GetComponent<PlayerController>();
            worker = GetComponentInChildren<WorkerAnimator>(true); // animated character: hip belt + left hand
            Transform visual = transform.Find("Visual"); // leans / squashes with the worker (PlayerVisuals)
            Transform parent = visual != null ? visual : transform;

            device = new GameObject("WalkieTalkie").transform;
            device.SetParent(parent, false);
            device.localPosition = HipPosition;
            device.localRotation = HipRotation;

            bodyMaterial = VisualUtil.CreateLitMaterial(new Color(0.13f, 0.13f, 0.15f));
            ledMaterial = VisualUtil.CreateUnlitMaterial(IdleLed);

            AddPart("Body", new Vector3(0f, 0f, 0f), new Vector3(0.1f, 0.17f, 0.055f), bodyMaterial);
            AddPart("Antenna", new Vector3(-0.03f, 0.14f, 0f), new Vector3(0.018f, 0.12f, 0.018f), bodyMaterial);
            AddPart("Knob", new Vector3(0.025f, 0.095f, 0f), new Vector3(0.022f, 0.02f, 0.022f), bodyMaterial);
            AddPart("Led", new Vector3(0.025f, 0.065f, 0.029f), new Vector3(0.028f, 0.016f, 0.006f), ledMaterial);
        }

        void AddPart(string partName, Vector3 localPosition, Vector3 localScale, Material material)
        {
            var go = new GameObject(partName);
            go.transform.SetParent(device, false);
            go.transform.localPosition = localPosition;
            go.transform.localScale = localScale;
            go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void LateUpdate()
        {
            if (device == null || player == null) return;

            VoiceChat voice = VoiceChat.Instance;
            ulong id = player.OwnerClientId;
            bool transmitting = voice != null && voice.IsOnRadio(id);
            bool receiving = !transmitting && voice != null && voice.IsRadioBusyExcept(id);

            raise = Mathf.MoveTowards(raise, transmitting ? 1f : 0f, Time.deltaTime * 5f);
            if (worker != null && worker.TryGetWalkiePose(raise, out Vector3 position, out Quaternion rotation))
            {
                device.SetPositionAndRotation(position, rotation);
            }
            else
            {
                float t = Mathf.SmoothStep(0f, 1f, raise);
                device.localPosition = Vector3.Lerp(HipPosition, MouthPosition, t);
                device.localRotation = Quaternion.Slerp(HipRotation, MouthRotation, t);
            }

            Color led = transmitting ? TransmitLed
                : receiving ? (Mathf.Repeat(Time.time * 4f, 1f) > 0.5f ? ReceiveLed : IdleLed)
                : IdleLed;
            if (led != lastLed)
            {
                lastLed = led;
                VisualUtil.SetColor(ledMaterial, led);
            }
        }

        void OnDestroy()
        {
            if (bodyMaterial != null) Destroy(bodyMaterial);
            if (ledMaterial != null) Destroy(ledMaterial);
        }
    }
}
