using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Runs on every peer. Tints the worker in the player's color and works out its effort pose (GDD 9):
    /// lean away from the rope when pulling, squat when bracing, get yanked toward the rope when dragged,
    /// flail in the air. Only the "Visual" child is moved, never the physics body.
    /// With an animated character (<see cref="WorkerAnimator"/> under the Visual child) the pose is handed to its IK
    /// (<see cref="LeanAngle"/>, <see cref="LeanDirection"/>) instead of tilting and squashing the whole mesh.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class PlayerVisuals : NetworkBehaviour
    {
        [Tooltip("Child that holds the meshes, pivot at the feet. Defaults to a child named \"Visual\".")]
        [SerializeField] Transform visualRoot;
        [Tooltip("Renderers tinted with the player color. Defaults to all renderers under the visual root.")]
        [SerializeField] Renderer[] tintRenderers;
        [SerializeField] float maxLean = 28f;
        [SerializeField, Range(0.5f, 1f)] float braceSquash = 0.82f;
        [SerializeField] float poseSharpness = 10f;

        PlayerController controller;
        AudioSource windSource;
        Material[] tintMaterials;
        int appliedColorIndex = int.MinValue;
        Vector3 lastPosition;
        Vector3 smoothedVelocity;
        float currentLean;
        Vector3 leanDirection = Vector3.forward;
        float currentSquash = 1f;
        WorkerAnimator worker;

        /// <summary>How far (degrees) the worker leans, and which way (world, horizontal).</summary>
        public float LeanAngle => currentLean;
        public Vector3 LeanDirection => leanDirection;

        void Awake()
        {
            controller = GetComponent<PlayerController>();
            if (visualRoot == null) visualRoot = transform.Find("Visual");
            worker = GetComponentInChildren<WorkerAnimator>(true);
            if (tintRenderers == null || tintRenderers.Length == 0)
            {
                tintRenderers = visualRoot != null ? visualRoot.GetComponentsInChildren<Renderer>() : GetComponentsInChildren<Renderer>();
            }
            tintMaterials = new Material[tintRenderers.Length];
            for (int i = 0; i < tintRenderers.Length; i++)
            {
                Renderer r = tintRenderers[i];
                // An animated character colors itself (WorkerAnimator).
                if (r != null && r.GetComponentInParent<WorkerAnimator>() == null) tintMaterials[i] = r.material;
            }

            // Rope rasp while hand winding (volume driven in LateUpdate).
            windSource = gameObject.AddComponent<AudioSource>();
            windSource.clip = FeedbackFX.HandWindLoopClip;
            windSource.loop = true;
            windSource.playOnAwake = false;
            windSource.spatialBlend = 1f;
            windSource.rolloffMode = AudioRolloffMode.Linear;
            windSource.minDistance = 2f;
            windSource.maxDistance = 25f;
            windSource.dopplerLevel = 0f;
            windSource.volume = 0f;
        }

        public override void OnNetworkSpawn()
        {
            lastPosition = transform.position;
        }

        void LateUpdate()
        {
            if (!IsSpawned) return;
            ApplyColor();
            AnimatePose(Time.deltaTime);
            UpdateWindSound(Time.deltaTime);
        }

        void UpdateWindSound(float dt)
        {
            if (windSource == null) return;
            bool winding = controller.IsHandWinding && !controller.IsHandWindStalled;
            float target = winding ? 0.18f * GameAudio.Level : 0f; // soft background rasp, under voice chat
            windSource.volume = Mathf.MoveTowards(windSource.volume, target, dt * 4f);
            // Slack whips through the hands faster (higher) than a loaded haul.
            Rope rope = controller.HeldRope;
            bool slack = rope != null && rope.State.Value == RopeState.Slack;
            windSource.pitch = Mathf.Lerp(windSource.pitch, slack ? 1.5f : 0.9f, 1f - Mathf.Exp(-dt * 8f));

            if (windSource.volume > 0.001f)
            {
                if (!windSource.isPlaying) windSource.Play();
            }
            else if (windSource.isPlaying)
            {
                windSource.Stop();
            }
        }

        void ApplyColor()
        {
            int index = controller.PlayerIndex.Value;
            if (index == appliedColorIndex) return;
            appliedColorIndex = index;
            Color color = PlayerColors.Get(index);
            foreach (Material material in tintMaterials)
            {
                if (material != null) VisualUtil.SetColor(material, color);
            }
        }

        void AnimatePose(float dt)
        {
            if (visualRoot == null || dt <= 0f) return;

            Vector3 position = transform.position;
            Vector3 velocity = (position - lastPosition) / dt;
            lastPosition = position;
            smoothedVelocity = Vector3.Lerp(smoothedVelocity, velocity, 1f - Mathf.Exp(-dt * 8f));
            Vector3 horizontalVelocity = new Vector3(smoothedVelocity.x, 0f, smoothedVelocity.z);

            float targetLean = 0f;
            Vector3 targetDirection = leanDirection;
            float targetSquash = controller.IsBracing ? braceSquash : 1f;

            Rope rope = controller.HeldRope;
            if (rope != null && rope.State.Value != RopeState.Slack &&
                rope.TryGetNeighborPoint(controller.Harness, false, out Vector3 next))
            {
                Vector3 toRope = next - controller.Harness.WorldPosition;
                toRope.y = 0f;
                if (toRope.sqrMagnitude > 0.001f)
                {
                    toRope.Normalize();
                    float pull = Mathf.Clamp01(rope.Tension.Value / Mathf.Max(1f, controller.HaulForce));
                    targetDirection = -toRope; // lean back, away from the load
                    targetLean = maxLean * pull * (controller.IsBracing ? 1.15f : 0.8f);

                    // Being dragged toward the rope: get yanked forward and wobble.
                    if (Vector3.Dot(horizontalVelocity, toRope) > 1.2f && pull > 0.6f)
                    {
                        targetDirection = toRope;
                        targetLean = maxLean * 0.6f + Mathf.Sin(Time.time * 18f) * 6f;
                    }
                }
            }
            else if (horizontalVelocity.sqrMagnitude > 0.25f)
            {
                targetDirection = horizontalVelocity.normalized; // lean into the walk
                targetLean = Mathf.Min(8f, horizontalVelocity.magnitude * 2f);
            }

            // Hand over hand: rock rhythmically toward / away from the rope while winding.
            if (controller.IsHandWinding && rope != null &&
                rope.TryGetNeighborPoint(controller.Harness, false, out Vector3 neighbor))
            {
                Vector3 toRope = neighbor - controller.Harness.WorldPosition;
                toRope.y = 0f;
                if (toRope.sqrMagnitude > 0.001f) targetDirection = -toRope.normalized;
                float pump = Mathf.Sin(Time.time * (controller.IsHandWindStalled ? 5f : 11f));
                targetLean = Mathf.Max(targetLean, 8f) + 7f * pump;
                targetSquash -= 0.03f * (1f + pump);
            }

            // Flail in the air (an animated worker has its own falling animation).
            if (!controller.Grounded.Value && worker == null) targetLean += Mathf.Sin(Time.time * 12f) * 5f;

            float k = 1f - Mathf.Exp(-dt * poseSharpness);
            currentLean = Mathf.Lerp(currentLean, targetLean, k);
            if (targetDirection.sqrMagnitude > 0.001f) leanDirection = Vector3.Slerp(leanDirection, targetDirection, k).normalized;
            currentSquash = Mathf.Lerp(currentSquash, targetSquash, k);

            if (worker != null) return; // the animated worker leans and crouches through IK (feet stay planted)

            Vector3 axis = Vector3.Cross(Vector3.up, leanDirection);
            Quaternion lean = axis.sqrMagnitude > 0.0001f ? Quaternion.AngleAxis(currentLean, axis.normalized) : Quaternion.identity;
            visualRoot.rotation = lean * transform.rotation;

            float widen = 1f + (1f - currentSquash) * 0.6f;
            visualRoot.localScale = new Vector3(widen, currentSquash, widen);
        }
    }
}
